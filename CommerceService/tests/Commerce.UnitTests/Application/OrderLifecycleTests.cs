namespace Commerce.UnitTests.Application;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Commerce.Application.Interfaces;
using Commerce.Application.Services.Order;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;
using Commerce.Domain.Exceptions;
using Commerce.Domain.ValueObjects;
using Commerce.UnitTests.Common;
using FluentAssertions;
using Moq;
using Xunit;

public class OrderLifecycleTests : IDisposable
{
    private readonly TestCommerceDbContext _dbContext;
    private readonly Mock<IWalletClient> _mockWalletClient = new();
    private readonly Mock<IFulfillmentClient> _mockFulfillmentClient = FulfillmentMocks.WithConfirmedLocations();
    private readonly Mock<ICatalogClient> _mockCatalogClient = new();
    private readonly Mock<IUserClient> _mockUserClient = new();
    private readonly Mock<ILogger<OrderService>> _mockLogger = new();
    private readonly IDistributedCache _cache;

    public OrderLifecycleTests()
    {
        _dbContext = TestDbContextFactory.CreateInMemoryDbContext();
        _cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

        _mockUserClient
            .Setup(u => u.AdjustReputationAsync(It.IsAny<ReputationAdjustRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReputationAdjustResponse(Guid.NewGuid(), "Seller", false, false, 65, 66, 1, "Standard"));

        _mockUserClient
            .Setup(u => u.CreatePenaltyAsync(It.IsAny<UserPenaltyRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserPenaltyResponse(Guid.NewGuid(), "Seller", false, Guid.NewGuid(), 66, 61, -5, "Standard"));

        _mockFulfillmentClient
            .Setup(f => f.ReleaseStockAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _mockFulfillmentClient
            .Setup(f => f.ReleaseSubOrderStockAsync(It.IsAny<Guid>(), It.IsAny<List<StockReservationItem>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _mockFulfillmentClient
            .Setup(f => f.ReleaseSubOrderStockAsync(It.IsAny<Guid>(), It.IsAny<List<StockReservationItem>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _mockFulfillmentClient
            .Setup(f => f.CancelShipmentAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _mockFulfillmentClient
            .Setup(f => f.CreateShipmentAsync(It.IsAny<ShipmentCreationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShipmentCreationResult("GHN-TRACK-001", "GHN", "https://label.pdf"));

        _mockWalletClient
            .Setup(w => w.RefundSubOrderPaymentAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(WalletRefundResult.Success());

        _mockWalletClient
            .Setup(w => w.SettleSellerSubOrderAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
    }

    private OrderService CreateOrderService()
    {
        return new OrderService(
            _dbContext,
            _mockWalletClient.Object,
            _mockFulfillmentClient.Object,
            _mockCatalogClient.Object,
            _mockUserClient.Object,
            _cache,
            _mockLogger.Object);
    }

    private async Task<(Order order, SubOrder subOrder)> SeedOrderWithSubOrderAsync(
        Guid buyerId,
        Guid sellerId,
        OrderStatus orderStatus = OrderStatus.PendingPayment,
        SubOrderStatus subOrderStatus = SubOrderStatus.PendingPayment,
        PaymentMethod paymentMethod = PaymentMethod.Wallet)
    {
        var orderId = Guid.NewGuid();
        var subOrderId = Guid.NewGuid();

        var order = new Order
        {
            Id = orderId,
            BuyerId = buyerId,
            Status = orderStatus,
            TotalAmount = 250000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            PaymentAttemptCount = 1
        };

        var subOrder = new SubOrder
        {
            Id = subOrderId,
            SubOrderNo = $"SUB-{DateTime.UtcNow:yyyyMMdd}-001",
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = sellerId,
            Status = subOrderStatus,
            PaymentMethod = paymentMethod,
            ShippingAddress = new ShippingAddressSnapshot("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM"),
            ContactPhone = "0901234567",
            ItemsAmount = 220000m,
            ShippingFeeAmount = 30000m,
            TotalAmount = 250000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            PaidAt = orderStatus == OrderStatus.Paid ? DateTimeOffset.UtcNow : null
        };

        order.SubOrders.Add(subOrder);
        _dbContext.Orders.Add(order);
        await _dbContext.SaveChangesAsync();

        return (order, subOrder);
    }

    // =========================================================================
    // ORD-LIFE-SUB-CANCEL: BUYER CANCEL INDEPENDENT SUB-ORDER
    // =========================================================================

    [Fact]
    public async Task CancelSubOrderAsync_ShouldCancelSubOrderAndReleaseStock_WhenPendingPayment()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.PendingPayment, SubOrderStatus.PendingPayment);
        subOrder.Items.Add(new SubOrderItem
        {
            Id = Guid.NewGuid(),
            SubOrderId = subOrder.Id,
            SellerId = sellerId,
            ProductId = Guid.NewGuid(),
            SkuId = Guid.NewGuid(),
            ProductNameSnapshot = "Product Test",
            Quantity = 1,
            UnitPrice = 220000m,
            UnitPriceAfterDiscount = 220000m,
            LineTotal = 220000m
        });
        await _dbContext.SaveChangesAsync();

        var service = CreateOrderService();
        var request = new CancelSubOrderRequest(CancellationReasonCode.BuyerChangedMind, "Changed mind");

        // Act
        var response = await service.CancelSubOrderAsync(buyerId, subOrder.Id, request, CancellationToken.None);

        // Assert
        response.Status.Should().Be(SubOrderStatus.Cancelled.ToString());
        response.RefundAmount.Should().Be(0m);
        response.InventoryReleased.Should().BeTrue();

        var updatedOrder = await _dbContext.Orders.Include(o => o.SubOrders).FirstOrDefaultAsync(o => o.Id == order.Id);
        updatedOrder!.Status.Should().Be(OrderStatus.Cancelled);
        updatedOrder.SubOrders.First().Status.Should().Be(SubOrderStatus.Cancelled);

        var cancellation = await _dbContext.OrderCancellations.FirstOrDefaultAsync(c => c.SubOrderId == subOrder.Id);
        cancellation.Should().NotBeNull();
        cancellation!.ReasonCode.Should().Be(CancellationReasonCode.BuyerChangedMind);

        _mockFulfillmentClient.Verify(f => f.ReleaseSubOrderStockAsync(
            order.Id,
            It.Is<List<StockReservationItem>>(items => items.Count == 1 && items[0].SellerId == sellerId),
            "BuyerCancelledSubOrder",
            It.IsAny<CancellationToken>()), Times.Once);

        _mockWalletClient.Verify(w => w.RefundSubOrderPaymentAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CancelSubOrderAsync_ShouldCancelSubOrderAndRefundExactDiscountedTotal_WhenPaidViaWalletWithDiscountsAndHeldSubsidy()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Paid);

        subOrder.Items.Add(new SubOrderItem
        {
            Id = Guid.NewGuid(),
            SubOrderId = subOrder.Id,
            SellerId = sellerId,
            ProductId = Guid.NewGuid(),
            SkuId = Guid.NewGuid(),
            ProductNameSnapshot = "Discounted Product",
            Quantity = 2,
            UnitPrice = 250000m,
            UnitPriceAfterDiscount = 225000m,
            LineTotal = 500000m
        });
        subOrder.CalculateFinancials(
            shippingFee: 30000m,
            shopDiscount: 30000m,
            systemDiscount: 20000m,
            platformMarkupPercent: 5m,
            productDiscount: 50000m);
        // 500,000 - 50,000 (product) - 30,000 (shop) - 20,000 (system) + 30,000 (shipping) = 430,000
        subOrder.TotalAmount.Should().Be(430000m);
        subOrder.SubsidyState = SubsidyState.Held;
        order.TotalAmount = subOrder.TotalAmount;
        await _dbContext.SaveChangesAsync();

        var mockSettlement = new Mock<ISettlementService>();
        mockSettlement
            .Setup(s => s.ReleaseSubsidyAsync(subOrder.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var service = new OrderService(
            _dbContext,
            _mockWalletClient.Object,
            _mockFulfillmentClient.Object,
            _mockCatalogClient.Object,
            _mockUserClient.Object,
            _cache,
            _mockLogger.Object,
            settlementService: mockSettlement.Object);

        var request = new CancelSubOrderRequest(CancellationReasonCode.BuyerChangedMind, "Cancelled before seller confirmation");

        // Act
        var response = await service.CancelSubOrderAsync(buyerId, subOrder.Id, request, CancellationToken.None);

        // Assert: cancellation before seller confirmation refunds the paid total, including shipping.
        response.Status.Should().Be(SubOrderStatus.Cancelled.ToString());
        response.RefundAmount.Should().Be(430000m);
        response.InventoryReleased.Should().BeTrue();
        response.CarrierShipmentCancelled.Should().BeFalse();

        var updatedSubOrder = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder.Id);
        updatedSubOrder!.Status.Should().Be(SubOrderStatus.Cancelled);
        updatedSubOrder.SubsidyState.Should().Be(SubsidyState.Released);

        var refund = await _dbContext.OrderRefunds.FirstOrDefaultAsync(r => r.SubOrderId == subOrder.Id);
        refund.Should().NotBeNull();
        refund!.Amount.Should().Be(430000m);
        refund.Status.Should().Be(RefundStatus.Completed);

        _mockWalletClient.Verify(w => w.RefundSubOrderPaymentAsync(
            subOrder.Id,
            order.Id,
            buyerId.ToString(),
            430000m,
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);

        mockSettlement.Verify(s => s.ReleaseSubsidyAsync(subOrder.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(PaymentMethod.Wallet, false)]
    [InlineData(PaymentMethod.Stripe, false)]
    [InlineData(PaymentMethod.Wallet, true)]
    [InlineData(PaymentMethod.Stripe, true)]
    public async Task CancelSubOrderAsync_ReportsWalletOutcomeForPaidOrders(PaymentMethod paymentMethod, bool refunded)
    {
        var buyerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(
            buyerId, Guid.NewGuid(), OrderStatus.Paid, SubOrderStatus.Paid);
        subOrder.PaymentMethod = paymentMethod;
        await _dbContext.SaveChangesAsync();
        var transactionId = refunded ? Guid.NewGuid() : (Guid?)null;
        _mockWalletClient
            .Setup(w => w.RefundSubOrderPaymentAsync(subOrder.Id, order.Id, buyerId.ToString(),
                subOrder.TotalAmount, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(refunded
                ? WalletRefundResult.Success(transactionId, replayed: false)
                : WalletRefundResult.Failure("FEATURE_DISABLED"));

        var response = await CreateOrderService().CancelSubOrderAsync(buyerId, subOrder.Id, new CancelSubOrderRequest());

        response.Status.Should().Be(SubOrderStatus.Cancelled.ToString());
        var refund = await _dbContext.OrderRefunds.SingleAsync(item => item.SubOrderId == subOrder.Id);
        var expectedStatus = refunded ? RefundStatus.Completed : RefundStatus.WalletPending;
        refund.Status.Should().Be(expectedStatus);
        refund.RefundTransactionId.Should().Be(transactionId);
        refund.FailureCode.Should().Be(refunded ? null : "FEATURE_DISABLED");
        response.RefundStatus.Should().Be(expectedStatus.ToString());
        response.RefundTransactionId.Should().Be(transactionId);
    }

    [Fact]
    public async Task CancelSubOrderAsync_ShouldSucceedFailSafe_WhenSubsidyReleaseThrows()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Paid);
        subOrder.SubsidyState = SubsidyState.Held;
        await _dbContext.SaveChangesAsync();

        var mockSettlement = new Mock<ISettlementService>();
        mockSettlement
            .Setup(s => s.ReleaseSubsidyAsync(subOrder.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Transient settlement error"));

        var service = new OrderService(
            _dbContext,
            _mockWalletClient.Object,
            _mockFulfillmentClient.Object,
            _mockCatalogClient.Object,
            _mockUserClient.Object,
            _cache,
            _mockLogger.Object,
            settlementService: mockSettlement.Object);

        // Act
        var response = await service.CancelSubOrderAsync(buyerId, subOrder.Id, new CancelSubOrderRequest(), CancellationToken.None);

        // Assert
        response.Status.Should().Be(SubOrderStatus.Cancelled.ToString());
        response.RefundAmount.Should().Be(subOrder.TotalAmount);

        var updatedSubOrder = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder.Id);
        updatedSubOrder!.Status.Should().Be(SubOrderStatus.Cancelled);
        updatedSubOrder.SubsidyState.Should().Be(SubsidyState.Held); // Worker remains backup
    }

    [Fact]
    public async Task CancelSubOrderAsync_ShouldNotRefund_WhenCodOrPendingPayment()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (_, codSubOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.PendingPayment, SubOrderStatus.PendingPayment, PaymentMethod.Cod);

        var service = CreateOrderService();

        // Act
        var response = await service.CancelSubOrderAsync(buyerId, codSubOrder.Id, new CancelSubOrderRequest(), CancellationToken.None);

        // Assert
        response.Status.Should().Be(SubOrderStatus.Cancelled.ToString());
        response.RefundAmount.Should().Be(0m);

        _mockWalletClient.Verify(w => w.RefundSubOrderPaymentAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CancelSubOrderAsync_ShouldThrowForbidden_WhenUserIsNotOwner()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var (_, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, Guid.NewGuid(), OrderStatus.Paid, SubOrderStatus.Paid);

        var service = CreateOrderService();
        var request = new CancelSubOrderRequest(CancellationReasonCode.BuyerChangedMind, "Cancel reason");

        // Act
        var act = () => service.CancelSubOrderAsync(otherUserId, subOrder.Id, request, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "FORBIDDEN");
    }

    [Theory]
    [InlineData(SubOrderStatus.Confirmed)]
    [InlineData(SubOrderStatus.Shipping)]
    [InlineData(SubOrderStatus.Delivered)]
    [InlineData(SubOrderStatus.Completed)]
    [InlineData(SubOrderStatus.Cancelled)]
    [InlineData(SubOrderStatus.Refunded)]
    public async Task CancelSubOrderAsync_ShouldThrowException_WhenSubOrderIsConfirmedOrPostConfirmation(SubOrderStatus nonCancellableStatus)
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var (_, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, Guid.NewGuid(), OrderStatus.Paid, nonCancellableStatus);

        var service = CreateOrderService();
        var request = new CancelSubOrderRequest(CancellationReasonCode.BuyerChangedMind);

        // Act
        var act = () => service.CancelSubOrderAsync(buyerId, subOrder.Id, request, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "SUB_ORDER_CANNOT_BE_CANCELLED"
                && e.Message == "Sub-order cannot be cancelled after the seller has confirmed the order."
                && e.StatusCode == 400);

        _mockFulfillmentClient.Verify(f => f.ReleaseSubOrderStockAsync(It.IsAny<Guid>(), It.IsAny<List<StockReservationItem>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockWalletClient.Verify(w => w.RefundSubOrderPaymentAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "GHN-TRACK-999")]
    public async Task CancelSubOrderAsync_ShouldThrowException_WhenSellerAcceptedAtOrTrackingCodeIsSet(bool setSellerAcceptedAt, string? trackingCode)
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var (_, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, Guid.NewGuid(), OrderStatus.Paid, SubOrderStatus.Paid);
        if (setSellerAcceptedAt)
        {
            subOrder.SellerAcceptedAt = DateTimeOffset.UtcNow;
        }
        if (!string.IsNullOrWhiteSpace(trackingCode))
        {
            subOrder.TrackingCode = trackingCode;
        }
        await _dbContext.SaveChangesAsync();

        var service = CreateOrderService();
        var request = new CancelSubOrderRequest(CancellationReasonCode.BuyerChangedMind);

        // Act
        var act = () => service.CancelSubOrderAsync(buyerId, subOrder.Id, request, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "SUB_ORDER_CANNOT_BE_CANCELLED"
                && e.Message == "Sub-order cannot be cancelled after the seller has confirmed the order."
                && e.StatusCode == 400);

        _mockFulfillmentClient.Verify(f => f.CancelShipmentAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockFulfillmentClient.Verify(f => f.ReleaseSubOrderStockAsync(It.IsAny<Guid>(), It.IsAny<List<StockReservationItem>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockWalletClient.Verify(w => w.RefundSubOrderPaymentAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CancelSubOrderAsync_MultiShopPendingPayment_ShouldUpdateParentTotalAmount_AndRepayOrderAsyncShouldSkipCancelledSubOrder()
    {
        // Arrange: Multi-shop PendingPayment order with 2 SubOrders (200,000 + 150,000 = 350,000)
        var buyerId = Guid.NewGuid();
        var seller1 = Guid.NewGuid();
        var seller2 = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var subOrder1Id = Guid.NewGuid();
        var subOrder2Id = Guid.NewGuid();

        var order = new Order
        {
            Id = orderId,
            BuyerId = buyerId,
            Status = OrderStatus.PendingPayment,
            TotalAmount = 350000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            PaymentAttemptCount = 1
        };

        var subOrder1 = new SubOrder
        {
            Id = subOrder1Id,
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = seller1,
            SubOrderNo = "SO-MP-001",
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            ContactPhone = "0901234567",
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            ItemsAmount = 170000m,
            ShippingFeeAmount = 30000m,
            TotalAmount = 200000m,
            SellerReceiveAmount = 170000m
        };

        var subOrder2 = new SubOrder
        {
            Id = subOrder2Id,
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = seller2,
            SubOrderNo = "SO-MP-002",
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            ContactPhone = "0901234567",
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            ItemsAmount = 120000m,
            ShippingFeeAmount = 30000m,
            TotalAmount = 150000m,
            SellerReceiveAmount = 120000m
        };

        order.SubOrders.Add(subOrder1);
        order.SubOrders.Add(subOrder2);
        _dbContext.Orders.Add(order);
        await _dbContext.SaveChangesAsync();

        var txId = Guid.NewGuid();
        _mockWalletClient
            .Setup(w => w.PayOrderAsync(orderId, buyerId, 200000m, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WalletPaymentResult(true, txId.ToString(), null, null));
        _mockFulfillmentClient
            .Setup(f => f.CommitStockAsync(orderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var service = CreateOrderService();

        // Act 1: Buyer cancels subOrder2
        var cancelResponse = await service.CancelSubOrderAsync(buyerId, subOrder2Id, new CancelSubOrderRequest(CancellationReasonCode.BuyerChangedMind, "Remove shop 2"), CancellationToken.None);

        // Assert 1: Parent Order stays PendingPayment with updated TotalAmount = 200,000
        cancelResponse.Status.Should().Be(SubOrderStatus.Cancelled.ToString());
        cancelResponse.RefundAmount.Should().Be(0m);

        var orderAfterCancel = await _dbContext.Orders.Include(o => o.SubOrders).FirstAsync(o => o.Id == orderId);
        orderAfterCancel.Status.Should().Be(OrderStatus.PendingPayment);
        orderAfterCancel.TotalAmount.Should().Be(200000m);

        // Act 2: Buyer repays remaining order
        var repayResponse = await service.RepayOrderAsync(buyerId, orderId, CancellationToken.None);

        // Assert 2: Repay charges 200,000, marks subOrder1 Paid, and leaves subOrder2 Cancelled
        repayResponse.Status.Should().Be(OrderStatus.Paid.ToString());
        repayResponse.TotalAmount.Should().Be(200000m);

        _mockWalletClient.Verify(w => w.PayOrderAsync(orderId, buyerId, 200000m, null, It.IsAny<CancellationToken>()), Times.Once);

        var orderAfterRepay = await _dbContext.Orders.Include(o => o.SubOrders).FirstAsync(o => o.Id == orderId);
        orderAfterRepay.Status.Should().Be(OrderStatus.Paid);

        var dbSub1 = orderAfterRepay.SubOrders.First(s => s.Id == subOrder1Id);
        dbSub1.Status.Should().Be(SubOrderStatus.Paid);
        dbSub1.PaidAt.Should().NotBeNull();

        var dbSub2 = orderAfterRepay.SubOrders.First(s => s.Id == subOrder2Id);
        dbSub2.Status.Should().Be(SubOrderStatus.Cancelled);
        dbSub2.PaidAt.Should().BeNull();
    }

    [Fact]
    public async Task CancelSubOrderAsync_ShouldIsolateSiblingSubOrders()
    {
        // Arrange: Order with 2 sub-orders: SubOrder 1 is Shipped, SubOrder 2 is Paid
        var buyerId = Guid.NewGuid();
        var seller1 = Guid.NewGuid();
        var seller2 = Guid.NewGuid();

        var orderId = Guid.NewGuid();
        var subOrder1Id = Guid.NewGuid();
        var subOrder2Id = Guid.NewGuid();

        var order = new Order
        {
            Id = orderId,
            BuyerId = buyerId,
            Status = OrderStatus.Paid,
            TotalAmount = 500000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            SubOrders = new List<SubOrder>()
        };

        var subOrder1 = new SubOrder
        {
            Id = subOrder1Id,
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = seller1,
            SubOrderNo = "SO-001",
            Status = SubOrderStatus.Shipped,
            PaymentMethod = PaymentMethod.Wallet,
            ContactPhone = "0901234567",
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            PaidAt = DateTimeOffset.UtcNow.AddHours(-2),
            TotalAmount = 250000m,
            SellerReceiveAmount = 230000m,
            Items = new List<SubOrderItem>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SubOrderId = subOrder1Id,
                    SellerId = seller1,
                    ProductId = Guid.NewGuid(),
                    SkuId = Guid.NewGuid(),
                    ProductNameSnapshot = "Product 1",
                    Quantity = 1,
                    UnitPrice = 250000m,
                    UnitPriceAfterDiscount = 250000m,
                    LineTotal = 250000m
                }
            }
        };

        var subOrder2 = new SubOrder
        {
            Id = subOrder2Id,
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = seller2,
            SubOrderNo = "SO-002",
            Status = SubOrderStatus.Paid,
            PaymentMethod = PaymentMethod.Wallet,
            ContactPhone = "0901234567",
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            PaidAt = DateTimeOffset.UtcNow.AddHours(-1),
            TotalAmount = 250000m,
            SellerReceiveAmount = 230000m,
            Items = new List<SubOrderItem>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SubOrderId = subOrder2Id,
                    SellerId = seller2,
                    ProductId = Guid.NewGuid(),
                    SkuId = Guid.NewGuid(),
                    ProductNameSnapshot = "Product 2",
                    Quantity = 1,
                    UnitPrice = 250000m,
                    UnitPriceAfterDiscount = 250000m,
                    LineTotal = 250000m
                }
            }
        };

        order.SubOrders.Add(subOrder1);
        order.SubOrders.Add(subOrder2);

        _dbContext.Orders.Add(order);
        _dbContext.SubOrders.AddRange(subOrder1, subOrder2);
        await _dbContext.SaveChangesAsync();

        var service = CreateOrderService();
        var request = new CancelSubOrderRequest(CancellationReasonCode.BuyerChangedMind, "Cancelling shop 2 only");

        // Act: Buyer cancels SubOrder 2
        var response = await service.CancelSubOrderAsync(buyerId, subOrder2.Id, request, CancellationToken.None);

        // Assert: SubOrder 2 is Cancelled, SubOrder 1 is untouched (Shipped), Master Order is still Paid
        response.Status.Should().Be(SubOrderStatus.Cancelled.ToString());

        var dbSubOrder1 = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder1.Id);
        dbSubOrder1!.Status.Should().Be(SubOrderStatus.Shipped);

        var dbSubOrder2 = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder2.Id);
        dbSubOrder2!.Status.Should().Be(SubOrderStatus.Cancelled);

        var dbMasterOrder = await _dbContext.Orders.FirstOrDefaultAsync(o => o.Id == orderId);
        dbMasterOrder!.Status.Should().Be(OrderStatus.Paid);
    }

    // =========================================================================
    // ORD-LIFE-04 & 05: SELLER ACCEPT SUB-ORDER
    // =========================================================================

    [Fact]
    public async Task SellerAcceptSubOrderAsync_ShouldConfirmSubOrderAndCreateShipment_WhenPaid()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Paid);

        var service = CreateOrderService();
        var request = new SellerAcceptOrderRequest(subOrder.Id, "Shop da chuan bi xong hang");

        // Act
        await service.SellerAcceptSubOrderAsync(sellerId, order.Id, request, CancellationToken.None);

        // Assert
        var updatedSubOrder = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder.Id);
        updatedSubOrder!.Status.Should().Be(SubOrderStatus.Confirmed);
        updatedSubOrder.SellerAcceptedAt.Should().NotBeNull();

        // Verify GHN shipment created
        _mockFulfillmentClient.Verify(f => f.CreateShipmentAsync(It.Is<ShipmentCreationRequest>(r => r.SubOrderId == subOrder.Id), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SellerAcceptSubOrderAsync_ShouldThrowException_WhenOnlineOrderNotPaidYet()
    {
        // Arrange: Don Online nhung con PendingPayment
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.PendingPayment, SubOrderStatus.PendingPayment, PaymentMethod.Wallet);

        var service = CreateOrderService();
        var request = new SellerAcceptOrderRequest(subOrder.Id);

        // Act
        var act = () => service.SellerAcceptSubOrderAsync(sellerId, order.Id, request, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "INVALID_STATUS");

        _mockFulfillmentClient.Verify(f => f.CreateShipmentAsync(It.IsAny<ShipmentCreationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // =========================================================================
    // ORD-LIFE-06 & 07: SELLER REJECT SUB-ORDER
    // =========================================================================

    [Fact]
    public async Task SellerRejectSubOrderAsync_ShouldCancelSubOrder_WhenValid()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Paid);

        var service = CreateOrderService();
        var request = new SellerRejectOrderRequest(subOrder.Id, CancellationReasonCode.OutOfStock, "Tam thoi het mau nay");

        // Act
        await service.SellerRejectSubOrderAsync(sellerId, order.Id, request, CancellationToken.None);

        // Assert
        var updatedSubOrder = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder.Id);
        updatedSubOrder!.Status.Should().Be(SubOrderStatus.Cancelled);
        updatedSubOrder.CancelledAt.Should().NotBeNull();

        var cancellation = await _dbContext.OrderCancellations.FirstOrDefaultAsync(c => c.SubOrderId == subOrder.Id);
        cancellation.Should().NotBeNull();
        cancellation!.ReasonCode.Should().Be(CancellationReasonCode.OutOfStock);
        cancellation.ActorRole.Should().Be(OrderActorRole.Seller);

        var refund = await _dbContext.OrderRefunds.FirstOrDefaultAsync(r => r.SubOrderId == subOrder.Id);
        refund.Should().NotBeNull();
        refund!.Status.Should().Be(RefundStatus.Completed);
        refund.CompletedAt.Should().NotBeNull();

        _mockWalletClient.Verify(w => w.RefundSubOrderPaymentAsync(subOrder.Id, subOrder.OrderId, buyerId.ToString(), subOrder.TotalAmount, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SellerRejectSubOrderAsync_ShouldThrowException_WhenOrderAlreadyShipped()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Shipping);

        var service = CreateOrderService();
        var request = new SellerRejectOrderRequest(subOrder.Id);

        // Act
        var act = () => service.SellerRejectSubOrderAsync(sellerId, order.Id, request, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "INVALID_STATUS");
    }

    [Fact]
    public async Task SellerAcceptSubOrderDirectAsync_ShouldConfirmSubOrderAndCreateShipment_WhenValid()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Paid);

        var service = CreateOrderService();
        var request = new SellerAcceptOrderRequest(subOrder.Id, "Direct accept note", PickShiftId: 2);

        // Act
        var response = await service.SellerAcceptSubOrderDirectAsync(sellerId, subOrder.Id, request, CancellationToken.None);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Confirmed");
        response.SubOrderId.Should().Be(subOrder.Id);
        response.TrackingCode.Should().NotBeNullOrWhiteSpace();

        var updatedSubOrder = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder.Id);
        updatedSubOrder!.Status.Should().Be(SubOrderStatus.Confirmed);
        updatedSubOrder.SellerAcceptedAt.Should().NotBeNull();

        _mockFulfillmentClient.Verify(f => f.CreateShipmentAsync(It.Is<ShipmentCreationRequest>(r => r.SubOrderId == subOrder.Id && r.PickShiftId == 2), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SellerAcceptSubOrderDirectAsync_ShouldThrowForbidden_WhenUserIsNotSeller()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var strangerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Paid);

        var service = CreateOrderService();

        // Act
        var act = () => service.SellerAcceptSubOrderDirectAsync(strangerId, subOrder.Id, null, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "FORBIDDEN");
    }

    [Fact]
    public async Task SellerRejectSubOrderDirectAsync_ShouldCancelSubOrderAndReleaseStock_WhenValid()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Paid);

        var service = CreateOrderService();
        var request = new SellerRejectOrderRequest(subOrder.Id, CancellationReasonCode.OutOfStock, "Out of stock variant");

        // Act
        var response = await service.SellerRejectSubOrderDirectAsync(sellerId, subOrder.Id, request, CancellationToken.None);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Cancelled");
        response.SubOrderId.Should().Be(subOrder.Id);

        var updatedSubOrder = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder.Id);
        updatedSubOrder!.Status.Should().Be(SubOrderStatus.Cancelled);
        updatedSubOrder.CancelledAt.Should().NotBeNull();

        _mockFulfillmentClient.Verify(f => f.ReleaseSubOrderStockAsync(order.Id, It.IsAny<List<StockReservationItem>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SellerAcceptOrder_LegacyRoute_ShouldSucceed_WhenPassingSubOrderIdAsOrderId()
    {
        // Arrange: Caller passes subOrder.Id as orderId path parameter
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Paid);

        var service = CreateOrderService();
        var request = new SellerAcceptOrderRequest(subOrder.Id);

        // Act: passing subOrder.Id into orderId parameter
        var response = await service.SellerAcceptSubOrderAsync(sellerId, subOrder.Id, request, CancellationToken.None);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Confirmed");
        response.SubOrderId.Should().Be(subOrder.Id);

        var updatedSubOrder = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder.Id);
        updatedSubOrder!.Status.Should().Be(SubOrderStatus.Confirmed);
    }

    [Fact]
    public async Task CompleteOrder_ShouldRewardSellerReputation_WhenOrderDelivered()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Delivered);

        subOrder.SellerReceiveAmount = 200_000m;
        await _dbContext.SaveChangesAsync();
        var service = CreateOrderService();

        // Act
        var response = await service.CompleteOrderAsync(buyerId, order.Id, CancellationToken.None);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be(OrderStatus.Completed.ToString());
        response.CompletedSubOrderCount.Should().Be(1);

        var updatedOrder = await _dbContext.Orders.FirstOrDefaultAsync(o => o.Id == order.Id);
        updatedOrder!.Status.Should().Be(OrderStatus.Completed);

        var updatedSubOrder = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder.Id);
        updatedSubOrder!.Status.Should().Be(SubOrderStatus.Completed);

        _mockUserClient.Verify(u => u.AdjustReputationAsync(
            It.Is<ReputationAdjustRequest>(r => r.UserId == sellerId && r.TargetRole == "Seller" &&
                r.ScoreDelta == 1 && r.Reason == "OrderCompleted" && r.ReferenceId == subOrder.SubOrderNo),
            It.IsAny<CancellationToken>()), Times.Once);
        _mockUserClient.Verify(u => u.AdjustReputationAsync(
            It.Is<ReputationAdjustRequest>(r => r.UserId == buyerId && r.TargetRole == "Buyer" &&
                r.ScoreDelta == 1 && r.Reason == "OrderCompleted" && r.ReferenceId == subOrder.SubOrderNo),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConfirmReceipt_ShouldThrowInvalidStatus_WhenSubOrderIsShipped()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Shipped);

        var service = CreateOrderService();

        // Act
        var act = () => service.BuyerConfirmSubOrderReceiptAsync(buyerId, subOrder.Id, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "INVALID_STATUS" && e.Message == "Sub-order cannot be confirmed until it is delivered.");

        _mockWalletClient.Verify(w => w.SettleSellerSubOrderAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CompleteOrder_ShouldThrowInvalidStatus_WhenAnySubOrderIsNotDelivered()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Shipped);

        var service = CreateOrderService();

        // Act
        var act = () => service.CompleteOrderAsync(buyerId, order.Id, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "INVALID_STATUS" && e.Message.Contains("delivered"));
    }

    [Fact]
    public async Task ConfirmReceipt_ShouldSkipWalletSettlement_WhenPaymentMethodIsCod()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Delivered, PaymentMethod.Cod);

        var service = CreateOrderService();

        // Act
        var response = await service.BuyerConfirmSubOrderReceiptAsync(buyerId, subOrder.Id, CancellationToken.None);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be(SubOrderStatus.Completed.ToString());
        response.EscrowSettled.Should().BeTrue();

        _mockWalletClient.Verify(w => w.SettleSellerSubOrderAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ConfirmReceipt_ShouldRewardSellerReputation()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Delivered);

        subOrder.SellerReceiveAmount = 200_000m;
        await _dbContext.SaveChangesAsync();
        var service = CreateOrderService();

        // Act
        var response = await service.BuyerConfirmSubOrderReceiptAsync(buyerId, subOrder.Id, CancellationToken.None);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be(SubOrderStatus.Completed.ToString());

        var updatedOrder = await _dbContext.Orders.FirstOrDefaultAsync(o => o.Id == order.Id);
        updatedOrder!.Status.Should().Be(OrderStatus.Completed);

        _mockUserClient.Verify(u => u.AdjustReputationAsync(
            It.Is<ReputationAdjustRequest>(r => r.UserId == sellerId && r.TargetRole == "Seller" &&
                r.ScoreDelta == 1 && r.Reason == "OrderCompleted" && r.ReferenceId == subOrder.SubOrderNo),
            It.IsAny<CancellationToken>()), Times.Once);
        _mockUserClient.Verify(u => u.AdjustReputationAsync(
            It.Is<ReputationAdjustRequest>(r => r.UserId == buyerId && r.TargetRole == "Buyer" &&
                r.ScoreDelta == 1 && r.Reason == "OrderCompleted" && r.ReferenceId == subOrder.SubOrderNo),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConfirmReceipt_ShouldRetryRewardsAndOnlyRewardSellerAfterPayout()
    {
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (_, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Delivered);
        subOrder.SellerReceiveAmount = 200_000m;
        await _dbContext.SaveChangesAsync();
        _mockWalletClient.Setup(w => w.SettleSellerSubOrderAsync(
                subOrder.Id, sellerId, subOrder.SellerReceiveAmount, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _mockUserClient.SetupSequence(u => u.AdjustReputationAsync(
                It.Is<ReputationAdjustRequest>(r => r.TargetRole == "Buyer"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ReputationAdjustResponse?)null)
            .ReturnsAsync(new ReputationAdjustResponse(buyerId, "Buyer", false, false, 65, 66, 1, "Standard"));

        var receipt = await CreateOrderService().BuyerConfirmSubOrderReceiptAsync(buyerId, subOrder.Id);
        receipt.EscrowSettled.Should().BeFalse();

        await OrderCompletionReputation.RetryPendingAsync(_dbContext, _mockUserClient.Object, _mockLogger.Object, CancellationToken.None);
        _mockUserClient.Verify(u => u.AdjustReputationAsync(
            It.Is<ReputationAdjustRequest>(r => r.TargetRole == "Seller"), It.IsAny<CancellationToken>()), Times.Never);

        subOrder.IsEscrowSettled = true;
        await _dbContext.SaveChangesAsync();
        await OrderCompletionReputation.RetryPendingAsync(_dbContext, _mockUserClient.Object, _mockLogger.Object, CancellationToken.None);
        await OrderCompletionReputation.RetryPendingAsync(_dbContext, _mockUserClient.Object, _mockLogger.Object, CancellationToken.None);

        _mockUserClient.Verify(u => u.AdjustReputationAsync(
            It.Is<ReputationAdjustRequest>(r => r.TargetRole == "Buyer"), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _mockUserClient.Verify(u => u.AdjustReputationAsync(
            It.Is<ReputationAdjustRequest>(r => r.TargetRole == "Seller" && r.UserId == sellerId && r.ReferenceId == subOrder.SubOrderNo),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SellerRejectSubOrder_ShouldPenalizeSeller_WhenRejectedWithoutReason()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Confirmed);

        var service = CreateOrderService();
        var rejectRequest = new SellerRejectOrderRequest(
            subOrder.Id,
            CancellationReasonCode.CancellationWithoutReason,
            "Seller rejected without reason");

        // Act
        await service.SellerRejectSubOrderAsync(sellerId, order.Id, rejectRequest, CancellationToken.None);

        // Assert
        var updatedSubOrder = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder.Id);
        updatedSubOrder!.Status.Should().Be(SubOrderStatus.Cancelled);

        _mockUserClient.Verify(u => u.CreatePenaltyAsync(
            It.Is<UserPenaltyRequest>(p => p.UserId == sellerId && p.CustomScoreDeduction == 5 && p.ViolationType == "CancellationWithoutReason"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConfirmReceipt_ShouldSyncPurchasesToCatalog_WithDistinctProductIds()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Delivered);

        var product1 = Guid.NewGuid();
        var product2 = Guid.NewGuid();

        var item1 = new SubOrderItem
        {
            Id = Guid.NewGuid(),
            SubOrderId = subOrder.Id,
            ProductId = product1,
            SkuId = Guid.NewGuid(),
            SellerId = sellerId,
            ProductNameSnapshot = "Product 1 Variant A",
            Quantity = 1,
            UnitPrice = 100000m,
            UnitPriceAfterDiscount = 100000m,
            LineTotal = 100000m
        };
        var item2 = new SubOrderItem
        {
            Id = Guid.NewGuid(),
            SubOrderId = subOrder.Id,
            ProductId = product1, // Duplicate parent product
            SkuId = Guid.NewGuid(),
            SellerId = sellerId,
            ProductNameSnapshot = "Product 1 Variant B",
            Quantity = 2,
            UnitPrice = 100000m,
            UnitPriceAfterDiscount = 100000m,
            LineTotal = 200000m
        };
        var item3 = new SubOrderItem
        {
            Id = Guid.NewGuid(),
            SubOrderId = subOrder.Id,
            ProductId = product2,
            SkuId = Guid.NewGuid(),
            SellerId = sellerId,
            ProductNameSnapshot = "Product 2",
            Quantity = 1,
            UnitPrice = 50000m,
            UnitPriceAfterDiscount = 50000m,
            LineTotal = 50000m
        };
        _dbContext.SubOrderItems.AddRange(item1, item2, item3);
        await _dbContext.SaveChangesAsync();

        _mockCatalogClient
            .Setup(c => c.SyncPurchasesBatchAsync(buyerId, subOrder.Id, It.IsAny<IEnumerable<Guid>>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(2);

        var service = CreateOrderService();

        // Act
        var response = await service.BuyerConfirmSubOrderReceiptAsync(buyerId, subOrder.Id, CancellationToken.None);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be(SubOrderStatus.Completed.ToString());

        _mockCatalogClient.Verify(c => c.SyncPurchasesBatchAsync(
            buyerId,
            subOrder.Id,
            It.Is<IEnumerable<Guid>>(ids => ids.Count() == 3),
            It.IsAny<DateTimeOffset?>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConfirmReceipt_ShouldNotFail_WhenCatalogSyncThrowsException()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Delivered);

        var item = new SubOrderItem
        {
            Id = Guid.NewGuid(),
            SubOrderId = subOrder.Id,
            ProductId = Guid.NewGuid(),
            SkuId = Guid.NewGuid(),
            SellerId = sellerId,
            ProductNameSnapshot = "Product 1",
            Quantity = 1,
            UnitPrice = 100000m,
            UnitPriceAfterDiscount = 100000m,
            LineTotal = 100000m
        };
        _dbContext.SubOrderItems.Add(item);
        await _dbContext.SaveChangesAsync();

        _mockCatalogClient
            .Setup(c => c.SyncPurchasesBatchAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<IEnumerable<Guid>>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new System.Net.Http.HttpRequestException("Catalog connection failed"));

        var service = CreateOrderService();

        // Act
        var response = await service.BuyerConfirmSubOrderReceiptAsync(buyerId, subOrder.Id, CancellationToken.None);

        // Assert: Non-blocking fail-safe: order still completes
        response.Should().NotBeNull();
        response.Status.Should().Be(SubOrderStatus.Completed.ToString());

        var updatedSubOrder = await _dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == subOrder.Id);
        updatedSubOrder!.Status.Should().Be(SubOrderStatus.Completed);
    }

    [Fact]
    public async Task CompleteOrder_ShouldSyncPurchasesToCatalog_ForAllSubOrders()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var seller1 = Guid.NewGuid();
        var (order, subOrder1) = await SeedOrderWithSubOrderAsync(buyerId, seller1, OrderStatus.Paid, SubOrderStatus.Delivered);

        var product1 = Guid.NewGuid();
        var item1 = new SubOrderItem
        {
            Id = Guid.NewGuid(),
            SubOrderId = subOrder1.Id,
            ProductId = product1,
            SkuId = Guid.NewGuid(),
            SellerId = seller1,
            ProductNameSnapshot = "Product 1",
            Quantity = 1,
            UnitPrice = 100000m,
            UnitPriceAfterDiscount = 100000m,
            LineTotal = 100000m
        };
        _dbContext.SubOrderItems.Add(item1);

        var seller2 = Guid.NewGuid();
        var subOrder2 = new SubOrder
        {
            Id = Guid.NewGuid(),
            SubOrderNo = $"SUB-{DateTime.UtcNow:yyyyMMdd}-002",
            OrderId = order.Id,
            BuyerId = buyerId,
            SellerId = seller2,
            Status = SubOrderStatus.Delivered,
            PaymentMethod = PaymentMethod.Wallet,
            ShippingAddress = new ShippingAddressSnapshot("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM"),
            ContactPhone = "0901234567",
            ItemsAmount = 150000m,
            ShippingFeeAmount = 30000m,
            TotalAmount = 180000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            PaidAt = DateTimeOffset.UtcNow
        };

        var product2 = Guid.NewGuid();
        var item2 = new SubOrderItem
        {
            Id = Guid.NewGuid(),
            SubOrderId = subOrder2.Id,
            ProductId = product2,
            SkuId = Guid.NewGuid(),
            SellerId = seller2,
            ProductNameSnapshot = "Product 2",
            Quantity = 1,
            UnitPrice = 150000m,
            UnitPriceAfterDiscount = 150000m,
            LineTotal = 150000m
        };
        subOrder2.Items.Add(item2);

        _dbContext.SubOrders.Add(subOrder2);
        await _dbContext.SaveChangesAsync();

        _mockCatalogClient
            .Setup(c => c.SyncPurchasesBatchAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<IEnumerable<Guid>>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var service = CreateOrderService();

        // Act
        var response = await service.CompleteOrderAsync(buyerId, order.Id, CancellationToken.None);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be(OrderStatus.Completed.ToString());
        response.CompletedSubOrderCount.Should().Be(2);

        _mockCatalogClient.Verify(c => c.SyncPurchasesBatchAsync(
            buyerId,
            subOrder1.Id,
            It.Is<IEnumerable<Guid>>(ids => ids.Contains(product1)),
            It.IsAny<DateTimeOffset?>(),
            It.IsAny<CancellationToken>()), Times.Once);

        _mockCatalogClient.Verify(c => c.SyncPurchasesBatchAsync(
            buyerId,
            subOrder2.Id,
            It.Is<IEnumerable<Guid>>(ids => ids.Contains(product2)),
            It.IsAny<DateTimeOffset?>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // =========================================================================
    // US2: MILESTONE DELIVERY WEBHOOK & TIMELINE TESTS (T013, T014)
    // =========================================================================

    [Fact]
    public async Task UpdateDeliveryStatus_Returning_RecordsAMilestoneWithoutCancellingRefundingOrRestocking()
    {
        // Arrange: a paid wallet order whose parcel is with the carrier
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (_, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Shipped);
        var service = CreateOrderService();

        // Act
        await service.UpdateSubOrderDeliveryStatusAsync(
            subOrder.Id,
            new UpdateDeliveryStatusRequest("Returning", DateTimeOffset.UtcNow, "GHN", "GHN-123", "Parcel is on its way back"),
            CancellationToken.None);

        // Assert: accepted (no 400), moves to Returning, recorded in the history, and nothing financial happened
        var updated = await _dbContext.SubOrders.Include(s => s.StatusHistories).FirstAsync(s => s.Id == subOrder.Id);
        updated.Status.Should().Be(SubOrderStatus.Returning);
        updated.CancelledAt.Should().BeNull();
        updated.StatusHistories.Should().ContainSingle(h => h.Reason != null && h.Reason.StartsWith("[Returning]"));
        (await _dbContext.OrderRefunds.CountAsync()).Should().Be(0);
        (await _dbContext.OrderCancellations.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task UpdateDeliveryStatus_ShouldAppendOrderStatusHistoryForMilestones()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Confirmed);

        var service = CreateOrderService();

        // Act: Sequential milestone callbacks
        var time1 = DateTimeOffset.UtcNow.AddMinutes(-30);
        await service.UpdateSubOrderDeliveryStatusAsync(subOrder.Id, new UpdateDeliveryStatusRequest("Packed", time1, "GHN", "GHN-123", "Order packed"), CancellationToken.None);

        var time2 = DateTimeOffset.UtcNow.AddMinutes(-20);
        await service.UpdateSubOrderDeliveryStatusAsync(subOrder.Id, new UpdateDeliveryStatusRequest("InTransit", time2, "GHN", "GHN-123", "Departed from hub", "Tan Binh Hub"), CancellationToken.None);

        var time3 = DateTimeOffset.UtcNow.AddMinutes(-10);
        await service.UpdateSubOrderDeliveryStatusAsync(subOrder.Id, new UpdateDeliveryStatusRequest("Delivered", time3, "GHN", "GHN-123", "Delivered to customer"), CancellationToken.None);

        // Assert
        var updated = await _dbContext.SubOrders.Include(s => s.StatusHistories).FirstAsync(s => s.Id == subOrder.Id);
        updated.Status.Should().Be(SubOrderStatus.Delivered);
        updated.StatusHistories.Should().HaveCount(3);

        var inTransitHistory = updated.StatusHistories.First(h => h.Reason != null && h.Reason.StartsWith("[InTransit]"));
        inTransitHistory.Reason.Should().Contain("Tan Binh Hub");
        inTransitHistory.ActorRole.Should().Be(OrderActorRole.System);
    }

    [Fact]
    public async Task GetShipmentTimeline_ShouldReturnChronologicalEvents_WithOwnershipValidation()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var strangerId = Guid.NewGuid();
        var (order, subOrder) = await SeedOrderWithSubOrderAsync(buyerId, sellerId, OrderStatus.Paid, SubOrderStatus.Confirmed);

        subOrder.CarrierCode = "GHN";
        subOrder.TrackingCode = "GHN-TL-001";
        subOrder.LabelPrintUrl = "https://print.pdf";

        var time1 = DateTimeOffset.UtcNow.AddMinutes(-30);
        var time2 = DateTimeOffset.UtcNow.AddMinutes(-15);

        _dbContext.OrderStatusHistories.Add(new OrderStatusHistory
        {
            Id = Guid.NewGuid(),
            SubOrderId = subOrder.Id,
            FromStatus = SubOrderStatus.Paid,
            ToStatus = SubOrderStatus.Confirmed,
            ActorRole = OrderActorRole.Seller,
            Reason = "Seller confirmed order",
            CreatedAt = time1
        });

        _dbContext.OrderStatusHistories.Add(new OrderStatusHistory
        {
            Id = Guid.NewGuid(),
            SubOrderId = subOrder.Id,
            FromStatus = SubOrderStatus.Confirmed,
            ToStatus = SubOrderStatus.Shipped,
            ActorRole = OrderActorRole.System,
            Reason = "[InTransit] In transit to local hub | Location: Binh Thanh Hub",
            CreatedAt = time2
        });

        await _dbContext.SaveChangesAsync();

        var service = CreateOrderService();

        // Act & Assert 1: Stranger access should throw 403 Forbidden
        var unauthorizedAct = () => service.GetShipmentTimelineAsync(strangerId, subOrder.Id, CancellationToken.None);
        await unauthorizedAct.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "FORBIDDEN");

        // Act 2: Buyer access should succeed
        var timelineResponse = await service.GetShipmentTimelineAsync(buyerId, subOrder.Id, CancellationToken.None);

        // Assert 2:
        timelineResponse.Should().NotBeNull();
        timelineResponse.TrackingCode.Should().Be("GHN-TL-001");
        timelineResponse.CarrierName.Should().Be("Giao Hang Nhanh");
        timelineResponse.Timeline.Should().HaveCount(2);

        var firstEvent = timelineResponse.Timeline[0];
        firstEvent.Status.Should().Be("Confirmed");
        firstEvent.Title.Should().Be("Order Confirmed");

        var secondEvent = timelineResponse.Timeline[1];
        secondEvent.Status.Should().Be("InTransit");
        secondEvent.Title.Should().Be("In Transit");
        secondEvent.Location.Should().Be("Binh Thanh Hub");
    }

    // =========================================================================
    // US3: MASTER ORDER MULTI-SHOP AGGREGATION TEST (T021)
    // =========================================================================

    [Fact]
    public async Task MasterOrder_ShouldTransitionToDelivered_OnlyWhenAllSubOrdersDelivered()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var seller1 = Guid.NewGuid();
        var seller2 = Guid.NewGuid();

        var (order, subOrder1) = await SeedOrderWithSubOrderAsync(buyerId, seller1, OrderStatus.Paid, SubOrderStatus.Shipped);

        var subOrder2 = new SubOrder
        {
            Id = Guid.NewGuid(),
            SubOrderNo = $"SUB-{DateTime.UtcNow:yyyyMMdd}-002",
            OrderId = order.Id,
            BuyerId = buyerId,
            SellerId = seller2,
            Status = SubOrderStatus.Shipped,
            PaymentMethod = PaymentMethod.Wallet,
            ShippingAddress = new ShippingAddressSnapshot("Nguyen Van A", "0901234567", "123 Le Loi", "Ben Nghe", "Quan 1", "TP.HCM", 1442, "20101"),
            ContactPhone = "0901234567",
            ItemsAmount = 150000m,
            ShippingFeeAmount = 30000m,
            TotalAmount = 180000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            PaidAt = DateTimeOffset.UtcNow
        };

        _dbContext.SubOrders.Add(subOrder2);
        await _dbContext.SaveChangesAsync();

        var service = CreateOrderService();

        // Act 1: Deliver SubOrder 1 only
        await service.UpdateSubOrderDeliveryStatusAsync(subOrder1.Id, new UpdateDeliveryStatusRequest("Delivered", DateTimeOffset.UtcNow), CancellationToken.None);

        // Assert 1: Parent Order status should still be Paid
        var orderAfterFirst = await _dbContext.Orders.FindAsync(order.Id);
        orderAfterFirst!.Status.Should().Be(OrderStatus.Paid);

        // Act 2: Deliver SubOrder 2
        await service.UpdateSubOrderDeliveryStatusAsync(subOrder2.Id, new UpdateDeliveryStatusRequest("Delivered", DateTimeOffset.UtcNow), CancellationToken.None);

        // Assert 2: Parent Order status should now transition to Delivered
        var orderAfterSecond = await _dbContext.Orders.FindAsync(order.Id);
        orderAfterSecond!.Status.Should().Be(OrderStatus.Delivered);
    }
}
