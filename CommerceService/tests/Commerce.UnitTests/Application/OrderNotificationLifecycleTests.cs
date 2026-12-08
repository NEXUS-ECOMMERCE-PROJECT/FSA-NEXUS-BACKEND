namespace Commerce.UnitTests.Application;

using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Commerce.Application.Interfaces;
using Commerce.Application.Services.Order.NotificationNotices;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;
using Commerce.Domain.ValueObjects;
using Commerce.UnitTests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed class OrderNotificationLifecycleTests : IDisposable
{
    private readonly TestCommerceDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();

    private sealed class Settings(bool enabled) : INotificationSettings
    {
        public bool Enabled { get; } = enabled;
    }

    public void Dispose() => _db.Dispose();

    private static SubOrder CreateSubOrder(Guid? shopId = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new SubOrder
        {
            Id = Guid.NewGuid(),
            OrderId = Guid.NewGuid(),
            SubOrderNo = "SO-TEST-001",
            BuyerId = Guid.NewGuid(),
            SellerId = Guid.NewGuid(),
            ShopId = shopId ?? Guid.NewGuid(),
            ContactPhone = "0901234567",
            ItemsAmount = 100000m,
            TotalAmount = 120000m,
            SellerReceiveAmount = 95000m,
            PaymentMethod = PaymentMethod.Wallet,
            Status = SubOrderStatus.Paid,
            CreatedAt = now.AddHours(-1),
            PaidAt = now.AddMinutes(-30),
            PaymentDeadlineAt = now.AddMinutes(15),
            SellerRespondDeadlineAt = now.AddHours(23),
            ShippingAddress = new ShippingAddressSnapshot
            {
                ReceiverName = "Buyer",
                ContactPhone = "0901234567",
                Street = "123 Street",
                Ward = "Ward 1",
                District = "District 1",
                Province = "HCMC"
            }
        };
    }

    [Fact]
    public void OrderDecisionNotices_EnqueueRejected_CreatesOutboxItemWithCorrectPayload()
    {
        var settings = new Settings(true);
        var subOrder = CreateSubOrder();
        subOrder.Status = SubOrderStatus.Cancelled;
        subOrder.CancelledAt = DateTimeOffset.UtcNow;

        OrderDecisionNotices.EnqueueRejected(_db, settings, subOrder, "Shop is out of stock.");

        _db.NotificationOutbox.Local.Should().ContainSingle();
        var item = _db.NotificationOutbox.Local.First();
        item.Kind.Should().Be("order-decisions");
        item.SubOrderId.Should().Be(subOrder.Id);
        item.SellerUserId.Should().Be(subOrder.SellerId);
        item.Status.Should().Be(NotificationOutboxStatus.Pending);

        using var doc = JsonDocument.Parse(item.PayloadJson!);
        var root = doc.RootElement;
        root.GetProperty("outcome").GetString().Should().Be("Rejected");
        root.GetProperty("orderStatus").GetString().Should().Be("Cancelled");
        root.GetProperty("reason").GetString().Should().Be("Shop is out of stock.");
        root.GetProperty("orderNo").GetString().Should().Be(subOrder.SubOrderNo);
        root.GetProperty("shopId").GetGuid().Should().Be(subOrder.ShopId!.Value);
    }

    [Fact]
    public void OrderDecisionNotices_EnqueueAcceptanceTimedOut_CreatesOutboxItem()
    {
        var settings = new Settings(true);
        var subOrder = CreateSubOrder();
        subOrder.Status = SubOrderStatus.Cancelled;
        subOrder.CancelledAt = DateTimeOffset.UtcNow;

        OrderDecisionNotices.EnqueueAcceptanceTimedOut(_db, settings, subOrder);

        var item = _db.NotificationOutbox.Local.First();
        item.Kind.Should().Be("order-decisions");

        using var doc = JsonDocument.Parse(item.PayloadJson!);
        var root = doc.RootElement;
        root.GetProperty("outcome").GetString().Should().Be("AcceptanceTimedOut");
        root.GetProperty("orderStatus").GetString().Should().Be("Cancelled");
        root.GetProperty("reason").GetString().Should().Contain("24 giờ");
    }

    [Fact]
    public void OrderPaymentTimeoutNotices_Enqueue_CreatesMasterOrderLevelNotice()
    {
        var settings = new Settings(true);
        var now = DateTimeOffset.UtcNow;
        var order = new Order
        {
            Id = Guid.NewGuid(),
            BuyerId = Guid.NewGuid(),
            TotalAmount = 250000m,
            Status = OrderStatus.Cancelled,
            PaymentDeadlineAt = now.AddMinutes(-5),
            CreatedAt = now.AddMinutes(-10)
        };

        OrderPaymentTimeoutNotices.Enqueue(_db, settings, order);

        _db.NotificationOutbox.Local.Should().ContainSingle();
        var item = _db.NotificationOutbox.Local.First();
        item.Kind.Should().Be("order-payment-timeouts");
        item.SellerUserId.Should().Be(Guid.Empty);
        item.Status.Should().Be(NotificationOutboxStatus.Pending);

        using var doc = JsonDocument.Parse(item.PayloadJson!);
        var root = doc.RootElement;
        root.GetProperty("orderId").GetGuid().Should().Be(order.Id);
        root.GetProperty("buyerUserId").GetGuid().Should().Be(order.BuyerId);
        root.GetProperty("orderStatus").GetString().Should().Be("Cancelled");
    }

    [Fact]
    public void OrderBuyerCancellationNotices_Enqueue_CreatesOutboxItem()
    {
        var settings = new Settings(true);
        var subOrder = CreateSubOrder();
        subOrder.Status = SubOrderStatus.Cancelled;
        subOrder.CancelledAt = DateTimeOffset.UtcNow;

        OrderBuyerCancellationNotices.Enqueue(_db, settings, subOrder, SubOrderStatus.Paid, "Buyer changed mind.");

        _db.NotificationOutbox.Local.Should().ContainSingle();
        var item = _db.NotificationOutbox.Local.First();
        item.Kind.Should().Be("order-buyer-cancellations");

        using var doc = JsonDocument.Parse(item.PayloadJson!);
        var root = doc.RootElement;
        root.GetProperty("reason").GetString().Should().Be("Buyer changed mind.");
        root.GetProperty("orderStatus").GetString().Should().Be("Cancelled");
        root.GetProperty("buyerUserId").GetGuid().Should().Be(subOrder.BuyerId);
        root.GetProperty("sellerUserId").GetGuid().Should().Be(subOrder.SellerId);
        root.GetProperty("previousOrderStatus").GetString().Should().Be("Paid");
        root.GetProperty("cancelledBy").GetString().Should().Be("Buyer");
        root.GetProperty("handoverStatus").GetString().Should().Be("NotHandedOver");
        root.GetProperty("orderCreatedAt").GetDateTimeOffset().Should().Be(subOrder.CreatedAt);
        root.GetProperty("paidAt").GetDateTimeOffset().Should().Be(subOrder.PaidAt!.Value);
        root.GetProperty("cancelledAt").GetDateTimeOffset().Should().Be(subOrder.CancelledAt!.Value);
    }

    [Fact]
    public void ShipmentEventNotices_Enqueue_NormalizesStatusAndAddsVersion()
    {
        var settings = new Settings(true);
        var subOrder = CreateSubOrder();
        subOrder.CarrierCode = "GHN";
        subOrder.TrackingCode = "GHN123456";

        ShipmentEventNotices.Enqueue(_db, settings, subOrder, "intransit", reason: null, sourceVersion: 2);

        _db.NotificationOutbox.Local.Should().ContainSingle();
        var item = _db.NotificationOutbox.Local.First();
        item.Kind.Should().Be("shipment-events");

        using var doc = JsonDocument.Parse(item.PayloadJson!);
        var root = doc.RootElement;
        root.GetProperty("status").GetString().Should().Be("InTransit");
        root.GetProperty("sourceVersion").GetInt32().Should().Be(2);
        root.GetProperty("carrier").GetString().Should().Be("GHN");
        root.GetProperty("trackingCode").GetString().Should().Be("GHN123456");
    }

    [Fact]
    public void ShipmentEventNotices_FallbackReasonForFailedStatus_WhenReasonEmpty()
    {
        var settings = new Settings(true);
        var subOrder = CreateSubOrder();

        ShipmentEventNotices.Enqueue(_db, settings, subOrder, "DeliveryFailed", reason: null, sourceVersion: 1);

        var item = _db.NotificationOutbox.Local.First();
        using var doc = JsonDocument.Parse(item.PayloadJson!);
        var root = doc.RootElement;
        root.GetProperty("status").GetString().Should().Be("DeliveryFailed");
        root.GetProperty("reason").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void OrderRefundNotices_Enqueue_CreatesOutboxItemWithRefundAmount()
    {
        var settings = new Settings(true);
        var subOrder = CreateSubOrder();
        var refund = new OrderRefund
        {
            Id = Guid.NewGuid(),
            SubOrderId = subOrder.Id,
            OrderId = subOrder.OrderId,
            RefundType = RefundType.Full,
            Amount = 120000m,
            Status = RefundStatus.Completed,
            ReasonCode = "BUYER_CANCELLED",
            ActorRole = OrderActorRole.Buyer,
            ReasonNote = "Buyer cancelled before confirmation.",
            CompletedAt = DateTimeOffset.UtcNow
        };

        OrderRefundNotices.Enqueue(_db, settings, subOrder, refund);

        _db.NotificationOutbox.Local.Should().ContainSingle();
        var item = _db.NotificationOutbox.Local.First();
        item.Kind.Should().Be("order-refunds");

        using var doc = JsonDocument.Parse(item.PayloadJson!);
        var root = doc.RootElement;
        root.GetProperty("refundAmount").GetDecimal().Should().Be(120000m);
        root.GetProperty("currency").GetString().Should().Be("VND");
        root.GetProperty("refundReason").GetString().Should().Be("Buyer cancelled before confirmation.");
    }

    [Fact]
    public void OrderCompletionAndSettlementNotices_Enqueue_CreatesOutboxItems()
    {
        var settings = new Settings(true);
        var subOrder = CreateSubOrder();
        subOrder.Status = SubOrderStatus.Completed;
        subOrder.CompletedAt = DateTimeOffset.UtcNow;
        subOrder.DeliveredAt = DateTimeOffset.UtcNow.AddHours(-1);

        OrderCompletionNotices.Enqueue(_db, settings, subOrder);
        OrderSettlementNotices.Enqueue(_db, settings, subOrder, subOrder.SellerReceiveAmount);

        _db.NotificationOutbox.Local.Should().HaveCount(2);

        var completion = _db.NotificationOutbox.Local.First(x => x.Kind == "order-completions");
        using (var doc = JsonDocument.Parse(completion.PayloadJson!))
        {
            doc.RootElement.GetProperty("orderStatus").GetString().Should().Be("Completed");
            doc.RootElement.GetProperty("deliveryStatus").GetString().Should().Be("Delivered");
        }

        var settlement = _db.NotificationOutbox.Local.First(x => x.Kind == "order-settlements");
        using (var doc = JsonDocument.Parse(settlement.PayloadJson!))
        {
            doc.RootElement.GetProperty("netCreditAmount").GetDecimal().Should().Be(subOrder.SellerReceiveAmount);
            doc.RootElement.GetProperty("currency").GetString().Should().Be("VND");
        }
    }

    [Fact]
    public void OrderCompletionNotices_EnqueueAuctionOrder_CreatesAwaitingDataAuctionOutboxItem()
    {
        var settings = new Settings(true);
        var now = DateTimeOffset.UtcNow;
        var auctionOrder = new AuctionOrder
        {
            Id = Guid.NewGuid(),
            OrderNo = "AUC-TEST-001",
            AuctionId = Guid.NewGuid(),
            BuyerId = Guid.NewGuid(),
            SellerId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Vintage Camera",
            WinningAmount = 500000m,
            RemainingAmount = 450000m,
            SellerReceiveAmount = 475000m,
            PlatformFeeAmount = 25000m,
            Status = SubOrderStatus.Completed,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = now.AddDays(-1),
            PaidAt = now.AddHours(-5),
            DeliveredAt = now.AddMinutes(-30),
            CompletedAt = now
        };

        OrderCompletionNotices.EnqueueAuctionOrder(_db, settings, auctionOrder);

        _db.NotificationOutbox.Local.Should().ContainSingle();
        var item = _db.NotificationOutbox.Local.First();
        item.Kind.Should().Be("order-completions");
        item.SubOrderId.Should().Be(auctionOrder.Id);
        item.SellerUserId.Should().Be(auctionOrder.SellerId);
        item.Status.Should().Be(NotificationOutboxStatus.AwaitingData);

        using var doc = JsonDocument.Parse(item.PayloadJson!);
        doc.RootElement.GetProperty("orderKind").GetString().Should().Be("Auction");
        doc.RootElement.GetProperty("auctionId").GetGuid().Should().Be(auctionOrder.AuctionId);
        doc.RootElement.GetProperty("orderStatus").GetString().Should().Be("Completed");
        doc.RootElement.GetProperty("deliveryStatus").GetString().Should().Be("Delivered");
    }

    [Fact]
    public void Deduplication_CallingEnqueueTwice_DoesNotAddDuplicateItem()
    {
        var settings = new Settings(true);
        var subOrder = CreateSubOrder();

        OrderDecisionNotices.EnqueueRejected(_db, settings, subOrder, "Duplicate call");
        OrderDecisionNotices.EnqueueRejected(_db, settings, subOrder, "Duplicate call");

        _db.NotificationOutbox.Local.Should().ContainSingle("deterministic eventId prevents duplicates in local change tracker");
    }
}
