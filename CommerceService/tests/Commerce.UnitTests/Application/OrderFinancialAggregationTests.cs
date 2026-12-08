namespace Commerce.UnitTests.Application;

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Commerce.Application.Interfaces;
using Commerce.Application.Services.Order;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;
using Commerce.Domain.ValueObjects;
using Commerce.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

public class OrderFinancialAggregationTests : IDisposable
{
    private readonly TestCommerceDbContext _dbContext;
    private readonly Mock<IWalletClient> _mockWalletClient = new();
    private readonly Mock<IFulfillmentClient> _mockFulfillmentClient = FulfillmentMocks.WithConfirmedLocations();
    private readonly Mock<ICatalogClient> _mockCatalogClient = new();
    private readonly Mock<IUserClient> _mockUserClient = new();
    private readonly Mock<ILogger<OrderService>> _mockLogger = new();
    private readonly IDistributedCache _cache;

    public OrderFinancialAggregationTests()
    {
        _dbContext = TestDbContextFactory.CreateInMemoryDbContext();
        _cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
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

    [Fact]
    public async Task GetOrderDetailAsync_ShouldAggregateMasterOrderTotals_Accurately()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var seller1Id = Guid.NewGuid();
        var seller2Id = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var order = new Order
        {
            Id = orderId,
            BuyerId = buyerId,
            Status = OrderStatus.Paid,
            TotalAmount = 700000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            CreatedAt = DateTimeOffset.UtcNow
        };

        var subOrder1 = new SubOrder
        {
            Id = Guid.NewGuid(),
            SubOrderNo = "SUB-01",
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = seller1Id,
            Status = SubOrderStatus.Confirmed,
            PaymentMethod = PaymentMethod.Wallet,
            ContactPhone = "0901234567",
            ItemsAmount = 300000m,
            ProductDiscountAmount = 0m,
            ShopDiscountAmount = 10000m,
            SystemDiscountAmount = 10000m,
            ShippingFeeAmount = 20000m,
            TotalAmount = 300000m, // (300k - 10k - 10k) + 20k = 300k
            SellerReceiveAmount = 275500m, // Net 290k - 5% (14.5k) = 275.5k
            PlatformFeeAmount = 14500m,
            PlatformFeePercent = 5.0m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            CreatedAt = DateTimeOffset.UtcNow,
            Items = new List<SubOrderItem>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SubOrderId = Guid.NewGuid(),
                    ProductId = Guid.NewGuid(),
                    SkuId = Guid.NewGuid(),
                    SellerId = seller1Id,
                    ProductNameSnapshot = "Product A",
                    Quantity = 1,
                    UnitPrice = 300000m,
                    UnitPriceAfterDiscount = 300000m,
                    LineTotal = 300000m
                }
            }
        };

        var subOrder2 = new SubOrder
        {
            Id = Guid.NewGuid(),
            SubOrderNo = "SUB-02",
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = seller2Id,
            Status = SubOrderStatus.Confirmed,
            PaymentMethod = PaymentMethod.Wallet,
            ContactPhone = "0901234567",
            ItemsAmount = 400000m,
            ProductDiscountAmount = 0m,
            ShopDiscountAmount = 20000m,
            SystemDiscountAmount = 10000m,
            ShippingFeeAmount = 30000m,
            TotalAmount = 400000m, // (400k - 20k - 10k) + 30k = 400k
            SellerReceiveAmount = 361000m, // Net 380k - 5% (19k) = 361k
            PlatformFeeAmount = 19000m,
            PlatformFeePercent = 5.0m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            CreatedAt = DateTimeOffset.UtcNow,
            Items = new List<SubOrderItem>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SubOrderId = Guid.NewGuid(),
                    ProductId = Guid.NewGuid(),
                    SkuId = Guid.NewGuid(),
                    SellerId = seller2Id,
                    ProductNameSnapshot = "Product B",
                    Quantity = 2,
                    UnitPrice = 200000m,
                    UnitPriceAfterDiscount = 200000m,
                    LineTotal = 400000m
                }
            }
        };

        order.SubOrders.Add(subOrder1);
        order.SubOrders.Add(subOrder2);

        _dbContext.Orders.Add(order);
        await _dbContext.SaveChangesAsync();

        var sut = CreateOrderService();

        // Act
        var result = await sut.GetOrderDetailAsync(buyerId, orderId);

        // Assert
        result.Should().NotBeNull();
        result.TotalItemsAmount.Should().Be(700000m); // 300k + 400k
        result.TotalShippingFeeAmount.Should().Be(50000m); // 20k + 30k
        result.TotalDiscountAmount.Should().Be(50000m); // (10k+10k) + (20k+10k)
        result.TotalAmount.Should().Be(700000m);

        // Accounting invariant: TotalAmount == TotalItemsAmount + TotalShippingFeeAmount - TotalDiscountAmount
        result.TotalAmount.Should().Be(result.TotalItemsAmount + result.TotalShippingFeeAmount - result.TotalDiscountAmount);

        // Check nested SubOrderDetailResponse fields
        result.SubOrders.Should().HaveCount(2);

        var sub1Response = result.SubOrders.Find(s => s.SubOrderId == subOrder1.Id);
        sub1Response.Should().NotBeNull();
        sub1Response!.SellerReceiveAmount.Should().Be(275500m);
        sub1Response.PlatformFeeAmount.Should().Be(14500m);
        sub1Response.PlatformFeePercent.Should().Be(5.0m);

        var sub2Response = result.SubOrders.Find(s => s.SubOrderId == subOrder2.Id);
        sub2Response.Should().NotBeNull();
        sub2Response!.SellerReceiveAmount.Should().Be(361000m);
        sub2Response.PlatformFeeAmount.Should().Be(19000m);
        sub2Response.PlatformFeePercent.Should().Be(5.0m);
    }

    [Fact]
    public async Task GetOrderDetailAsync_WhenSubOrdersHaveNoDiscounts_ShouldReturnZeroTotalDiscount()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var order = new Order
        {
            Id = orderId,
            BuyerId = buyerId,
            Status = OrderStatus.Paid,
            TotalAmount = 230000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            CreatedAt = DateTimeOffset.UtcNow
        };

        var subOrder = new SubOrder
        {
            Id = Guid.NewGuid(),
            SubOrderNo = "SUB-03",
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = sellerId,
            Status = SubOrderStatus.Confirmed,
            PaymentMethod = PaymentMethod.Wallet,
            ContactPhone = "0901234567",
            ItemsAmount = 200000m,
            ProductDiscountAmount = 0m,
            ShopDiscountAmount = 0m,
            SystemDiscountAmount = 0m,
            ShippingFeeAmount = 30000m,
            TotalAmount = 230000m,
            SellerReceiveAmount = 190000m,
            PlatformFeeAmount = 10000m,
            PlatformFeePercent = 5.0m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            CreatedAt = DateTimeOffset.UtcNow,
            Items = new List<SubOrderItem>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SubOrderId = Guid.NewGuid(),
                    ProductId = Guid.NewGuid(),
                    SkuId = Guid.NewGuid(),
                    SellerId = sellerId,
                    ProductNameSnapshot = "Product C",
                    Quantity = 1,
                    UnitPrice = 200000m,
                    UnitPriceAfterDiscount = 200000m,
                    LineTotal = 200000m
                }
            }
        };

        order.SubOrders.Add(subOrder);
        _dbContext.Orders.Add(order);
        await _dbContext.SaveChangesAsync();

        var sut = CreateOrderService();

        // Act
        var result = await sut.GetOrderDetailAsync(buyerId, orderId);

        // Assert
        result.Should().NotBeNull();
        result.TotalItemsAmount.Should().Be(200000m);
        result.TotalShippingFeeAmount.Should().Be(30000m);
        result.TotalDiscountAmount.Should().Be(0m);
        result.TotalAmount.Should().Be(230000m);
        result.TotalAmount.Should().Be(result.TotalItemsAmount + result.TotalShippingFeeAmount);
    }

    [Fact]
    public async Task GetSubOrderDetailAsync_ShouldReturnSellerSettlementFields_Accurately()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var subOrderId = Guid.NewGuid();

        var subOrder = new SubOrder
        {
            Id = subOrderId,
            SubOrderNo = "SUB-DEMO-01",
            OrderId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = sellerId,
            Status = SubOrderStatus.Confirmed,
            PaymentMethod = PaymentMethod.Wallet,
            ContactPhone = "0963852741",
            ItemsAmount = 600000m,
            ProductDiscountAmount = 0m,
            ShopDiscountAmount = 0m,
            SystemDiscountAmount = 50000m, // Nexus platform voucher subsidy
            ShippingFeeAmount = 32000m,
            TotalAmount = 582000m, // (600k - 50k) + 32k = 582k
            PlatformFeePercent = 5.0m,
            PlatformFeeAmount = 30000m, // 5% of 600k = 30k
            SellerReceiveAmount = 570000m, // 600k - 30k = 570k
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15),
            CreatedAt = DateTimeOffset.UtcNow,
            Items = new List<SubOrderItem>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SubOrderId = subOrderId,
                    ProductId = Guid.NewGuid(),
                    SkuId = Guid.NewGuid(),
                    SellerId = sellerId,
                    ProductNameSnapshot = "Goi om cong thai hoc Nexus",
                    Quantity = 3,
                    UnitPrice = 200000m,
                    UnitPriceAfterDiscount = 200000m,
                    LineTotal = 600000m
                }
            }
        };

        _dbContext.SubOrders.Add(subOrder);
        await _dbContext.SaveChangesAsync();

        var sut = CreateOrderService();

        // Act
        var result = await sut.GetSubOrderDetailAsync(sellerId, subOrderId);

        // Assert
        result.Should().NotBeNull();
        result.ItemsAmount.Should().Be(600000m);
        result.ShippingFeeAmount.Should().Be(32000m);
        result.DiscountAmount.Should().Be(50000m);
        result.TotalAmount.Should().Be(582000m);

        // Seller settlement transparency:
        result.SellerReceiveAmount.Should().Be(570000m);
        result.PlatformFeeAmount.Should().Be(30000m);
        result.PlatformFeePercent.Should().Be(5.0m);

        // Verify that platform voucher does NOT reduce seller receive amount:
        // Shop revenue (600k) - platform fee (30k) = 570k
        (result.ItemsAmount - result.ShopDiscountAmount - result.PlatformFeeAmount)
            .Should().Be(result.SellerReceiveAmount);
    }

    [Fact]
    public async Task GetActivePlatformMarkupPercentAsync_WhenCacheAndDbEmpty_ShouldReturnZeroPercent()
    {
        // Arrange
        var sut = CreateOrderService();

        // Invoke private method via reflection
        var method = typeof(OrderService).GetMethod(
            "GetActivePlatformMarkupPercentAsync",
            BindingFlags.NonPublic | BindingFlags.Instance);

        method.Should().NotBeNull();

        // Act
        var task = (Task<decimal>)method!.Invoke(sut, new object[] { CancellationToken.None })!;
        var percent = await task;

        // Assert
        percent.Should().Be(0.0m);
    }
}
