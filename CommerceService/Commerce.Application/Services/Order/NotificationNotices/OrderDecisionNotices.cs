namespace Commerce.Application.Services.Order.NotificationNotices;

using System;
using System.Linq;
using System.Text.Json;
using Commerce.Application.Interfaces;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;

/// <summary>
/// Enqueues "order-decisions" notifications for SubOrders (outcome: Rejected or AcceptanceTimedOut).
/// </summary>
public static class OrderDecisionNotices
{
    public const string Kind = "order-decisions";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static void EnqueueRejected(ICommerceDbContext db, INotificationSettings? settings, SubOrder subOrder, string? reason)
    {
        Enqueue(db, settings, subOrder, outcome: "Rejected", reason: reason);
    }

    public static void EnqueueAcceptanceTimedOut(ICommerceDbContext db, INotificationSettings? settings, SubOrder subOrder)
    {
        Enqueue(db, settings, subOrder, outcome: "AcceptanceTimedOut", reason: "Người bán không xác nhận đơn trong vòng 24 giờ quy định.");
    }

    private static void Enqueue(ICommerceDbContext db, INotificationSettings? settings, SubOrder subOrder, string outcome, string? reason)
    {
        if (settings is not { Enabled: true })
            return;

        var eventId = NotificationEventIdGenerator.Generate(Kind, subOrder.Id, outcome);
        if (db.NotificationOutbox.Local.Any(x => x.EventId == eventId))
            return;

        var now = DateTimeOffset.UtcNow;
        var truncatedReason = string.IsNullOrWhiteSpace(reason)
            ? (outcome == "Rejected" ? "Seller rejected the order." : "Order acceptance timed out after 24 hours.")
            : (reason.Length > 500 ? reason[..500] : reason);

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
            outcome = outcome,
            orderStatus = "Cancelled",
            orderNo = subOrder.SubOrderNo,
            reason = truncatedReason,
            paidAt = subOrder.PaidAt ?? now,
            sellerAcceptStartedAt = subOrder.PaidAt ?? now,
            sellerAcceptDeadline = subOrder.SellerRespondDeadlineAt ?? (subOrder.PaidAt ?? now).AddHours(24),
            decidedAt = subOrder.CancelledAt ?? now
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
