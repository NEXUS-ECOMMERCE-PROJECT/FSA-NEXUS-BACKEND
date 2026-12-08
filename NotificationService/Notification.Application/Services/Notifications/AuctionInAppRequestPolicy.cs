namespace Notification.Application.Services.Notifications;

using System.Text.Json;
using Notification.Domain.Exceptions;

/// <summary>Limits the shared in-app route when called with Auction's scoped JWT.</summary>
public static class AuctionInAppRequestPolicy
{
    public static void Validate(CreateInAppNotificationRequest request)
    {
        if (!request.SourceEventId.HasValue || request.SourceEventId == Guid.Empty ||
            request.UserId == Guid.Empty ||
            request.NotificationType is not ("AuctionStarted" or "AuctionWon" or "AuctionDeposit") ||
            string.IsNullOrWhiteSpace(request.Payload))
            throw Invalid();

        try
        {
            using var document = JsonDocument.Parse(request.Payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
                !string.Equals(type.GetString(), request.NotificationType, StringComparison.Ordinal) ||
                !root.TryGetProperty("auctionId", out var auctionId) || auctionId.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(auctionId.GetString(), out var parsedId) || parsedId == Guid.Empty ||
                !root.TryGetProperty("audience", out var audience) || audience.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String ||
                (request.NotificationType, audience.GetString(), status.GetString()) is not
                    (("AuctionStarted", "seller", "PendingApproval") or
                     ("AuctionStarted", "seller", "Scheduled") or
                     ("AuctionWon", "buyer", "AwaitingSellerApproval") or
                     ("AuctionDeposit", "buyer", "Failed") or
                     ("AuctionDeposit", "buyer", "Lost") or
                     ("AuctionDeposit", "buyer", "OnHold") or
                     ("AuctionDeposit", "buyer", "SellerClosed")))
                throw Invalid();
        }
        catch (JsonException) { throw Invalid(); }
    }

    private static DomainException Invalid() => new("VAL_INVALID_INPUT",
        "Auction in-app notification fields are invalid.", 400);
}
