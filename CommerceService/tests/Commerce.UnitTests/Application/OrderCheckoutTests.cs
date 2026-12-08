namespace Commerce.UnitTests.Application;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Commerce.Application.Interfaces;
using Commerce.Application.Services.Cart;
using Commerce.Application.Services.Order;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;
using Commerce.Domain.Exceptions;
using Commerce.Domain.ValueObjects;
using Commerce.UnitTests.Common;
using FluentAssertions;
using Moq;
using Xunit;

public class OrderCheckoutTests : IDisposable
{
    private readonly TestCommerceDbContext _dbContext;
    private readonly Mock<IWalletClient> _mockWalletClient = new();
    private readonly Mock<IFulfillmentClient> _mockFulfillmentClient = FulfillmentMocks.WithConfirmedLocations();
    private readonly Mock<ICatalogClient> _mockCatalogClient = new();
    private readonly Mock<IUserClient> _mockUserClient = new();
    private readonly Mock<ILogger<OrderService>> _mockLogger = new();
    private readonly IDistributedCache _cache;

    public OrderCheckoutTests()
    {
        _dbContext = TestDbContextFactory.CreateInMemoryDbContext();
        _cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

        _mockUserClient
            .Setup(u => u.CheckBuyerPermissionAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserPermissionCheckResult(true, null, null));

        // Default mock behaviors
        _mockFulfillmentClient
            .Setup(f => f.CalculateShopShippingFeeAsync(It.IsAny<ShopShippingQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(30000m);

        _mockFulfillmentClient
            .Setup(f => f.ReserveStockAsync(It.IsAny<Guid>(), It.IsAny<List<StockReservationItem>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _mockFulfillmentClient
            .Setup(f => f.CommitStockAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _mockWalletClient
            .Setup(w => w.GetWalletBalanceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(500000m);

        _mockWalletClient
            .Setup(w => w.PayOrderAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WalletPaymentResult(true, TransactionId: Guid.NewGuid().ToString(), BalanceAfter: 500000m));

        _mockWalletClient
            .Setup(w => w.PayOrderAsync(It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WalletPaymentResult(true, TransactionId: Guid.NewGuid().ToString(), BalanceAfter: 500000m));

        _mockCatalogClient
            .Setup(c => c.GetSkuDetailsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid skuId, CancellationToken ct) => new CatalogProductCheckResult(
                SkuId: skuId,
                ProductId: Guid.NewGuid(),
                SellerId: Guid.NewGuid(),
                ProductName: "Premium Test Product",
                UnitPrice: 100000m,
                IsPurchasable: true,
                StockQuantity: 100));
    }

    public void Dispose()
    {
        _dbContext.Dispose();
    }

    private OrderService CreateOrderService(IVoucherDiscountCalculator? voucherCalculator = null, ISettlementService? settlementService = null)
    {
        return new OrderService(
            _dbContext,
            _mockWalletClient.Object,
            _mockFulfillmentClient.Object,
            _mockCatalogClient.Object,
            _mockUserClient.Object,
            _cache,
            _mockLogger.Object,
            voucherCalculator,
            null,
            null,
            settlementService);
    }

    private async Task<Cart> SeedCartWithItemAsync(Guid buyerId, Guid skuId, Guid sellerId, decimal price, int quantity)
    {
        _mockCatalogClient
            .Setup(c => c.GetSkuDetailsAsync(skuId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CatalogProductCheckResult(skuId, Guid.NewGuid(), sellerId, "Premium Test Product", price, true, 100));

        var cart = new Cart
        {
            Id = Guid.NewGuid(),
            BuyerId = buyerId,
            Status = CartStatus.Active,
            ItemCount = 1,
            SubtotalAmount = price * quantity,
            LastActivityAt = DateTimeOffset.UtcNow,
            RowVersion = 1
        };

        var item = new CartItem
        {
            Id = Guid.NewGuid(),
            CartId = cart.Id,
            ProductId = Guid.NewGuid(),
            SkuId = skuId,
            SellerId = sellerId,
            ProductNameSnapshot = "Premium Test Product",
            Quantity = quantity,
            UnitPriceSnapshot = price,
            AddedAt = DateTimeOffset.UtcNow
        };

        cart.Items.Add(item);
        _dbContext.Carts.Add(cart);
        await _dbContext.SaveChangesAsync();
        return cart;
    }

    // =========================================================================
    // ORD-CHK-01: HAPPY PATH CHECKOUT (QUOTE -> CREATE ORDER -> CLEANUP CART)
    // =========================================================================

    [Fact]
    public async Task CheckoutOrder_HappyPath_ShouldCreateOrderAndCleanupCart()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, sellerId, 100000m, 2);
        var cartItemId = cart.Items.First().Id;

        var orderService = CreateOrderService();

        // Act 1: Quote Checkout
        var quoteRequest = new CheckoutQuoteRequest(
            CartItemIds: new List<Guid> { cartItemId },
            ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
            ContactPhone: "0901234567",
            PaymentMethod: PaymentMethod.Wallet
        );

        var quoteResponse = await orderService.QuoteCheckoutAsync(buyerId, quoteRequest, CancellationToken.None);

        // Assert Quote
        quoteResponse.Should().NotBeNull();
        quoteResponse.GrandTotal.Should().Be(230000m); // (2 * 100,000) + 30,000 ship
        quoteResponse.WalletBalance.Should().Be(500000m);
        quoteResponse.Shops.Should().HaveCount(1);

        // Act 2: Create Order from QuoteId
        var createRequest = new CreateOrderRequest(
            QuoteId: quoteResponse.QuoteId,
            PaymentMethod: PaymentMethod.Wallet,
            ShippingAddress: "123 Le Loi, Ben Nghe, Quan 1, TP.HCM",
            ContactPhone: "0901234567",
            Note: "Giao gio hanh chinh"
        );

        var orderResponse = await orderService.CreateOrderAsync(buyerId, createRequest, CancellationToken.None);

        // Assert Order Response
        orderResponse.Should().NotBeNull();
        orderResponse.TotalAmount.Should().Be(230000m);
        orderResponse.Status.Should().Be(OrderStatus.Paid.ToString()); // Thanh toan vi thanh cong
        orderResponse.SubOrderIds.Should().HaveCount(1);

        // Verify Database: Order + SubOrder + SubOrderItem exist
        var dbOrder = await _dbContext.Orders
            .Include(o => o.SubOrders)
                .ThenInclude(s => s.Items)
            .FirstOrDefaultAsync(o => o.Id == orderResponse.OrderId);

        dbOrder.Should().NotBeNull();
        dbOrder!.Status.Should().Be(OrderStatus.Paid);
        dbOrder.SubOrders.Should().HaveCount(1);
        dbOrder.SubOrders.First().Items.Should().HaveCount(1);

        // Verify External Interactions
        _mockFulfillmentClient.Verify(f => f.ReserveStockAsync(orderResponse.OrderId, It.IsAny<List<StockReservationItem>>(), 5, It.IsAny<CancellationToken>()), Times.Once);
        _mockWalletClient.Verify(w => w.PayOrderAsync(orderResponse.OrderId, buyerId, 230000m, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        _mockFulfillmentClient.Verify(f => f.CommitStockAsync(orderResponse.OrderId, It.IsAny<CancellationToken>()), Times.Once);

        // Verify Cart Cleanup: Món đã mua bị xóa khỏi Cart
        var remainingCart = await _dbContext.Carts.Include(c => c.Items).FirstOrDefaultAsync(c => c.BuyerId == buyerId);
        remainingCart!.Items.Should().BeEmpty();
        remainingCart.ItemCount.Should().Be(0);
        remainingCart.SubtotalAmount.Should().Be(0m);
    }

    // =========================================================================
    // ORD-CHK-02: PRICE SNAPSHOT PERSISTENCE
    // =========================================================================

    [Fact]
    public async Task CheckoutOrder_ShouldPersistExactPriceSnapshot_InSubOrderItem()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, sellerId, 75000m, 3);
        var cartItemId = cart.Items.First().Id;

        var orderService = CreateOrderService();

        var quoteResponse = await orderService.QuoteCheckoutAsync(buyerId, new CheckoutQuoteRequest(
            CartItemIds: new List<Guid> { cartItemId },
            ShippingAddress: new ShippingAddressInput("Tran Van B", "0909999999", "456 Nguyen Hue", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
            ContactPhone: "0909999999",
            PaymentMethod: PaymentMethod.Cod
        ), CancellationToken.None);

        // Act
        var orderResponse = await orderService.CreateOrderAsync(buyerId, new CreateOrderRequest(
            QuoteId: quoteResponse.QuoteId,
            PaymentMethod: PaymentMethod.Cod,
            ShippingAddress: "456 Nguyen Hue, Ben Nghe, Quan 1, TP.HCM",
            ContactPhone: "0909999999"
        ), CancellationToken.None);

        // Assert
        var subOrderItem = await _dbContext.SubOrderItems.FirstOrDefaultAsync(i => i.SkuId == skuId);
        subOrderItem.Should().NotBeNull();
        subOrderItem!.UnitPrice.Should().Be(75000m);
        subOrderItem.Quantity.Should().Be(3);
        subOrderItem.LineTotal.Should().Be(225000m); // 3 * 75,000
    }

    // =========================================================================
    // ORD-CHK-03: VALIDATION - CART EMPTY / ITEMS NOT FOUND
    // =========================================================================

    [Fact]
    public async Task QuoteCheckoutAsync_ShouldThrowException_WhenCartIsEmpty()
    {
        // Arrange
        var service = CreateOrderService();
        var request = new CheckoutQuoteRequest(
            CartItemIds: new List<Guid>(),
            ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM"),
            ContactPhone: "0901234567"
        );

        // Act
        var act = () => service.QuoteCheckoutAsync(Guid.NewGuid(), request, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "CART_EMPTY");
    }

    // =========================================================================
    // ORD-CHK-04: OUT OF STOCK AT RESERVATION (CHK-02)
    // =========================================================================

    [Fact]
    public async Task CreateOrderAsync_ShouldAbortAndThrow_WhenInventoryReservationFails()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, sellerId, 100000m, 1);

        var orderService = CreateOrderService();

        var quoteResponse = await orderService.QuoteCheckoutAsync(buyerId, new CheckoutQuoteRequest(
            CartItemIds: new List<Guid> { cart.Items.First().Id },
            ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
            ContactPhone: "0901234567"
        ), CancellationToken.None);

        // Giả lập kho báo không đủ hàng khi bấm Đặt hàng
        _mockFulfillmentClient
            .Setup(f => f.ReserveStockAsync(It.IsAny<Guid>(), It.IsAny<List<StockReservationItem>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var act = () => orderService.CreateOrderAsync(buyerId, new CreateOrderRequest(
            QuoteId: quoteResponse.QuoteId,
            PaymentMethod: PaymentMethod.Cod,
            ShippingAddress: "123 Le Loi, Ben Nghe, Quan 1, TP.HCM",
            ContactPhone: "0901234567"
        ), CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "INSUFFICIENT_STOCK");

        // Đảm bảo không có Order nào được lưu vào Database
        var orderCount = await _dbContext.Orders.CountAsync();
        orderCount.Should().Be(0);
    }

    // =========================================================================
    // ORD-CHK-06: PAYMENT CRASH / FAULT TOLERANCE
    // =========================================================================

    [Fact]
    public async Task CreateOrderAsync_ShouldRemainPendingPayment_WhenWalletPaymentFailsOrTimesOut()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, sellerId, 50000m, 1);

        var orderService = CreateOrderService();

        var quoteResponse = await orderService.QuoteCheckoutAsync(buyerId, new CheckoutQuoteRequest(
            CartItemIds: new List<Guid> { cart.Items.First().Id },
            ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
            ContactPhone: "0901234567"
        ), CancellationToken.None);

        // Giả lập Wallet Service gặp lỗi Transient (Timeout / 500)
        _mockWalletClient
            .Setup(w => w.PayOrderAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WalletPaymentResult(false, ErrorCode: "CONNECTION_ERROR", ErrorMessage: "Wallet service timed out", IsTransientFailure: true));

        _mockWalletClient
            .Setup(w => w.PayOrderAsync(It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WalletPaymentResult(false, ErrorCode: "CONNECTION_ERROR", ErrorMessage: "Wallet service timed out", IsTransientFailure: true));

        // Act
        var orderResponse = await orderService.CreateOrderAsync(buyerId, new CreateOrderRequest(
            QuoteId: quoteResponse.QuoteId,
            PaymentMethod: PaymentMethod.Wallet,
            ShippingAddress: "123 Le Loi, Ben Nghe, Quan 1, TP.HCM",
            ContactPhone: "0901234567"
        ), CancellationToken.None);

        // Assert: Không crash, giữ nguyên PendingPayment để đối soát
        orderResponse.Status.Should().Be(OrderStatus.PendingPayment.ToString());

        var dbOrder = await _dbContext.Orders.FirstOrDefaultAsync(o => o.Id == orderResponse.OrderId);
        dbOrder!.Status.Should().Be(OrderStatus.PendingPayment);

        // Không được gọi commit kho vì chưa thanh toán
        _mockFulfillmentClient.Verify(f => f.CommitStockAsync(orderResponse.OrderId, It.IsAny<CancellationToken>()), Times.Never);
    }

    // =========================================================================
    // ORD-CHK-07: IDEMPOTENCY / ANTI-DOUBLE SUBMIT
    // =========================================================================

    [Fact]
    public async Task CreateOrderAsync_ShouldPreventDoubleSubmit_WhenSameQuoteIdCalledTwice()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, sellerId, 100000m, 1);

        var orderService = CreateOrderService();

        var quoteResponse = await orderService.QuoteCheckoutAsync(buyerId, new CheckoutQuoteRequest(
            CartItemIds: new List<Guid> { cart.Items.First().Id },
            ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
            ContactPhone: "0901234567"
        ), CancellationToken.None);

        var createRequest = new CreateOrderRequest(
            QuoteId: quoteResponse.QuoteId,
            PaymentMethod: PaymentMethod.Cod,
            ShippingAddress: "123 Le Loi, Ben Nghe, Quan 1, TP.HCM",
            ContactPhone: "0901234567"
        );

        // Act 1: Lần 1 đặt hàng thành công
        var firstOrder = await orderService.CreateOrderAsync(buyerId, createRequest, CancellationToken.None);
        firstOrder.Should().NotBeNull();

        // Act 2: Lần 2 cố tình gửi lại cùng QuoteId (User double-click hoặc retry)
        var secondAct = () => orderService.CreateOrderAsync(buyerId, createRequest, CancellationToken.None);

        // Assert: Bị chặn ngay lập tức vì QuoteId đã bị consume khỏi Cache
        await secondAct.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "QUOTE_EXPIRED");

        // Database chỉ có DUY NHẤT 1 Order được tạo
        var totalOrders = await _dbContext.Orders.CountAsync();
        totalOrders.Should().Be(1);
    }

    // =========================================================================
    // ORD-CHK-08: WALLET INTERNAL CONTRACT & ERROR HANDLING
    // =========================================================================

    [Fact]
    public async Task CreateOrderAsync_ShouldCallPayOrderAsync_WithOrderIdAndServerCalculatedAmount()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, sellerId, 100000m, 1);

        var orderService = CreateOrderService();

        var quoteResponse = await orderService.QuoteCheckoutAsync(buyerId, new CheckoutQuoteRequest(
            CartItemIds: new List<Guid> { cart.Items.First().Id },
            ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
            ContactPhone: "0901234567"
        ), CancellationToken.None);

        // Act
        var orderResponse = await orderService.CreateOrderAsync(buyerId, new CreateOrderRequest(
            QuoteId: quoteResponse.QuoteId,
            PaymentMethod: PaymentMethod.Wallet,
            ShippingAddress: "123 Le Loi, Ben Nghe, Quan 1, TP.HCM",
            ContactPhone: "0901234567"
        ), CancellationToken.None);

        // Assert: Gọi PayOrderAsync với đúng orderId, buyerId và tổng tiền
        _mockWalletClient.Verify(w => w.PayOrderAsync(
            orderResponse.OrderId,
            buyerId,
            orderResponse.TotalAmount,
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()
        ), Times.Once);
    }

    [Fact]
    public async Task CreateOrderAsync_ShouldFailClosedAndPreserveCart_WhenWalletHasInsufficientBalance()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, Guid.NewGuid(), 100000m, 1);
        var orderService = CreateOrderService();

        var quoteResponse = await orderService.QuoteCheckoutAsync(buyerId, new CheckoutQuoteRequest(
            CartItemIds: new List<Guid> { cart.Items.First().Id },
            ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
            ContactPhone: "0901234567"
        ), CancellationToken.None);

        _mockWalletClient
            .Setup(w => w.PayOrderAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WalletPaymentResult(false, ErrorCode: "INSUFFICIENT_BALANCE", ErrorMessage: "Insufficient wallet balance"));
        _mockWalletClient
            .Setup(w => w.PayOrderAsync(It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WalletPaymentResult(false, ErrorCode: "INSUFFICIENT_BALANCE", ErrorMessage: "Insufficient wallet balance"));

        // Act & Assert
        var act = async () => await orderService.CreateOrderAsync(buyerId, new CreateOrderRequest(
            QuoteId: quoteResponse.QuoteId,
            PaymentMethod: PaymentMethod.Wallet,
            ShippingAddress: "123 Le Loi, Ben Nghe, Quan 1, TP.HCM",
            ContactPhone: "0901234567"
        ), CancellationToken.None);

        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "INSUFFICIENT_WALLET_BALANCE" && e.StatusCode == 400);

        // Verify stock reservation was rolled back
        _mockFulfillmentClient.Verify(f => f.ReleaseStockAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
        _mockFulfillmentClient.Verify(f => f.CommitStockAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        // Verify Cart item was preserved (not removed)
        var remainingCart = await _dbContext.Carts.Include(c => c.Items).FirstAsync(c => c.BuyerId == buyerId);
        remainingCart.Items.Should().NotBeEmpty();

        // Verify no order was saved to database
        var ordersCount = await _dbContext.Orders.CountAsync();
        ordersCount.Should().Be(0);
    }

    [Fact]
    public async Task CreateOrderAsync_ShouldThrowUnsupportedPaymentMethod_WhenVnPayIsRequested()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, Guid.NewGuid(), 100000m, 1);
        var orderService = CreateOrderService();

        var quoteResponse = await orderService.QuoteCheckoutAsync(buyerId, new CheckoutQuoteRequest(
            CartItemIds: new List<Guid> { cart.Items.First().Id },
            ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
            ContactPhone: "0901234567"
        ), CancellationToken.None);

#pragma warning disable CS0618 // Type or member is obsolete
        var request = new CreateOrderRequest(
            QuoteId: quoteResponse.QuoteId,
            PaymentMethod: PaymentMethod.VnPay,
            ShippingAddress: "123 Le Loi, Ben Nghe, Quan 1, TP.HCM",
            ContactPhone: "0901234567"
        );
#pragma warning restore CS0618

        // Act & Assert
        var act = async () => await orderService.CreateOrderAsync(buyerId, request, CancellationToken.None);

        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "UNSUPPORTED_PAYMENT_METHOD" &&
                        e.StatusCode == 400 &&
                        e.Message.Contains("VNPay payment method is no longer supported"));

        _mockFulfillmentClient.Verify(f => f.ReserveStockAsync(It.IsAny<Guid>(), It.IsAny<List<StockReservationItem>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockWalletClient.Verify(w => w.PayOrderAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateOrder_ShouldThrowBuyerActionRestricted_WhenUserIsRestricted()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, sellerId, 100000m, 1);
        var service = CreateOrderService();

        var quoteRequest = new CheckoutQuoteRequest(
            new List<Guid> { cart.Items.First().Id },
            new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Phuong Ben Nghe", "Quan 1", "TP. Ho Chi Minh", 1442, "20101", ProvinceId: 202),
            "0901234567",
            PaymentMethod.Wallet);

        var quote = await service.QuoteCheckoutAsync(buyerId, quoteRequest);

        // Configure mock to deny buyer permission
        _mockUserClient
            .Setup(u => u.CheckBuyerPermissionAsync(buyerId, "buy", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserPermissionCheckResult(false, "BUYER_ACTION_RESTRICTED", "User has an active restriction prohibiting purchase actions."));

        var createOrderRequest = new CreateOrderRequest(
            quote.QuoteId,
            PaymentMethod.Wallet,
            "123 Le Loi, Phuong Ben Nghe, Quan 1, TP. Ho Chi Minh",
            "0901234567");

        // Act & Assert
        var act = async () => await service.CreateOrderAsync(buyerId, createOrderRequest);

        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "BUYER_ACTION_RESTRICTED" && e.Message == "User has an active restriction prohibiting purchase actions.");

        _mockFulfillmentClient.Verify(f => f.ReserveStockAsync(It.IsAny<Guid>(), It.IsAny<List<StockReservationItem>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockWalletClient.Verify(w => w.PayOrderAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // =========================================================================
    // US5: DYNAMIC WEIGHT CALCULATION & ADDRESS VALIDATION TESTS (T026)
    // =========================================================================

    [Theory]
    [InlineData(0, "20101")]
    [InlineData(null, "20101")]
    [InlineData(1442, "")]
    [InlineData(1442, null)]
    public async Task QuoteCheckoutAsync_ShouldThrowInvalidShippingAddress_WhenGhnDistrictOrWardIsMissing(int? districtId, string? wardCode)
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, sellerId, 100000m, 1);
        var service = CreateOrderService();

        var request = new CheckoutQuoteRequest(
            CartItemIds: new List<Guid> { cart.Items.First().Id },
            ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", districtId, wardCode),
            ContactPhone: "0901234567"
        );

        // Act
        var act = () => service.QuoteCheckoutAsync(buyerId, request, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "INVALID_SHIPPING_ADDRESS");
    }

    [Fact]
    public async Task QuoteCheckoutAsync_ShouldCalculateDynamicItemWeights_ForCarrierShippingQuote()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, sellerId, 100000m, 3); // 3 items * 200g = 600g
        var service = CreateOrderService();

        _mockFulfillmentClient
            .Setup(f => f.CalculateShopShippingFeeAsync(It.IsAny<ShopShippingQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(45000m);

        var request = new CheckoutQuoteRequest(
            CartItemIds: new List<Guid> { cart.Items.First().Id },
            ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
            ContactPhone: "0901234567"
        );

        // Act
        var response = await service.QuoteCheckoutAsync(buyerId, request, CancellationToken.None);

        // Assert
        response.Should().NotBeNull();
        response.Shops.Should().HaveCount(1);
        response.Shops[0].ShippingFeeAmount.Should().Be(45000m);

        _mockFulfillmentClient.Verify(f => f.CalculateShopShippingFeeAsync(
            It.Is<ShopShippingQuoteRequest>(r =>
                r.SellerId == sellerId &&
                r.GhnDistrictId == 1442 &&
                r.GhnWardCode == "20101" &&
                r.Items.Count == 1 &&
                r.Items[0].WeightGrams == 200), // Unit chargeable weight is 200g (Fulfillment multiplies by Quantity 3 to get 600g total)
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task QuoteCheckoutAsync_ShouldInvokeVoucherCalculator_AndApplyDiscountsToShops()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, skuId, sellerId, 200000m, 1);

        var mockVoucherCalculator = new Mock<IVoucherDiscountCalculator>();
        mockVoucherCalculator
            .Setup(v => v.CalculateDiscountsAsync(It.IsAny<VoucherCalculationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((VoucherCalculationRequest req, CancellationToken ct) =>
            {
                var dict = new Dictionary<Guid, ShopDiscountBreakdown>
                {
                    [sellerId] = new ShopDiscountBreakdown(ShopDiscountAmount: 30000m, SystemDiscountAmount: 10000m, ShippingDiscountAmount: 0m)
                };
                return new VoucherCalculationResult(dict, new List<string> { "SHOP30K", "SYS10K" }, new List<string>());
            });

        var service = CreateOrderService(mockVoucherCalculator.Object);

        var request = new CheckoutQuoteRequest(
            CartItemIds: new List<Guid> { cart.Items.First().Id },
            ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
            ContactPhone: "0901234567",
            VoucherCodes: new List<string> { "SHOP30K", "SYS10K" }
        );

        // Act
        var response = await service.QuoteCheckoutAsync(buyerId, request, CancellationToken.None);

        // Assert
        response.Should().NotBeNull();
        response.AppliedVouchers.Should().Contain("SHOP30K").And.Contain("SYS10K");
        response.Shops.Should().HaveCount(1);
        var shopQuote = response.Shops[0];
        shopQuote.ShopDiscountAmount.Should().Be(30000m);
        shopQuote.SystemDiscountAmount.Should().Be(10000m);
        shopQuote.DiscountAmount.Should().Be(40000m);
        // Items = 200,000, ShopDiscount = 30,000, SystemDiscount = 10,000, Ship = 30,000
        // SellerReceive = 200,000 - 30,000 = 170,000
        // Markup 0% -> PlatformFee = -10,000
        // Total = 170,000 + (-10,000) + 30,000 = 190,000
        shopQuote.TotalAmount.Should().Be(190000m);

        mockVoucherCalculator.Verify(v => v.CalculateDiscountsAsync(
            It.Is<VoucherCalculationRequest>(r => r.BuyerId == buyerId && r.VoucherCodes.Contains("SHOP30K")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // =========================================================================
    // G-1 step 2: platform fee rate is durable and snapshotted per order
    // =========================================================================

    private async Task SeedPlatformFeeSettingAsync(string percent)
    {
        _dbContext.SystemSettings.Add(new SystemSetting
        {
            Id = Guid.NewGuid(),
            SettingKey = OrderService.PlatformFeeSettingKey,
            SettingValue = percent,
            ValueType = SettingValueType.Decimal,
            Category = SettingCategory.Money
        });
        await _dbContext.SaveChangesAsync();
    }

    private static CheckoutQuoteRequest PlatformFeeQuoteRequest(Guid cartItemId) => new(
        CartItemIds: new List<Guid> { cartItemId },
        ShippingAddress: new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
        ContactPhone: "0901234567",
        PaymentMethod: PaymentMethod.Wallet);

    [Fact]
    public async Task QuoteCheckoutAsync_ShouldReadStoredFee_WhenCacheIsCold_AndRefillCache()
    {
        var buyerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), Guid.NewGuid(), 100000m, 2);
        await SeedPlatformFeeSettingAsync("10");
        var service = CreateOrderService();

        var quote = await service.QuoteCheckoutAsync(buyerId, PlatformFeeQuoteRequest(cart.Items.First().Id), CancellationToken.None);

        var cachedQuote = JsonSerializer.Deserialize<CachedQuote>((await _cache.GetStringAsync($"checkout_quote:{quote.QuoteId}"))!);
        cachedQuote!.PlatformFeePercent.Should().Be(10m);
        (await _cache.GetStringAsync("commerce:platform_fee_percent")).Should().Be("10");
    }

    [Fact]
    public async Task CreateOrderAsync_ShouldSnapshotQuotedFeePercent_EvenWhenRateChangesAfterQuote()
    {
        var buyerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), Guid.NewGuid(), 100000m, 2);
        await SeedPlatformFeeSettingAsync("10");
        var service = CreateOrderService();

        var quote = await service.QuoteCheckoutAsync(buyerId, PlatformFeeQuoteRequest(cart.Items.First().Id), CancellationToken.None);

        // The admin raises the fee after the buyer was quoted.
        var setting = await _dbContext.SystemSettings.SingleAsync(s => s.SettingKey == OrderService.PlatformFeeSettingKey);
        setting.SettingValue = "20";
        await _dbContext.SaveChangesAsync();
        await _cache.SetStringAsync("commerce:platform_fee_percent", "20");

        var order = await service.CreateOrderAsync(buyerId, new CreateOrderRequest(
            QuoteId: quote.QuoteId,
            PaymentMethod: PaymentMethod.Wallet,
            ShippingAddress: "123 Le Loi, Ben Nghe, Quan 1, TP.HCM",
            ContactPhone: "0901234567",
            Note: null), CancellationToken.None);

        var sub = await _dbContext.SubOrders.SingleAsync(s => s.OrderId == order.OrderId);
        sub.PlatformFeePercent.Should().Be(10m);
        sub.PlatformFeeAmount.Should().Be(20000m); // 10% of 200,000, not 20%
        sub.SellerReceiveAmount.Should().Be(180000m);
    }

    [Fact]
    public async Task CreateOrderAsync_ShouldRecordZeroPercent_WhenNoFeeIsConfigured()
    {
        var buyerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), Guid.NewGuid(), 100000m, 2);
        var service = CreateOrderService();

        var quote = await service.QuoteCheckoutAsync(buyerId, PlatformFeeQuoteRequest(cart.Items.First().Id), CancellationToken.None);
        var order = await service.CreateOrderAsync(buyerId, new CreateOrderRequest(
            QuoteId: quote.QuoteId,
            PaymentMethod: PaymentMethod.Wallet,
            ShippingAddress: "123 Le Loi, Ben Nghe, Quan 1, TP.HCM",
            ContactPhone: "0901234567",
            Note: null), CancellationToken.None);

        var sub = await _dbContext.SubOrders.SingleAsync(s => s.OrderId == order.OrderId);
        sub.PlatformFeePercent.Should().Be(0m);
        sub.PlatformFeeAmount.Should().Be(0m);
    }

    [Fact]
    public async Task CreateOrderAsync_ShouldCharge0PercentFee_ForCod_EvenWhenWalletFeeIsConfigured()
    {
        var buyerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), Guid.NewGuid(), 100000m, 2);
        await SeedPlatformFeeSettingAsync("10");
        var service = CreateOrderService();

        var quoteRequest = PlatformFeeQuoteRequest(cart.Items.First().Id) with { PaymentMethod = PaymentMethod.Cod };
        var quote = await service.QuoteCheckoutAsync(buyerId, quoteRequest, CancellationToken.None);
        var order = await service.CreateOrderAsync(buyerId, new CreateOrderRequest(
            QuoteId: quote.QuoteId,
            PaymentMethod: PaymentMethod.Cod,
            ShippingAddress: "123 Le Loi, Ben Nghe, Quan 1, TP.HCM",
            ContactPhone: "0901234567",
            Note: null), CancellationToken.None);

        var sub = await _dbContext.SubOrders.SingleAsync(s => s.OrderId == order.OrderId);
        sub.PlatformFeePercent.Should().Be(0m);
        sub.PlatformFeeAmount.Should().Be(0m);
        sub.SellerReceiveAmount.Should().Be(200000m);
    }

    [Fact]
    public async Task QuoteCheckoutAsync_ShouldRejectPlatformVoucher_WhenPaymentIsCod()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), sellerId, 200000m, 1);
        var calc = new Mock<IVoucherDiscountCalculator>();
        calc.Setup(v => v.CalculateDiscountsAsync(It.IsAny<VoucherCalculationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VoucherCalculationResult(
                new Dictionary<Guid, ShopDiscountBreakdown> { [sellerId] = new ShopDiscountBreakdown(SystemDiscountAmount: 10000m) },
                new List<string> { "SYS10K" }, new List<string>()));
        var service = CreateOrderService(calc.Object);

        var request = PlatformFeeQuoteRequest(cart.Items.First().Id) with
        {
            PaymentMethod = PaymentMethod.Cod,
            VoucherCodes = new List<string> { "SYS10K" }
        };
        var act = () => service.QuoteCheckoutAsync(buyerId, request, CancellationToken.None);

        (await act.Should().ThrowAsync<CommerceDomainException>())
            .Which.ErrorCode.Should().Be("SYSTEM_VOUCHER_NOT_ALLOWED_FOR_COD");
    }

    [Fact]
    public async Task QuoteCheckoutAsync_ShouldAllowShopVoucher_WhenPaymentIsCod()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), sellerId, 200000m, 1);
        var calc = new Mock<IVoucherDiscountCalculator>();
        calc.Setup(v => v.CalculateDiscountsAsync(It.IsAny<VoucherCalculationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VoucherCalculationResult(
                new Dictionary<Guid, ShopDiscountBreakdown> { [sellerId] = new ShopDiscountBreakdown(ShopDiscountAmount: 30000m) },
                new List<string> { "SHOP30K" }, new List<string>()));
        var service = CreateOrderService(calc.Object);

        var request = PlatformFeeQuoteRequest(cart.Items.First().Id) with
        {
            PaymentMethod = PaymentMethod.Cod,
            VoucherCodes = new List<string> { "SHOP30K" }
        };
        var quote = await service.QuoteCheckoutAsync(buyerId, request, CancellationToken.None);

        quote.AppliedVouchers.Should().Contain("SHOP30K");
    }

    // =========================================================================
    // G-1: platform voucher subsidy is reserved per sub-order before the buyer pays (protocol V2)
    // =========================================================================

    private static Mock<IVoucherDiscountCalculator> PlatformVoucherCalculator(Guid sellerId)
    {
        var calc = new Mock<IVoucherDiscountCalculator>();
        calc.Setup(v => v.CalculateDiscountsAsync(It.IsAny<VoucherCalculationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VoucherCalculationResult(
                new Dictionary<Guid, ShopDiscountBreakdown> { [sellerId] = new ShopDiscountBreakdown(SystemDiscountAmount: 10000m) },
                new List<string> { "SYS10K" }, new List<string>()));
        return calc;
    }

    private async Task<(OrderService Service, Guid BuyerId, CheckoutQuoteResponse Quote, Mock<ISettlementService> Settlement)> V2PlatformVoucherQuoteAsync(
        Action<Mock<ISettlementService>>? configure = null)
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), sellerId, 200000m, 1);
        var settlement = new Mock<ISettlementService>();
        settlement.SetupGet(s => s.NewOrderProtocolVersion).Returns(2);
        configure?.Invoke(settlement);
        var service = CreateOrderService(PlatformVoucherCalculator(sellerId).Object, settlement.Object);
        var quote = await service.QuoteCheckoutAsync(buyerId, PlatformFeeQuoteRequest(cart.Items.First().Id) with
        {
            VoucherCodes = new List<string> { "SYS10K" }
        }, CancellationToken.None);
        return (service, buyerId, quote, settlement);
    }

    private static CreateOrderRequest WalletCreateRequest(Guid quoteId) => new(
        QuoteId: quoteId,
        PaymentMethod: PaymentMethod.Wallet,
        ShippingAddress: "123 Le Loi, Ben Nghe, Quan 1, TP.HCM",
        ContactPhone: "0901234567",
        Note: null);

    [Fact]
    public async Task CreateOrderAsync_V2_ShouldApplyThePlatformVoucherWithoutHoldingABudget()
    {
        var (service, buyerId, quote, settlement) = await V2PlatformVoucherQuoteAsync();

        var order = await service.CreateOrderAsync(buyerId, WalletCreateRequest(quote.QuoteId), CancellationToken.None);

        var sub = await _dbContext.SubOrders.SingleAsync(s => s.OrderId == order.OrderId);
        sub.SettlementProtocolVersion.Should().Be(2);
        sub.SystemDiscountAmount.Should().Be(10000m);
        sub.SubsidyState.Should().Be(SubsidyState.None);
        settlement.Verify(s => s.HoldSubsidyAsync(order.OrderId, sub.Id, 10000m, It.IsAny<CancellationToken>()), Times.Never);
        _mockWalletClient.Verify(w => w.PayOrderAsync(order.OrderId, buyerId, It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateOrderAsync_V2_ShouldKeepBudgetUntouched_WhenThePaymentFailsDefinitively()
    {
        var (service, buyerId, quote, settlement) = await V2PlatformVoucherQuoteAsync();
        _mockWalletClient
            .Setup(w => w.PayOrderAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WalletPaymentResult(false, ErrorCode: "INSUFFICIENT_BALANCE", ErrorMessage: "Insufficient wallet balance"));

        var act = () => service.CreateOrderAsync(buyerId, WalletCreateRequest(quote.QuoteId), CancellationToken.None);

        await act.Should().ThrowAsync<CommerceDomainException>();
        settlement.Verify(s => s.HoldSubsidyAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), 10000m, It.IsAny<CancellationToken>()), Times.Never);
        settlement.Verify(s => s.ReleaseSubsidyAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateOrderAsync_WithPlatformVoucher_ShouldUseV2EvenWhenTheDefaultIsV1()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), sellerId, 200000m, 1);
        var settlement = new Mock<ISettlementService>();
        settlement.SetupGet(s => s.NewOrderProtocolVersion).Returns(1);
        var service = CreateOrderService(PlatformVoucherCalculator(sellerId).Object, settlement.Object);
        var quote = await service.QuoteCheckoutAsync(buyerId, PlatformFeeQuoteRequest(cart.Items.First().Id) with { VoucherCodes = new List<string> { "SYS10K" } }, CancellationToken.None);

        var order = await service.CreateOrderAsync(buyerId, WalletCreateRequest(quote.QuoteId), CancellationToken.None);

        (await _dbContext.SubOrders.SingleAsync(s => s.OrderId == order.OrderId)).SettlementProtocolVersion.Should().Be(2);
        settlement.Verify(s => s.HoldSubsidyAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateOrderAsync_WhenExpectedShippingFeeMatches_Succeeds()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), sellerId, 200000m, 1);
        var service = CreateOrderService();

        var quote = await service.QuoteCheckoutAsync(buyerId, PlatformFeeQuoteRequest(cart.Items.First().Id), CancellationToken.None);
        var actualFee = quote.Shops.Sum(s => s.ShippingFeeAmount);

        var request = WalletCreateRequest(quote.QuoteId) with { ExpectedShippingFee = actualFee };
        var order = await service.CreateOrderAsync(buyerId, request, CancellationToken.None);

        order.Should().NotBeNull();
        order.TotalAmount.Should().Be(quote.GrandTotal);
    }

    [Fact]
    public async Task CreateOrderAsync_WhenExpectedShippingFeeMismatches_Throws409Conflict()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), sellerId, 200000m, 1);
        var service = CreateOrderService();

        var quote = await service.QuoteCheckoutAsync(buyerId, PlatformFeeQuoteRequest(cart.Items.First().Id), CancellationToken.None);
        var actualFee = quote.Shops.Sum(s => s.ShippingFeeAmount);

        // FE sends a fee that differs from the server quote (e.g. stale fee)
        var staleFee = actualFee + 10000m;
        var request = WalletCreateRequest(quote.QuoteId) with { ExpectedShippingFee = staleFee };

        var act = () => service.CreateOrderAsync(buyerId, request, CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<CommerceDomainException>()).Which;
        ex.ErrorCode.Should().Be("SHIPPING_FEE_MISMATCH");
        ex.StatusCode.Should().Be(409);
    }

    [Fact]
    public async Task QuoteCheckoutAsync_ShouldThrow400_WhenVoucherIsRejectedOrNotFound()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), sellerId, 200000m, 1);

        var calc = new Commerce.Application.Services.Discount.VoucherDiscountCalculator(
            _dbContext,
            new Commerce.Application.Services.Discount.VoucherCalculationEngine());
        var service = CreateOrderService(calc);

        var request = PlatformFeeQuoteRequest(cart.Items.First().Id) with
        {
            VoucherCodes = new List<string> { "NO_SUCH_VOUCHER" }
        };

        var act = () => service.QuoteCheckoutAsync(buyerId, request, CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<CommerceDomainException>()).Which;
        ex.ErrorCode.Should().Be("VOUCHER_NOT_FOUND");
        ex.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task CreateOrderAsync_ShouldThrow409_WhenCachedQuoteHasRejectedVouchers()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), sellerId, 200000m, 1);

        var calc = new Mock<IVoucherDiscountCalculator>();
        calc.Setup(v => v.CalculateDiscountsAsync(It.IsAny<VoucherCalculationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VoucherCalculationResult(
                new Dictionary<Guid, ShopDiscountBreakdown> { [sellerId] = new ShopDiscountBreakdown() },
                new List<string>(),
                new List<string> { "EXPIRED50" },
                new List<string> { "Voucher expired." },
                null,
                new Dictionary<string, string> { ["EXPIRED50"] = "EXPIRED" }));

        var service = CreateOrderService(calc.Object);
        var act = () => service.QuoteCheckoutAsync(
            buyerId,
            PlatformFeeQuoteRequest(cart.Items.First().Id) with { VoucherCodes = new List<string> { "EXPIRED50" } },
            CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<CommerceDomainException>()).Which;
        ex.ErrorCode.Should().Be("VOUCHER_EXPIRED");
        ex.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task GetOrderDetailAndSubOrderDetail_ShouldResolveShopNameAndSplitSystemVoucherPerSubOrder()
    {
        var buyerId = Guid.NewGuid();
        var sellerA = Guid.NewGuid();
        var sellerB = Guid.NewGuid();
        var skuA = Guid.NewGuid();
        var skuB = Guid.NewGuid();
        var prodA = Guid.NewGuid();
        var prodB = Guid.NewGuid();

        _mockUserClient
            .Setup(u => u.GetSellerShopAsync(sellerA, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SellerShopResult(true, Guid.NewGuid(), "Cua Hang Alpha"));
        _mockUserClient
            .Setup(u => u.GetSellerShopAsync(sellerB, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SellerShopResult(true, Guid.NewGuid(), "Cua Hang Beta"));

        _mockCatalogClient
            .Setup(c => c.GetSkuBatchDetailsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, CatalogProductCheckResult>
            {
                [skuA] = new(skuA, prodA, sellerA, "Item A", 100000m, true, 100),
                [skuB] = new(skuB, prodB, sellerB, "Item B", 200000m, true, 100)
            });

        var cart = new Cart
        {
            Id = Guid.NewGuid(),
            BuyerId = buyerId,
            Status = CartStatus.Active,
            ItemCount = 2,
            SubtotalAmount = 300000m,
            LastActivityAt = DateTimeOffset.UtcNow
        };
        var itemA = new CartItem { Id = Guid.NewGuid(), CartId = cart.Id, ProductId = prodA, SkuId = skuA, SellerId = sellerA, ProductNameSnapshot = "Item A", Quantity = 1, UnitPriceSnapshot = 100000m };
        var itemB = new CartItem { Id = Guid.NewGuid(), CartId = cart.Id, ProductId = prodB, SkuId = skuB, SellerId = sellerB, ProductNameSnapshot = "Item B", Quantity = 1, UnitPriceSnapshot = 200000m };
        cart.Items.Add(itemA);
        cart.Items.Add(itemB);
        _dbContext.Carts.Add(cart);

        _dbContext.DiscountCodes.Add(new DiscountCode
        {
            Id = Guid.NewGuid(),
            Code = "SYS10",
            Name = "10% System",
            ScopeType = DiscountScopeType.System,
            DiscountType = DiscountType.Percentage,
            DiscountValue = 10m,
            MinOrderAmount = 0m,
            MaxUsesTotal = 100,
            MaxUsesPerUser = 5,
            Status = DiscountStatus.Active,
            IsVisible = true
        });
        await _dbContext.SaveChangesAsync();

        var engine = new Commerce.Application.Services.Discount.VoucherCalculationEngine();
        var calc = new Commerce.Application.Services.Discount.VoucherDiscountCalculator(_dbContext, engine);
        var lifecycle = new Commerce.Application.Services.Discount.VoucherLifecycleService(_dbContext);
        var service = new OrderService(
            _dbContext, _mockWalletClient.Object, _mockFulfillmentClient.Object,
            _mockCatalogClient.Object, _mockUserClient.Object, _cache, _mockLogger.Object, calc, lifecycle);

        var quote = await service.QuoteCheckoutAsync(
            buyerId,
            new CheckoutQuoteRequest(
                new List<Guid> { itemA.Id, itemB.Id },
                new ShippingAddressInput("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101", ProvinceId: 202),
                "0901234567",
                PaymentMethod.Wallet,
                null,
                new List<string> { "SYS10" }),
            CancellationToken.None);

        quote.Shops.First(s => s.SellerId == sellerA).ShopName.Should().Be("Cua Hang Alpha");
        quote.Shops.First(s => s.SellerId == sellerB).ShopName.Should().Be("Cua Hang Beta");

        var created = await service.CreateOrderAsync(buyerId, WalletCreateRequest(quote.QuoteId), CancellationToken.None);
        var orderDetail = await service.GetOrderDetailAsync(buyerId, created.OrderId, CancellationToken.None);

        var subA = orderDetail.SubOrders.First(s => s.SellerId == sellerA);
        var subB = orderDetail.SubOrders.First(s => s.SellerId == sellerB);

        subA.ShopName.Should().Be("Cua Hang Alpha");
        subB.ShopName.Should().Be("Cua Hang Beta");
        subA.AppliedVouchers.Should().ContainSingle(v => v.Code == "SYS10" && v.DiscountAmount == 10000m);
        subB.AppliedVouchers.Should().ContainSingle(v => v.Code == "SYS10" && v.DiscountAmount == 20000m);

        var subDetailA = await service.GetSubOrderDetailAsync(buyerId, subA.SubOrderId, CancellationToken.None);
        subDetailA.ShopName.Should().Be("Cua Hang Alpha");
        subDetailA.AppliedVouchers.Should().ContainSingle(v => v.Code == "SYS10" && v.DiscountAmount == 10000m);
    }

    [Fact]
    public async Task CreateOrderAndSellerAccept_ShouldPreserveInitialAndAwaitingSellerMilestones_InTimeline_ForBothWalletAndCod()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var cart = await SeedCartWithItemAsync(buyerId, Guid.NewGuid(), sellerId, 200000m, 1);
        _mockFulfillmentClient
            .Setup(f => f.CreateShipmentAsync(It.IsAny<ShipmentCreationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShipmentCreationResult("GHN-999", "GHN", "https://label"));

        var service = CreateOrderService();

        // 1. Wallet order
        var walletQuote = await service.QuoteCheckoutAsync(buyerId, PlatformFeeQuoteRequest(cart.Items.First().Id), CancellationToken.None);
        var walletOrder = await service.CreateOrderAsync(buyerId, WalletCreateRequest(walletQuote.QuoteId), CancellationToken.None);
        var walletSubId = walletOrder.SubOrderIds.Single();

        var tlWalletBefore = await service.GetShipmentTimelineAsync(buyerId, walletSubId, CancellationToken.None);
        tlWalletBefore.Timeline.Select(t => t.Status).Should().ContainInOrder("PendingPayment", "Paid");

        await service.SellerAcceptSubOrderAsync(sellerId, walletOrder.OrderId, new SellerAcceptOrderRequest(walletSubId), CancellationToken.None);
        var tlWalletAfter = await service.GetShipmentTimelineAsync(buyerId, walletSubId, CancellationToken.None);
        tlWalletAfter.Timeline.Select(t => t.Status).Should().ContainInOrder("PendingPayment", "Paid", "Confirmed");

        // 2. COD order (distinct buyer so active cart is isolated)
        var codBuyerId = Guid.NewGuid();
        var codSku = Guid.NewGuid();
        var codCart = await SeedCartWithItemAsync(codBuyerId, codSku, sellerId, 150000m, 1);
        var codQuote = await service.QuoteCheckoutAsync(
            codBuyerId,
            PlatformFeeQuoteRequest(codCart.Items.First().Id) with { PaymentMethod = PaymentMethod.Cod },
            CancellationToken.None);
        var codOrder = await service.CreateOrderAsync(
            codBuyerId,
            WalletCreateRequest(codQuote.QuoteId) with { PaymentMethod = PaymentMethod.Cod },
            CancellationToken.None);
        var codSubId = codOrder.SubOrderIds.Single();

        var tlCodBefore = await service.GetShipmentTimelineAsync(codBuyerId, codSubId, CancellationToken.None);
        tlCodBefore.Timeline.Should().ContainSingle(t => t.Status == "PendingPayment");

        await service.SellerAcceptSubOrderAsync(sellerId, codOrder.OrderId, new SellerAcceptOrderRequest(codSubId), CancellationToken.None);
        var tlCodAfter = await service.GetShipmentTimelineAsync(codBuyerId, codSubId, CancellationToken.None);
        tlCodAfter.Timeline.Select(t => t.Status).Should().ContainInOrder("PendingPayment", "Confirmed");
    }

    [Fact]
    public async Task CreateOrderAsync_ShouldAttributeShopVouchersToCorrectSubOrders_RegardlessOfVoucherGuidOrder()
    {
        var buyerId = Guid.NewGuid();
        var sellerA = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var sellerB = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var skuA = Guid.NewGuid();
        var skuB = Guid.NewGuid();
        var prodA = Guid.NewGuid();
        var prodB = Guid.NewGuid();

        _mockCatalogClient
            .Setup(c => c.GetSkuBatchDetailsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, CatalogProductCheckResult>
            {
                [skuA] = new(skuA, prodA, sellerA, "Item A", 100000m, true, 100),
                [skuB] = new(skuB, prodB, sellerB, "Item B", 200000m, true, 100)
            });

        var cart = new Cart { Id = Guid.NewGuid(), BuyerId = buyerId, Status = CartStatus.Active, ItemCount = 2, SubtotalAmount = 300000m };
        var itemA = new CartItem { Id = Guid.NewGuid(), CartId = cart.Id, ProductId = prodA, SkuId = skuA, SellerId = sellerA, ProductNameSnapshot = "Item A", Quantity = 1, UnitPriceSnapshot = 100000m };
        var itemB = new CartItem { Id = Guid.NewGuid(), CartId = cart.Id, ProductId = prodB, SkuId = skuB, SellerId = sellerB, ProductNameSnapshot = "Item B", Quantity = 1, UnitPriceSnapshot = 200000m };
        cart.Items.Add(itemA);
        cart.Items.Add(itemB);
        _dbContext.Carts.Add(cart);

        // Deliberately assign smaller GUID to sellerB's voucher so ReserveVouchersAsync sorts it before sellerA's voucher
        _dbContext.DiscountCodes.AddRange(
            new DiscountCode
            {
                Id = Guid.Parse("99999999-9999-9999-9999-999999999999"),
                Code = "VOUCHER_A", Name = "Shop A", ScopeType = DiscountScopeType.Shop, OwnerSellerId = sellerA,
                DiscountType = DiscountType.FixedAmount, DiscountValue = 10000m, Status = DiscountStatus.Active, IsVisible = true
            },
            new DiscountCode
            {
                Id = Guid.Parse("00000000-0000-0000-0000-000000000001"),
                Code = "VOUCHER_B", Name = "Shop B", ScopeType = DiscountScopeType.Shop, OwnerSellerId = sellerB,
                DiscountType = DiscountType.FixedAmount, DiscountValue = 20000m, Status = DiscountStatus.Active, IsVisible = true
            });
        await _dbContext.SaveChangesAsync();

        var engine = new Commerce.Application.Services.Discount.VoucherCalculationEngine();
        var calc = new Commerce.Application.Services.Discount.VoucherDiscountCalculator(_dbContext, engine);
        var lifecycle = new Commerce.Application.Services.Discount.VoucherLifecycleService(_dbContext);
        var service = new OrderService(
            _dbContext, _mockWalletClient.Object, _mockFulfillmentClient.Object,
            _mockCatalogClient.Object, _mockUserClient.Object, _cache, _mockLogger.Object, calc, lifecycle);

        var quote = await service.QuoteCheckoutAsync(
            buyerId,
            PlatformFeeQuoteRequest(itemA.Id) with { CartItemIds = new List<Guid> { itemA.Id, itemB.Id }, VoucherCodes = new List<string> { "VOUCHER_A", "VOUCHER_B" } },
            CancellationToken.None);
        var created = await service.CreateOrderAsync(buyerId, WalletCreateRequest(quote.QuoteId), CancellationToken.None);
        var orderDetail = await service.GetOrderDetailAsync(buyerId, created.OrderId, CancellationToken.None);

        var subA = orderDetail.SubOrders.First(s => s.SellerId == sellerA);
        var subB = orderDetail.SubOrders.First(s => s.SellerId == sellerB);

        subA.AppliedVouchers.Should().ContainSingle(v => v.Code == "VOUCHER_A" && v.DiscountAmount == 10000m);
        subB.AppliedVouchers.Should().ContainSingle(v => v.Code == "VOUCHER_B" && v.DiscountAmount == 20000m);
    }

    [Fact]
    public async Task CreateOrderAsync_WhenPriceDropBreaksVoucherMinOrder_RefreshesCartSnapshotBeforeThrowing()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var prodId = Guid.NewGuid();

        var cart = new Cart { Id = Guid.NewGuid(), BuyerId = buyerId, Status = CartStatus.Active, ItemCount = 1, SubtotalAmount = 300000m };
        var cartItem = new CartItem { Id = Guid.NewGuid(), CartId = cart.Id, ProductId = prodId, SkuId = skuId, SellerId = sellerId, ProductNameSnapshot = "Drop Item", Quantity = 1, UnitPriceSnapshot = 300000m };
        cart.Items.Add(cartItem);
        _dbContext.Carts.Add(cart);
        _dbContext.DiscountCodes.Add(new DiscountCode
        {
            Id = Guid.NewGuid(), Code = "MIN280", Name = "Min 280k", ScopeType = DiscountScopeType.Shop, OwnerSellerId = sellerId,
            DiscountType = DiscountType.FixedAmount, DiscountValue = 30000m, MinOrderAmount = 280000m, Status = DiscountStatus.Active, IsVisible = true
        });
        await _dbContext.SaveChangesAsync();

        _mockCatalogClient
            .Setup(c => c.GetSkuBatchDetailsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, CatalogProductCheckResult>
            {
                [skuId] = new(skuId, prodId, sellerId, "Drop Item", 300000m, true, 100)
            });

        var engine = new Commerce.Application.Services.Discount.VoucherCalculationEngine();
        var calc = new Commerce.Application.Services.Discount.VoucherDiscountCalculator(_dbContext, engine);
        var lifecycle = new Commerce.Application.Services.Discount.VoucherLifecycleService(_dbContext);
        var service = new OrderService(
            _dbContext, _mockWalletClient.Object, _mockFulfillmentClient.Object,
            _mockCatalogClient.Object, _mockUserClient.Object, _cache, _mockLogger.Object, calc, lifecycle);

        var quote = await service.QuoteCheckoutAsync(
            buyerId,
            PlatformFeeQuoteRequest(cartItem.Id) with { VoucherCodes = new List<string> { "MIN280" } },
            CancellationToken.None);

        // Catalog price drops below 280k before CreateOrderAsync
        _mockCatalogClient
            .Setup(c => c.GetSkuBatchDetailsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, CatalogProductCheckResult>
            {
                [skuId] = new(skuId, prodId, sellerId, "Drop Item", 250000m, true, 100)
            });

        var act = () => service.CreateOrderAsync(buyerId, WalletCreateRequest(quote.QuoteId), CancellationToken.None);
        (await act.Should().ThrowAsync<CommerceDomainException>()).Which.ErrorCode.Should().Be("VOUCHER_NO_LONGER_VALID");

        var updatedItem = await _dbContext.CartItems.FirstAsync(i => i.Id == cartItem.Id);
        updatedItem.UnitPriceSnapshot.Should().Be(250000m);
    }

    [Fact]
    public async Task CreateOrderAsync_WithStripePayment_ShouldInitiateDirectPaymentAndReturnPaymentUrl()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var skuId = Guid.NewGuid();
        var prodId = Guid.NewGuid();

        var cart = new Cart { Id = Guid.NewGuid(), BuyerId = buyerId, Status = CartStatus.Active, ItemCount = 1, SubtotalAmount = 200000m };
        var cartItem = new CartItem { Id = Guid.NewGuid(), CartId = cart.Id, ProductId = prodId, SkuId = skuId, SellerId = sellerId, ProductNameSnapshot = "Stripe Item", Quantity = 2, UnitPriceSnapshot = 100000m };
        cart.Items.Add(cartItem);
        _dbContext.Carts.Add(cart);
        await _dbContext.SaveChangesAsync();

        _mockCatalogClient
            .Setup(c => c.GetSkuBatchDetailsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, CatalogProductCheckResult>
            {
                [skuId] = new(skuId, prodId, sellerId, "Stripe Item", 100000m, true, 50)
            });

        var directTxId = Guid.NewGuid().ToString("D");
        _mockWalletClient
            .Setup(w => w.InitiateDirectPaymentAsync(It.IsAny<Guid>(), buyerId, 230000m, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WalletDirectPaymentResult(true, directTxId, "https://checkout.stripe.com/c/pay/cs_test_stripe_order"));

        var service = CreateOrderService();
        var quote = await service.QuoteCheckoutAsync(
            buyerId,
            PlatformFeeQuoteRequest(cartItem.Id) with { PaymentMethod = PaymentMethod.Stripe },
            CancellationToken.None);

        var created = await service.CreateOrderAsync(
            buyerId,
            WalletCreateRequest(quote.QuoteId) with { PaymentMethod = PaymentMethod.Stripe },
            CancellationToken.None);

        created.Status.Should().Be("PendingPayment");
        created.PaymentUrl.Should().Be("https://checkout.stripe.com/c/pay/cs_test_stripe_order");
        created.PaymentDeadlineAt.Should().BeCloseTo(DateTimeOffset.UtcNow.AddMinutes(OrderService.StripePaymentDeadlineMinutes), TimeSpan.FromMinutes(1));
        _mockWalletClient.Verify(w => w.PayOrderAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockWalletClient.Verify(w => w.InitiateDirectPaymentAsync(created.OrderId, buyerId, 230000m, It.IsAny<CancellationToken>()), Times.Once);
        _mockFulfillmentClient.Verify(f => f.ReserveStockAsync(created.OrderId, It.IsAny<List<StockReservationItem>>(), OrderService.StripePaymentDeadlineMinutes, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RepayOrderAsync_WithStripePayment_WhenWalletAlreadyPaid_ShouldMarkOrderPaidAndCommitStock()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var subId = Guid.NewGuid();
        var directTxId = Guid.NewGuid();

        var order = new Order
        {
            Id = orderId,
            BuyerId = buyerId,
            Status = OrderStatus.PendingPayment,
            TotalAmount = 230000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(20)
        };
        order.SubOrders.Add(new SubOrder
        {
            Id = subId,
            SubOrderNo = "SUB-STRIPE-01",
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = sellerId,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Stripe,
            TotalAmount = 230000m,
            ShippingAddress = new ShippingAddressSnapshot("Buyer", "0901234567", "123 Le Loi", "Ben Nghe", "District 1", "Ho Chi Minh"),
            ContactPhone = "0901234567",
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(20)
        });
        _dbContext.Orders.Add(order);
        await _dbContext.SaveChangesAsync();

        _mockWalletClient
            .Setup(w => w.GetDirectPaymentStatusAsync(orderId, buyerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WalletDirectPaymentStatusResult(true, directTxId.ToString("D"), "Success", 230000m, "pi_test_123"));

        var service = CreateOrderService();
        var response = await service.RepayOrderAsync(buyerId, orderId, CancellationToken.None);

        response.Status.Should().Be("Paid");
        response.PaymentUrl.Should().BeNull();
        response.WalletTransactionId.Should().Be(directTxId);
        order.Status.Should().Be(OrderStatus.Paid);
        order.SubOrders.First().Status.Should().Be(SubOrderStatus.Paid);
        _mockFulfillmentClient.Verify(f => f.CommitStockAsync(orderId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CancelSubOrderAsync_ShouldRefundToWallet_WhenPaidViaStripe()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var subId = Guid.NewGuid();

        var order = new Order
        {
            Id = orderId,
            BuyerId = buyerId,
            Status = OrderStatus.Paid,
            TotalAmount = 150000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(20)
        };
        var subOrder = new SubOrder
        {
            Id = subId,
            SubOrderNo = "SUB-STRIPE-CANCEL",
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = sellerId,
            Status = SubOrderStatus.Paid,
            PaymentMethod = PaymentMethod.Stripe,
            ItemsAmount = 120000m,
            ShippingFeeAmount = 30000m,
            TotalAmount = 150000m,
            PaidAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            ShippingAddress = new ShippingAddressSnapshot("Buyer", "0901234567", "123 Le Loi", "Ben Nghe", "District 1", "Ho Chi Minh"),
            ContactPhone = "0901234567",
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(20)
        };
        order.SubOrders.Add(subOrder);
        _dbContext.Orders.Add(order);
        await _dbContext.SaveChangesAsync();

        _mockWalletClient
            .Setup(w => w.RefundSubOrderPaymentAsync(subId, orderId, buyerId.ToString(), 150000m, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(WalletRefundResult.Success(Guid.NewGuid(), false));

        var service = CreateOrderService();
        var cancelResult = await service.CancelSubOrderAsync(buyerId, subId, new CancelSubOrderRequest(CancellationReasonCode.BuyerChangedMind, "Cancel Stripe order"), CancellationToken.None);

        cancelResult.Status.Should().Be("Cancelled");
        cancelResult.RefundAmount.Should().Be(150000m);
        _mockWalletClient.Verify(w => w.RefundSubOrderPaymentAsync(subId, orderId, buyerId.ToString(), 150000m, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
