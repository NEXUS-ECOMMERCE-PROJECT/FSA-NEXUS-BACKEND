namespace Commerce.Application.Services.Order.NotificationNotices;

using System;
using System.Linq;
using System.Text.Json;
using Commerce.Application.Interfaces;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;

/// <summary>
/// Enqueues "order-completions" notifications when a sub-order transitions to Completed.
/// </summary>
public static class OrderCompletionNotices
{
    public const string Kind = "order-completions";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static void Enqueue(ICommerceDbContext db, INotificationSettings? settings, SubOrder subOrder) =>
        EnqueueCore(
            db, settings,
            orderId: subOrder.Id, shopId: subOrder.ShopId, buyerUserId: subOrder.BuyerId, sellerUserId: subOrder.SellerId,
            auctionId: null, orderKind: "Regular", orderNo: subOrder.SubOrderNo,
            paidAt: subOrder.PaidAt, deliveredAt: subOrder.DeliveredAt, completedAt: subOrder.CompletedAt);

    public static void EnqueueAuctionOrder(ICommerceDbContext db, INotificationSettings? settings, AuctionOrder auctionOrder) =>
        EnqueueCore(
            db, settings,
            orderId: auctionOrder.Id, shopId: null, buyerUserId: auctionOrder.BuyerId, sellerUserId: auctionOrder.SellerId,
            auctionId: auctionOrder.AuctionId, orderKind: "Auction", orderNo: auctionOrder.OrderNo,
            paidAt: auctionOrder.PaidAt, deliveredAt: auctionOrder.DeliveredAt, completedAt: auctionOrder.CompletedAt);

    private static void EnqueueCore(
        ICommerceDbContext db,
        INotificationSettings? settings,
        Guid orderId,
        Guid? shopId,
        Guid buyerUserId,
        Guid sellerUserId,
        Guid? auctionId,
        string orderKind,
        string orderNo,
        DateTimeOffset? paidAt,
        DateTimeOffset? deliveredAt,
        DateTimeOffset? completedAt)
    {
        if (settings is not { Enabled: true })
            return;

        var eventId = NotificationEventIdGenerator.Generate(Kind, orderId, "completed");
        if (db.NotificationOutbox.Local.Any(x => x.EventId == eventId))
            return;

        var now = DateTimeOffset.UtcNow;
        var resolvedCompletedAt = completedAt ?? now;
        var resolvedPaidAt = paidAt ?? resolvedCompletedAt;
        var resolvedDeliveredAt = deliveredAt ?? resolvedCompletedAt;
        if (resolvedDeliveredAt < resolvedPaidAt)
            resolvedDeliveredAt = resolvedPaidAt;
        if (resolvedCompletedAt < resolvedDeliveredAt)
            resolvedCompletedAt = resolvedDeliveredAt;

        var isAwaitingData = !shopId.HasValue || shopId.Value == Guid.Empty;
        var payload = new
        {
            sourceEventId = eventId,
            orderId,
            shopId = shopId ?? Guid.Empty,
            shipmentId = (Guid?)orderId,
            buyerUserId,
            sellerUserId,
            auctionId,
            orderKind,
            orderNo,
            orderStatus = "Completed",
            deliveryStatus = "Delivered",
            paidAt = resolvedPaidAt,
            deliveredAt = resolvedDeliveredAt,
            completedAt = resolvedCompletedAt
        };

        db.NotificationOutbox.Add(new NotificationOutboxItem
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            Kind = Kind,
            SubOrderId = orderId,
            SellerUserId = sellerUserId,
            PayloadJson = JsonSerializer.Serialize(payload, Json),
            Status = isAwaitingData ? NotificationOutboxStatus.AwaitingData : NotificationOutboxStatus.Pending,
            NextRetryAt = now,
            GiveUpAt = now.AddHours(24),
            CreatedAt = now,
            UpdatedAt = now
        });
    }
}
