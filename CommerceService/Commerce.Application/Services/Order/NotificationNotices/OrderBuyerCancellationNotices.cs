namespace Commerce.Application.Services.Order.NotificationNotices;

using System;
using System.Linq;
using System.Text.Json;
using Commerce.Application.Interfaces;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;

/// <summary>
/// Enqueues "order-buyer-cancellations" notifications when a buyer cancels a sub-order before seller confirmation.
/// </summary>
public static class OrderBuyerCancellationNotices
{
    public const string Kind = "order-buyer-cancellations";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static void Enqueue(ICommerceDbContext db, INotificationSettings? settings, SubOrder subOrder, SubOrderStatus previousStatus, string? reason)
    {
        if (settings is not { Enabled: true } ||
            previousStatus is not (SubOrderStatus.Paid or SubOrderStatus.Shipping) ||
            subOrder.PaidAt is not { } paidAt ||
            subOrder.CancelledAt is not { } cancelledAt)
            return;

        var eventId = NotificationEventIdGenerator.Generate(Kind, subOrder.Id, "buyer-cancel");
        if (db.NotificationOutbox.Local.Any(x => x.EventId == eventId))
            return;

        var now = DateTimeOffset.UtcNow;
        var cleanedReason = reason is null
            ? string.Empty
            : new string(reason.Select(character => char.IsControl(character) ? ' ' : character).ToArray()).Trim();
        var effectiveReason = string.IsNullOrWhiteSpace(cleanedReason)
            ? "Buyer cancelled sub-order."
            : (cleanedReason.Length > 500 ? cleanedReason[..500] : cleanedReason);
        var shopId = subOrder.ShopId;
        var isAwaitingData = !shopId.HasValue || shopId.Value == Guid.Empty;

        var payload = new
        {
            sourceEventId = eventId,
            orderId = subOrder.Id,
            shopId = shopId ?? Guid.Empty,
            buyerUserId = subOrder.BuyerId,
            sellerUserId = subOrder.SellerId,
            orderKind = "Regular",
            orderNo = subOrder.SubOrderNo,
            previousOrderStatus = previousStatus == SubOrderStatus.Paid ? "Paid" : "Shipping",
            orderStatus = "Cancelled",
            cancelledBy = "Buyer",
            handoverStatus = "NotHandedOver",
            reason = effectiveReason,
            orderCreatedAt = subOrder.CreatedAt,
            paidAt,
            cancelledAt
        };

        var payloadJson = JsonSerializer.Serialize(payload, Json);

        db.NotificationOutbox.Add(new NotificationOutboxItem
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            Kind = Kind,
            SubOrderId = subOrder.Id,
            SellerUserId = subOrder.SellerId,
            PayloadJson = payloadJson,
            Status = isAwaitingData ? NotificationOutboxStatus.AwaitingData : NotificationOutboxStatus.Pending,
            NextRetryAt = now,
            GiveUpAt = now.AddHours(24),
            CreatedAt = now,
            UpdatedAt = now
        });
    }
}
