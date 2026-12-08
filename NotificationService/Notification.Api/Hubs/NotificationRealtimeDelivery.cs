namespace Notification.Api.Hubs;

using Microsoft.AspNetCore.SignalR;

internal static class NotificationRealtimeDelivery
{
    public static async Task PublishCreatedAsync(
        IHubContext<NotificationHub> hub, ILogger logger, Guid recipient, Guid id, string type)
    {
        try
        {
            await hub.Clients.User(recipient.ToString()).SendAsync("NotificationCreated",
                new { notificationId = id, type, createdAt = DateTimeOffset.UtcNow });
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Realtime delivery failed for stored notification {NotificationId}.", id);
        }
    }
}
