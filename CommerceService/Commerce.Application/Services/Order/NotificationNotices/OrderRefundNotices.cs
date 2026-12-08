namespace Commerce.Application.Services.Order.NotificationNotices;

using System;
using System.Linq;
using System.Text.Json;
using Commerce.Application.Interfaces;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;

/// <summary>
/// Enqueues "order-refunds" notifications when an order refund completes successfully to the buyer's wallet.
/// </summary>
public static class OrderRefundNotices
{
    public const string Kind = "order-refunds";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static void Enqueue(ICommerceDbContext db, INotificationSettings? settings, SubOrder subOrder, OrderRefund refund)
    {
        if (settings is not { Enabled: true })
            return;

        var eventId = NotificationEventIdGenerator.Generate(Kind, refund.Id, "refund-completed");
        if (db.NotificationOutbox.Local.Any(x => x.EventId == eventId))
            return;

        var now = DateTimeOffset.UtcNow;
        var reason = string.IsNullOrWhiteSpace(refund.ReasonNote) ? "Refund processed successfully." : refund.ReasonNote;
        if (reason.Length > 500)
            reason = reason[..500];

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
            refundAmount = refund.Amount,
            currency = "VND",
            refundReason = reason,
            refundedAt = refund.CompletedAt ?? now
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
