namespace Notification.Api.Controllers.Public;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Notification.Api.Hubs;
using Notification.Api.Extensions;
using Notification.Api.Filters;
using Notification.Application.Services.AuctionWinners;
using Notification.Application.Services.Notifications;
[ApiController]
[Route("api/v1/notifications/auction-winners")]
[ResponseCache(NoStore = true,Location = ResponseCacheLocation.None)]
public sealed class AuctionWinnersController(IAuctionWinnerService service,
    IHubContext<NotificationHub> hub, ILogger<AuctionWinnersController> logger) : ControllerBase
{
    /// <summary>Accepts winner payment-instruction notifications after an auction result commits.</summary>
    [HttpPost]
    [Authorize(Policy = AuctionNotificationAuth.Policy)]
    [RequestSizeLimit(16384)]
    [ProducesResponseType(typeof(AuctionWinnerResponse),StatusCodes.Status200OK)]
    public async Task<IActionResult> Create([FromBody] CreateAuctionWinnerRequest request,CancellationToken ct)
    {
        var result = await service.CreateAsync(request, ct);
        if (!result.IsReplay && result.InboxVisible)
            await NotificationRealtimeDelivery.PublishCreatedAsync(hub, logger, result.UserId, result.NotificationId, "AuctionWon");
        return Ok(result);
    }
    /// <summary>Retrieves an owned winner notification without changing its read state.</summary>
    [HttpGet("{notificationId:guid}")]
    [RequireRole]
    [ProducesResponseType(typeof(InAppNotificationItemResponse),StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid notificationId,CancellationToken ct)
    {
        if (!this.TryGetUserId(out var userId,out var error)) return error;
        return Ok(await service.GetNotificationAsync(userId,notificationId,ct));
    }
}
