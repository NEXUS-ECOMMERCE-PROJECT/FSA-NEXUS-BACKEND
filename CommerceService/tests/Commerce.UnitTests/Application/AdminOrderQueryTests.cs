namespace Commerce.UnitTests.Application;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Commerce.Application.Interfaces;
using Commerce.Application.Services.Order;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;
using Commerce.UnitTests.Common;
using FluentAssertions;
using Moq;
using Xunit;

public class AdminOrderQueryTests : IDisposable
{
    private readonly TestCommerceDbContext _dbContext;
    private readonly Mock<IWalletClient> _mockWalletClient = new();
    private readonly Mock<IFulfillmentClient> _mockFulfillmentClient = FulfillmentMocks.WithConfirmedLocations();
    private readonly Mock<ICatalogClient> _mockCatalogClient = new();
    private readonly Mock<IUserClient> _mockUserClient = new();
    private readonly Mock<ILogger<OrderService>> _mockOrderLogger = new();
    private readonly IDistributedCache _cache;
    private readonly OrderService _orderService;

    public AdminOrderQueryTests()
    {
        _dbContext = TestDbContextFactory.CreateInMemoryDbContext();
        _cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

        _orderService = new OrderService(
            _dbContext,
            _mockWalletClient.Object,
            _mockFulfillmentClient.Object,
            _mockCatalogClient.Object,
            _mockUserClient.Object,
            _cache,
            _mockOrderLogger.Object
        );
    }

    public void Dispose()
    {
        _dbContext.Dispose();
    }

    [Fact]
    public async Task ListAdminOrders_FiltersByBuyerId_ReturnsMatchingOrders()
    {
        // Arrange
        var targetBuyerId = Guid.NewGuid();
        var otherBuyerId = Guid.NewGuid();

        _dbContext.Orders.AddRange(
            new Order
            {
                Id = Guid.NewGuid(),
                BuyerId = targetBuyerId,
                Status = OrderStatus.Paid,
                TotalAmount = 200000m,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            },
            new Order
            {
                Id = Guid.NewGuid(),
                BuyerId = targetBuyerId,
                Status = OrderStatus.PendingPayment,
                TotalAmount = 300000m,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            },
            new Order
            {
                Id = Guid.NewGuid(),
                BuyerId = otherBuyerId,
                Status = OrderStatus.Paid,
                TotalAmount = 400000m,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            }
        );
        await _dbContext.SaveChangesAsync();

        var filter = new AdminOrderFilterRequest(BuyerId: targetBuyerId, Page: 1, PageSize: 10);

        // Act
        var result = await _orderService.ListAdminOrdersAsync(filter);

        // Assert
        result.Should().NotBeNull();
        result.Pagination.TotalCount.Should().Be(2);
        result.Items.Should().HaveCount(2);
    }

    [Fact]
    public async Task ListAdminOrders_FiltersByStatus_ReturnsMatchingOrders()
    {
        // Arrange
        _dbContext.Orders.AddRange(
            new Order
            {
                Id = Guid.NewGuid(),
                BuyerId = Guid.NewGuid(),
                Status = OrderStatus.Completed,
                TotalAmount = 500000m,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            },
            new Order
            {
                Id = Guid.NewGuid(),
                BuyerId = Guid.NewGuid(),
                Status = OrderStatus.PendingPayment,
                TotalAmount = 100000m,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            }
        );
        await _dbContext.SaveChangesAsync();

        var filter = new AdminOrderFilterRequest(Status: OrderStatus.Completed, Page: 1, PageSize: 10);

        // Act
        var result = await _orderService.ListAdminOrdersAsync(filter);

        // Assert
        result.Should().NotBeNull();
        result.Pagination.TotalCount.Should().Be(1);
        result.Items[0].TotalAmount.Should().Be(500000m);
    }

    [Fact]
    public async Task ListAdminSubOrders_FiltersBySellerId_ReturnsMatchingSubOrders()
    {
        // Arrange
        var targetSellerId = Guid.NewGuid();
        var otherSellerId = Guid.NewGuid();
        var order = new Order
        {
            Id = Guid.NewGuid(),
            BuyerId = Guid.NewGuid(),
            Status = OrderStatus.Paid,
            TotalAmount = 600000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
        };
        _dbContext.Orders.Add(order);

        _dbContext.SubOrders.AddRange(
            new SubOrder
            {
                Id = Guid.NewGuid(),
                SubOrderNo = "SO-ADM-01",
                OrderId = order.Id,
                BuyerId = order.BuyerId,
                SellerId = targetSellerId,
                Status = SubOrderStatus.Paid,
                PaymentMethod = PaymentMethod.Wallet,
                ContactPhone = "0901234567",
                TotalAmount = 200000m,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            },
            new SubOrder
            {
                Id = Guid.NewGuid(),
                SubOrderNo = "SO-ADM-02",
                OrderId = order.Id,
                BuyerId = order.BuyerId,
                SellerId = otherSellerId,
                Status = SubOrderStatus.Paid,
                PaymentMethod = PaymentMethod.Wallet,
                ContactPhone = "0901234567",
                TotalAmount = 400000m,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            }
        );
        await _dbContext.SaveChangesAsync();

        var filter = new AdminSubOrderFilterRequest(SellerId: targetSellerId, Page: 1, PageSize: 10);

        // Act
        var result = await _orderService.ListAdminSubOrdersAsync(filter);

        // Assert
        result.Should().NotBeNull();
        result.Pagination.TotalCount.Should().Be(1);
        result.Items[0].SubOrderNo.Should().Be("SO-ADM-01");
        result.Items[0].SellerId.Should().Be(targetSellerId);
    }

    [Fact]
    public async Task ListAdminSubOrders_FiltersByTrackingCode_ReturnsMatchingSubOrders()
    {
        // Arrange
        var order = new Order
        {
            Id = Guid.NewGuid(),
            BuyerId = Guid.NewGuid(),
            Status = OrderStatus.Paid,
            TotalAmount = 500000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
        };
        _dbContext.Orders.Add(order);

        _dbContext.SubOrders.AddRange(
            new SubOrder
            {
                Id = Guid.NewGuid(),
                SubOrderNo = "SO-ADM-03",
                OrderId = order.Id,
                BuyerId = order.BuyerId,
                SellerId = Guid.NewGuid(),
                Status = SubOrderStatus.Shipping,
                PaymentMethod = PaymentMethod.Wallet,
                ContactPhone = "0901234567",
                TrackingCode = "GHNADMINTRACK888",
                TotalAmount = 250000m,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            },
            new SubOrder
            {
                Id = Guid.NewGuid(),
                SubOrderNo = "SO-ADM-04",
                OrderId = order.Id,
                BuyerId = order.BuyerId,
                SellerId = Guid.NewGuid(),
                Status = SubOrderStatus.Shipping,
                PaymentMethod = PaymentMethod.Wallet,
                ContactPhone = "0901234567",
                TrackingCode = "GHNADMINTRACK999",
                TotalAmount = 250000m,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            }
        );
        await _dbContext.SaveChangesAsync();

        var filter = new AdminSubOrderFilterRequest(TrackingCode: "GHNADMINTRACK888", Page: 1, PageSize: 10);

        // Act
        var result = await _orderService.ListAdminSubOrdersAsync(filter);

        // Assert
        result.Should().NotBeNull();
        result.Pagination.TotalCount.Should().Be(1);
        result.Items[0].SubOrderNo.Should().Be("SO-ADM-03");
    }

    [Fact]
    public async Task ListAdminSubOrders_FiltersBySearchAndIsEscrowSettled_AndResolvesShopName()
    {
        var sellerId = Guid.NewGuid();
        _mockUserClient
            .Setup(c => c.GetSellerShopAsync(sellerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Commerce.Application.Interfaces.SellerShopResult(true, Guid.NewGuid(), "Cua Hang Admin Test"));

        var order = new Order
        {
            Id = Guid.NewGuid(),
            BuyerId = Guid.NewGuid(),
            Status = OrderStatus.Completed,
            TotalAmount = 400000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
        };
        _dbContext.Orders.Add(order);

        _dbContext.SubOrders.AddRange(
            new SubOrder
            {
                Id = Guid.NewGuid(),
                SubOrderNo = "SUB-SEARCH-HIT",
                OrderId = order.Id,
                BuyerId = order.BuyerId,
                SellerId = sellerId,
                Status = SubOrderStatus.Completed,
                PaymentMethod = PaymentMethod.Wallet,
                ContactPhone = "0901234567",
                ItemsAmount = 200000m,
                PlatformFeeAmount = 10000m,
                PlatformFeePercent = 5m,
                SellerReceiveAmount = 190000m,
                TotalAmount = 200000m,
                IsEscrowSettled = true,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            },
            new SubOrder
            {
                Id = Guid.NewGuid(),
                SubOrderNo = "SUB-SEARCH-MISS",
                OrderId = order.Id,
                BuyerId = order.BuyerId,
                SellerId = sellerId,
                Status = SubOrderStatus.Paid,
                PaymentMethod = PaymentMethod.Cod,
                ContactPhone = "0901234567",
                ItemsAmount = 200000m,
                TotalAmount = 200000m,
                IsEscrowSettled = false,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            }
        );
        await _dbContext.SaveChangesAsync();

        var filter = new AdminSubOrderFilterRequest(
            Search: "search-hit",
            PaymentMethod: PaymentMethod.Wallet,
            IsEscrowSettled: true,
            Page: 1,
            PageSize: 10);

        var result = await _orderService.ListAdminSubOrdersAsync(filter);

        result.Pagination.TotalCount.Should().Be(1);
        result.Items[0].SubOrderNo.Should().Be("SUB-SEARCH-HIT");
        result.Items[0].IsEscrowSettled.Should().BeTrue();
        result.Items[0].ShopName.Should().Be("Cua Hang Admin Test");
    }

    [Fact]
    public async Task GetAdminSubOrderRevenueSummary_AggregatesActiveSubOrdersAndExcludesCancelledByDefault()
    {
        var order = new Order
        {
            Id = Guid.NewGuid(),
            BuyerId = Guid.NewGuid(),
            Status = OrderStatus.Completed,
            TotalAmount = 500000m,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
        };
        _dbContext.Orders.Add(order);

        _dbContext.SubOrders.AddRange(
            new SubOrder
            {
                Id = Guid.NewGuid(),
                SubOrderNo = "SUB-REV-01",
                OrderId = order.Id,
                BuyerId = order.BuyerId,
                SellerId = Guid.NewGuid(),
                Status = SubOrderStatus.Completed,
                PaymentMethod = PaymentMethod.Wallet,
                ContactPhone = "0901234567",
                ItemsAmount = 200000m,
                ShippingFeeAmount = 30000m,
                PlatformFeeAmount = 10000m,
                SystemDiscountAmount = 2000m,
                SellerReceiveAmount = 190000m,
                TotalAmount = 228000m,
                IsEscrowSettled = true,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            },
            new SubOrder
            {
                Id = Guid.NewGuid(),
                SubOrderNo = "SUB-REV-02",
                OrderId = order.Id,
                BuyerId = order.BuyerId,
                SellerId = Guid.NewGuid(),
                Status = SubOrderStatus.Paid,
                PaymentMethod = PaymentMethod.Wallet,
                ContactPhone = "0901234567",
                ItemsAmount = 100000m,
                ShippingFeeAmount = 20000m,
                PlatformFeeAmount = 5000m,
                SystemDiscountAmount = 0m,
                SellerReceiveAmount = 95000m,
                TotalAmount = 120000m,
                IsEscrowSettled = false,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            },
            new SubOrder
            {
                Id = Guid.NewGuid(),
                SubOrderNo = "SUB-REV-CANCEL",
                OrderId = order.Id,
                BuyerId = order.BuyerId,
                SellerId = Guid.NewGuid(),
                Status = SubOrderStatus.Cancelled,
                PaymentMethod = PaymentMethod.Wallet,
                ContactPhone = "0901234567",
                ItemsAmount = 999999m,
                ShippingFeeAmount = 50000m,
                PlatformFeeAmount = 50000m,
                SystemDiscountAmount = 0m,
                SellerReceiveAmount = 949999m,
                TotalAmount = 1049999m,
                IsEscrowSettled = false,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddMinutes(15)
            }
        );
        await _dbContext.SaveChangesAsync();

        var summary = await _orderService.GetAdminSubOrderRevenueSummaryAsync(new AdminSubOrderRevenueFilterRequest());

        summary.TotalSubOrders.Should().Be(3);
        summary.CompletedSubOrders.Should().Be(1);
        summary.SettledSubOrders.Should().Be(1);
        summary.PendingSettlementSubOrders.Should().Be(1);
        summary.TotalItemsAmount.Should().Be(300000m);
        summary.TotalShippingFeeAmount.Should().Be(50000m);
        summary.TotalSellerReceiveAmount.Should().Be(285000m);
        summary.TotalPlatformFeeAmount.Should().Be(15000m);
        summary.TotalSystemDiscountAmount.Should().Be(2000m);
        summary.NetPlatformRevenueAmount.Should().Be(13000m);
        summary.SettledSellerWalletAmount.Should().Be(190000m);
    }

    [Fact]
    public async Task RevenueSummary_CountsDistinctPlatformVoucherBuyersAndExcludesReleasedAndShopVouchers()
    {
        var platform = new DiscountCode
        {
            Id = Guid.NewGuid(),
            Code = "PLATFORM",
            Name = "Platform voucher",
            ScopeType = DiscountScopeType.System,
            DiscountType = DiscountType.FixedAmount,
            DiscountValue = 10000m,
            Status = DiscountStatus.Expired
        };
        var shop = new DiscountCode
        {
            Id = Guid.NewGuid(),
            Code = "SHOP",
            Name = "Shop voucher",
            ScopeType = DiscountScopeType.Shop,
            DiscountType = DiscountType.FixedAmount,
            DiscountValue = 10000m,
            Status = DiscountStatus.Active
        };
        _dbContext.DiscountCodes.AddRange(platform, shop);

        var buyer = Guid.NewGuid();
        _dbContext.DiscountCodeUsages.AddRange(
            Usage(platform.Id, buyer, DiscountUsageStatus.Used, 8000m),
            Usage(platform.Id, buyer, DiscountUsageStatus.Used, 4000m),
            Usage(platform.Id, Guid.NewGuid(), DiscountUsageStatus.Used, 5000m),
            Usage(platform.Id, Guid.NewGuid(), DiscountUsageStatus.Reserved, 10000m),
            Usage(platform.Id, Guid.NewGuid(), DiscountUsageStatus.Released, 10000m),
            Usage(shop.Id, Guid.NewGuid(), DiscountUsageStatus.Used, 10000m));
        await _dbContext.SaveChangesAsync();

        var summary = await _orderService.GetAdminSubOrderRevenueSummaryAsync(new AdminSubOrderRevenueFilterRequest());

        summary.PlatformVoucherBuyerCount.Should().Be(2);
        summary.PlatformVoucherUseCount.Should().Be(3);
        summary.PlatformVoucherDiscountAmount.Should().Be(17000m);

        static DiscountCodeUsage Usage(Guid codeId, Guid userId, DiscountUsageStatus status, decimal amount) => new()
        {
            Id = Guid.NewGuid(),
            DiscountCodeId = codeId,
            UserId = userId,
            Status = status,
            DiscountAmount = amount
        };
    }
}
