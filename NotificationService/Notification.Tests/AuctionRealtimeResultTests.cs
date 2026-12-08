namespace Notification.Tests;

using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Notification.Api.Controllers.Public;
using Notification.Api.Hubs;
using Notification.Application.Services.Notifications;
using Xunit;

public sealed class AuctionRealtimeResultTests
{
    [Theory]
    [InlineData("OnHold")]
    [InlineData("Lost")]
    [InlineData("SellerClosed")]
    public async Task PublishesThePersistedNoticeOnlyToItsOwner(string status)
    {
        var userId = Guid.NewGuid();
        var notificationId = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new { type = "AuctionDeposit", auctionId = Guid.NewGuid(), audience = "buyer", status });
        var request = new CreateInAppNotificationRequest(userId, "Result", "Body", "AuctionDeposit", payload, Guid.NewGuid());
        AuctionInAppRequestPolicy.Validate(request);

        var service = new Mock<IUserNotificationService>();
        service.Setup(x => x.CreateInAppNotificationAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InAppNotificationItemResponse(notificationId, userId, "Result", "Body", payload,
                false, null, "AuctionDeposit", "Completed", DateTimeOffset.UtcNow));
        var proxy = new Mock<IClientProxy>();
        var clients = new Mock<IHubClients>();
        clients.Setup(x => x.User(userId.ToString())).Returns(proxy.Object);
        var hub = new Mock<IHubContext<NotificationHub>>();
        hub.SetupGet(x => x.Clients).Returns(clients.Object);
        var controller = new InAppNotificationsController(service.Object, hub.Object, NullLogger<InAppNotificationsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        Assert.IsType<OkObjectResult>(await controller.Create(request, CancellationToken.None));
        clients.Verify(x => x.User(userId.ToString()), Times.Once);
        proxy.Verify(x => x.SendCoreAsync("NotificationCreated",
            It.Is<object?[]>(args => JsonSerializer.Serialize(args, (JsonSerializerOptions?)null).Contains(notificationId.ToString())),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
