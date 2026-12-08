namespace Commerce.Application.Services.Order.NotificationNotices;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Commerce.Application.Interfaces;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;

/// <summary>
/// Enqueues "shipment-events" notifications when parcel logistics status changes from carrier (GHN).
/// </summary>
public static class ShipmentEventNotices
{
    public const string Kind = "shipment-events";

    private static readonly HashSet<string> ValidStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Created", "PickedUp", "InTransit", "OutForDelivery", "Delivered",
        "DeliveryFailed", "Returning", "Returned", "Cancelled"
    };

    private static readonly HashSet<string> ReasonRequiredStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "DeliveryFailed", "Returning", "Returned", "Cancelled"
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static string NormalizeStatus(string rawStatus)
    {
        if (string.IsNullOrWhiteSpace(rawStatus))
            return "InTransit";

        var trimmed = rawStatus.Trim();
        var match = ValidStatuses.FirstOrDefault(s => s.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        return match ?? "InTransit";
    }

    public static void Enqueue(ICommerceDbContext db, INotificationSettings? settings, SubOrder subOrder, string status, string? reason = null, int sourceVersion = 1)
    {
        if (settings is not { Enabled: true })
            return;

        var normalizedStatus = NormalizeStatus(status);
        var eventId = NotificationEventIdGenerator.Generate(Kind, subOrder.Id, normalizedStatus, sourceVersion);
        if (db.NotificationOutbox.Local.Any(x => x.EventId == eventId))
            return;

        var now = DateTimeOffset.UtcNow;
        var effectiveReason = reason;
        if (ReasonRequiredStatuses.Contains(normalizedStatus) && string.IsNullOrWhiteSpace(effectiveReason))
        {
            effectiveReason = $"Delivery status updated to {normalizedStatus} by carrier.";
        }

        if (effectiveReason is { Length: > 500 })
        {
            effectiveReason = effectiveReason[..500];
        }

        var shopId = subOrder.ShopId;
        var isAwaitingData = !shopId.HasValue || shopId.Value == Guid.Empty;

        var payload = new
        {
            sourceEventId = eventId,
            shipmentId = subOrder.Id,
            orderId = subOrder.Id,
            shopId = shopId ?? Guid.Empty,
            buyerUserId = subOrder.BuyerId,
            sellerUserId = subOrder.SellerId,
            orderKind = "Regular",
            orderNo = subOrder.SubOrderNo,
            carrier = !string.IsNullOrWhiteSpace(subOrder.CarrierCode) ? subOrder.CarrierCode : "GHN",
            trackingCode = subOrder.TrackingCode ?? string.Empty,
            sourceVersion = Math.Max(1, sourceVersion),
            status = normalizedStatus,
            paidAt = subOrder.PaidAt ?? now,
            sellerAcceptedAt = subOrder.SellerAcceptedAt ?? now,
            shipmentCreatedAt = subOrder.SellerAcceptedAt ?? now,
            occurredAt = now,
            reason = effectiveReason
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
