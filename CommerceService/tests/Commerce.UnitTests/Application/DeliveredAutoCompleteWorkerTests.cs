namespace Commerce.UnitTests.Application;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Commerce.Api.Workers;
using Commerce.Application.Interfaces;
using Commerce.Application.Services.Settlement;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;
using Commerce.UnitTests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

public sealed class DeliveredAutoCompleteWorkerTests : IDisposable
{
    private readonly TestCommerceDbContext _dbContext;
    private readonly Mock<IWalletClient> _mockWalletClient = new();
    private readonly Mock<IUserClient> _mockUserClient = new();
    private readonly Mock<ICatalogClient> _mockCatalogClient = new();

    public DeliveredAutoCompleteWorkerTests()
    {
        _dbContext = TestDbContextFactory.CreateInMemoryDbContext();
    }

    public void Dispose() => _dbContext.Dispose();

    private ServiceProvider BuildServiceProvider(int graceMinutes = 4320)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OrderLifecycle:AutoCompleteDeliveredMinutes"] = graceMinutes.ToString(),
                ["Settlement:ProtocolVersion"] = "2",
                ["Settlement:LegacyV1Enabled"] = "false",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<ICommerceDbContext>(_dbContext);
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton(_mockWalletClient.Object);
        services.AddSingleton(_mockUserClient.Object);
        services.AddSingleton(_mockCatalogClient.Object);
        services.AddSingleton<ISettlementService>(sp =>
            new SettlementService(
                _dbContext,
                _mockWalletClient.Object,
                config,
                NullLogger<SettlementService>.Instance));

        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task ProcessBatchAsync_ShouldAutoCompleteAndSettleV2ToSellerAndPlatform_WhenDeliveredOver3DaysAgo()
    {
        var now = DateTimeOffset.UtcNow;
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var expiredSubId = Guid.NewGuid();
        var refundedSiblingId = Guid.NewGuid();
        var withinWindowSubId = Guid.NewGuid();

        var order1 = new Order
        {
            Id = orderId,
            BuyerId = buyerId,
            Status = OrderStatus.Paid,
            TotalAmount = 230_000m,
            PaymentDeadlineAt = now.AddDays(-5),
        };
        var expiredSub = new SubOrder
        {
            Id = expiredSubId,
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = sellerId,
            SubOrderNo = "SO-AUTO-3D-1",
            Status = SubOrderStatus.Delivered,
            PaymentMethod = PaymentMethod.Wallet,
            ContactPhone = "0901234567",
            PaymentDeadlineAt = now.AddDays(-5),
            DeliveredAt = now.AddDays(-3).AddMinutes(-5),
            ItemsAmount = 200_000m,
            ShippingFeeAmount = 30_000m,
            PlatformFeeAmount = 10_000m,
            PlatformFeePercent = 5m,
            SellerReceiveAmount = 190_000m,
            TotalAmount = 230_000m,
            SettlementProtocolVersion = 2,
            Items = new List<SubOrderItem>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SubOrderId = expiredSubId,
                    SellerId = sellerId,
                    ProductId = Guid.NewGuid(),
                    SkuId = Guid.NewGuid(),
                    ProductNameSnapshot = "Item A",
                    Quantity = 1,
                    UnitPrice = 200_000m,
                    UnitPriceAfterDiscount = 200_000m,
                    LineTotal = 200_000m,
                }
            }
        };
        var refundedSibling = new SubOrder
        {
            Id = refundedSiblingId,
            OrderId = orderId,
            BuyerId = buyerId,
            SellerId = Guid.NewGuid(),
            SubOrderNo = "SO-AUTO-3D-REFUND",
            Status = SubOrderStatus.Refunded,
            PaymentMethod = PaymentMethod.Wallet,
            ContactPhone = "0901234567",
            PaymentDeadlineAt = now.AddDays(-5),
        };

        var order2Id = Guid.NewGuid();
        var order2 = new Order
        {
            Id = order2Id,
            BuyerId = buyerId,
            Status = OrderStatus.Paid,
            TotalAmount = 150_000m,
            PaymentDeadlineAt = now.AddDays(-3),
        };
        var recentSub = new SubOrder
        {
            Id = withinWindowSubId,
            OrderId = order2Id,
            BuyerId = buyerId,
            SellerId = sellerId,
            SubOrderNo = "SO-AUTO-3D-RECENT",
            Status = SubOrderStatus.Delivered,
            PaymentMethod = PaymentMethod.Wallet,
            ContactPhone = "0901234567",
            PaymentDeadlineAt = now.AddDays(-3),
            DeliveredAt = now.AddDays(-2), // Within 3-day window
            ItemsAmount = 150_000m,
            SellerReceiveAmount = 142_500m,
            PlatformFeeAmount = 7_500m,
            TotalAmount = 150_000m,
            SettlementProtocolVersion = 2,
        };

        _dbContext.Orders.AddRange(order1, order2);
        _dbContext.SubOrders.AddRange(expiredSub, refundedSibling, recentSub);
        await _dbContext.SaveChangesAsync();

        _mockWalletClient
            .Setup(w => w.SettleOrderPayoutAsync(It.IsAny<WalletSettlementRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(WalletCallOutcome.Ok());
        _mockUserClient
            .Setup(u => u.AdjustReputationAsync(It.IsAny<ReputationAdjustRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReputationAdjustResponse(Guid.NewGuid(), "Seller", false, false, 50, 51, 1, "Standard"));

        using var provider = BuildServiceProvider();
        var worker = new DeliveredAutoCompleteWorker(
            provider,
            NullLogger<DeliveredAutoCompleteWorker>.Instance,
            provider.GetRequiredService<IConfiguration>());

        var count = await worker.ProcessBatchAsync(CancellationToken.None);

        count.Should().Be(1);

        var updatedExpired = await _dbContext.SubOrders.SingleAsync(s => s.Id == expiredSubId);
        updatedExpired.Status.Should().Be(SubOrderStatus.Completed);
        updatedExpired.CompletedAt.Should().NotBeNull();
        updatedExpired.IsEscrowSettled.Should().BeTrue();

        var updatedParent = await _dbContext.Orders.SingleAsync(o => o.Id == orderId);
        updatedParent.Status.Should().Be(OrderStatus.Completed);

        var untouchedRecent = await _dbContext.SubOrders.SingleAsync(s => s.Id == withinWindowSubId);
        untouchedRecent.Status.Should().Be(SubOrderStatus.Delivered);

        _mockWalletClient.Verify(
            w => w.SettleOrderPayoutAsync(
                It.Is<WalletSettlementRequest>(r =>
                    r.BusinessType == SettlementService.OrderPayout &&
                    r.ParentOrderId == orderId &&
                    r.SubOrderId == expiredSubId &&
                    r.SellerId == sellerId &&
                    r.SellerReceiveAmount == 190_000m &&
                    r.PlatformFeeAmount == 10_000m &&
                    r.ShippingAmount == 30_000m &&
                    r.OrderEscrowAmount == 230_000m),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _mockUserClient.Verify(
            u => u.AdjustReputationAsync(
                It.Is<ReputationAdjustRequest>(r => r.UserId == sellerId && r.ScoreDelta == 1),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _mockUserClient.Verify(
            u => u.AdjustReputationAsync(
                It.Is<ReputationAdjustRequest>(r => r.UserId == buyerId && r.TargetRole == "Buyer" &&
                    r.ScoreDelta == 1 && r.ReferenceId == updatedExpired.SubOrderNo),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _mockCatalogClient.Verify(
            c => c.SyncPurchasesBatchAsync(buyerId, expiredSubId, It.IsAny<IEnumerable<Guid>>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
