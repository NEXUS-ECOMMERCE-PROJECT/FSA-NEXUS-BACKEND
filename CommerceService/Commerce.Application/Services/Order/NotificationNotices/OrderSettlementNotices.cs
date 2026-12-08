namespace Commerce.Application.Services.Order.NotificationNotices;

using System;
using System.Linq;
using System.Text.Json;
using Commerce.Application.Interfaces;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;

/// <summary>
/// Enqueues "order-settlements" notifications when escrow funds are released and credited to the seller's wallet.
/// </summary>
public static class OrderSettlementNotices
{
    public const string Kind = "order-settlements";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static void Enqueue(ICommerceDbContext db, INotificationSettings? settings, SubOrder subOrder, decimal settledAmount)
    {
        if (settings is not { Enabled: true } || settledAmount <= 0)
            return;

        var eventId = NotificationEventIdGenerator.Generate(Kind, subOrder.Id, "settled");
        if (db.NotificationOutbox.Local.Any(x => x.EventId == eventId))
            return;

        var now = DateTimeOffset.UtcNow;
        var shopId = subOrder.ShopId;
        var isAwaitingData = !shopId.HasValue || shopId.Value == Guid.Empty;

        var payload = new
        {
            sourceEventId = eventId,
            orderId = subOrder.Id,
            shopId = shopId ?? Guid.Empty,
            sellerUserId = subOrder.SellerId,
            orderKind = "Regular",
            orderNo = subOrder.SubOrderNo,
            netCreditAmount = settledAmount,
            currency = "VND",
            settledAt = now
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
