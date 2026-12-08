namespace Commerce.Application.Services.Order.NotificationNotices;

using System;
using System.Linq;
using System.Text.Json;
using Commerce.Application.Interfaces;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;

/// <summary>
/// Enqueues "order-payment-timeouts" notifications when an order at PendingPayment status expires its payment deadline.
/// Sent to the Buyer at Master Order level.
/// </summary>
public static class OrderPaymentTimeoutNotices
{
    public const string Kind = "order-payment-timeouts";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static void Enqueue(ICommerceDbContext db, INotificationSettings? settings, Order order)
    {
        if (settings is not { Enabled: true })
            return;

        var eventId = NotificationEventIdGenerator.Generate(Kind, order.Id, "payment-timeout");
        if (db.NotificationOutbox.Local.Any(x => x.EventId == eventId))
            return;

        var now = DateTimeOffset.UtcNow;
        var subOrderId = order.SubOrders?.FirstOrDefault()?.Id ?? order.Id;
        var orderNo = $"ORD-{order.Id.ToString()[..8].ToUpperInvariant()}";

        var payload = new
        {
            sourceEventId = eventId,
            orderId = order.Id,
            buyerUserId = order.BuyerId,
            orderKind = "Regular",
            orderNo = orderNo,
            orderStatus = "Cancelled",
            paymentDeadline = order.PaymentDeadlineAt,
            orderCreatedAt = order.CreatedAt,
            cancelledAt = now
        };

        var payloadJson = JsonSerializer.Serialize(payload, Json);

        db.NotificationOutbox.Add(new NotificationOutboxItem
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            Kind = Kind,
            SubOrderId = subOrderId,
            SellerUserId = Guid.Empty,
            PayloadJson = payloadJson,
            Status = NotificationOutboxStatus.Pending,
            NextRetryAt = now,
            GiveUpAt = now.AddHours(24),
            CreatedAt = now,
            UpdatedAt = now
        });
    }
}
