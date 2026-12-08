namespace Notification.Api.Controllers.Public;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Notification.Api.Hubs;
using Notification.Api.Filters;
using Notification.Application.Services.Notifications;

[ApiController]
[Route("api/v1/notifications/in-app")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class InAppNotificationsController(IUserNotificationService service,
    IHubContext<NotificationHub> hub, ILogger<InAppNotificationsController> logger) : ControllerBase
{
    /// <summary>Creates a recipient notification from an authorized service or administrator.</summary>
    [HttpPost]
    [RequireAuctionTokenOrRole("service", "admin", "staff", AllowInternalKey = true)]
    [RequestSizeLimit(16384)]
    [ProducesResponseType(typeof(InAppNotificationItemResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Create(CreateInAppNotificationRequest request, CancellationToken ct)
    {
        if (HttpContext.Items.ContainsKey(RequireAuctionTokenOrRoleAttribute.AuctionCallerItem))
            AuctionInAppRequestPolicy.Validate(request);
        var result = await service.CreateInAppNotificationAsync(request, ct);
        if (result is not null && result.NotificationType is ("AuctionDeposit" or "AuctionWon"))
            await NotificationRealtimeDelivery.PublishCreatedAsync(hub, logger, result.UserId, result.Id, result.NotificationType);
        return result is null ? NoContent() : Ok(result);
    }
}
