namespace Notification.Tests;

using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Notification.Api.Controllers.Public;
using Notification.Api.Extensions;
using Notification.Application.Interfaces;
using Notification.Application.Services.ServiceEvents;
using Notification.Application.Services.WalletEvents;
using Notification.Application.Services.WalletTopups;
using Notification.Domain.Exceptions;
using Xunit;

public sealed class WalletTopupEventTests
{
    private const string ValidKey = "wallet-topup-unit-test-secret-key-0123456789";

    private static WalletTopupEventRequest ValidRequest()
    {
        var topupId = Guid.NewGuid();
        return new(
            $"wallet-topup:{topupId:D}:succeeded",
            topupId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            500000,
            "VND",
            DateTimeOffset.UtcNow,
            "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01");
    }

    [Fact]
    public async Task CreateTopupAsync_RejectsInvalidFieldsWith400()
    {
        var db = new Mock<INotificationDbContext>(MockBehavior.Strict);
        var service = new WalletEventService(db.Object, TimeProvider.System);
        var valid = ValidRequest();

        WalletTopupEventRequest?[] invalidCases =
        [
            null,
            valid with { SourceEventId = "" },
            valid with { SourceEventId = "   " },
            valid with { SourceEventId = " leading" },
            valid with { SourceEventId = new string('a', 256) },
            valid with { SourceEventId = "wallet-topup:\n1:succeeded" },
            valid with { TopupId = Guid.Empty },
            valid with { TransactionId = Guid.Empty },
            valid with { RecipientUserId = Guid.Empty },
            valid with { Amount = 0 },
            valid with { Amount = -500000 },
            valid with { Currency = "USD" },
            valid with { Currency = "vnd" },
            valid with { ConfirmedAt = default },
            valid with { TraceId = new string('t', 101) },
            valid with { TraceId = "trace\r\ninjected" }
        ];

        foreach (var invalid in invalidCases)
        {
            var ex = await Assert.ThrowsAsync<DomainException>(() => service.CreateTopupAsync(invalid!, CancellationToken.None));
            Assert.Equal(400, ex.StatusCode);
            Assert.Equal("VAL_INVALID_INPUT", ex.ErrorCode);
        }
    }

    [Fact]
    public void WalletTopupEventRequest_RejectsUnmappedJsonMembers()
    {
        var json = """
        {
          "sourceEventId": "wallet-topup:11111111-2222-3333-4444-555555555555:succeeded",
          "topupId": "11111111-2222-3333-4444-555555555555",
          "transactionId": "33333333-4444-5555-6666-777777777777",
          "recipientUserId": "44444444-5555-6666-7777-888888888888",
          "amount": 500000,
          "currency": "VND",
          "confirmedAt": "2026-11-29T08:00:00Z",
          "unexpectedField": "blocked"
        }
        """;

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<WalletTopupEventRequest>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public async Task WalletTopupsController_DelegatesToWalletTopupServiceAndReturnsOk()
    {
        var eventRequest = ValidRequest();
        var request = new WalletTopupRequest(eventRequest.SourceEventId, eventRequest.TopupId,
            eventRequest.TransactionId, eventRequest.RecipientUserId, eventRequest.Amount,
            eventRequest.Currency, eventRequest.ConfirmedAt, eventRequest.TraceId);
        var expected = new WalletTopupResponse(request.SourceEventId, Guid.NewGuid(), false, []);
        var service = new Mock<IWalletTopupService>(MockBehavior.Strict);
        service.Setup(s => s.CreateAsync(request, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var controller = new WalletTopupsController(service.Object);
        var result = await controller.Create(request, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(expected, ok.Value);
        service.VerifyAll();
    }

    [Theory]
    [InlineData("POST", "/api/v1/notifications/wallet-topups", ValidKey, true, false)]
    [InlineData("POST", "/api/v1/notifications/wallet-topups/", ValidKey, true, false)]
    [InlineData("POST", "/api/v1/notifications/wallet-topups", "wrong-key-01234567890123456789012345", false, true)]
    [InlineData("GET", "/api/v1/notifications/wallet-topups", ValidKey, false, false)]
    public async Task WalletNotificationHandler_AuthorizesWalletTopupsPath(
        string method, string path, string suppliedKey, bool expectSuccess, bool expectFail)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["WalletNotificationAuth:ServiceKey"] = ValidKey })
            .Build();
        var options = new Mock<IOptionsMonitor<AuthenticationSchemeOptions>>();
        options.Setup(o => o.Get(WalletNotificationAuth.Scheme)).Returns(new AuthenticationSchemeOptions());
        var handler = new WalletNotificationHandler(options.Object, NullLoggerFactory.Instance, UrlEncoder.Default, config);

        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.Headers["X-Internal-Service-Key"] = suppliedKey;

        await handler.InitializeAsync(
            new AuthenticationScheme(WalletNotificationAuth.Scheme, null, typeof(WalletNotificationHandler)), context);
        var result = await handler.AuthenticateAsync();

        Assert.Equal(expectSuccess, result.Succeeded);
        Assert.Equal(expectFail, result.Failure is not null);
        if (expectSuccess)
        {
            Assert.True(result.Principal!.HasClaim(WalletNotificationAuth.CallerClaim, "wallet"));
        }
    }

    [Fact]
    public async Task WalletNotificationHandler_RejectsUserHeadersAndAuthorizationOnWalletTopups()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["WalletNotificationAuth:ServiceKey"] = ValidKey })
            .Build();
        var options = new Mock<IOptionsMonitor<AuthenticationSchemeOptions>>();
        options.Setup(o => o.Get(WalletNotificationAuth.Scheme)).Returns(new AuthenticationSchemeOptions());

        foreach (var forbiddenHeader in new[] { "Authorization", "x-user-id", "x-user-roles" })
        {
            var handler = new WalletNotificationHandler(options.Object, NullLoggerFactory.Instance, UrlEncoder.Default, config);
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = "/api/v1/notifications/wallet-topups";
            context.Request.Headers["X-Internal-Service-Key"] = ValidKey;
            context.Request.Headers[forbiddenHeader] = "forged";

            await handler.InitializeAsync(
                new AuthenticationScheme(WalletNotificationAuth.Scheme, null, typeof(WalletNotificationHandler)), context);
            var result = await handler.AuthenticateAsync();

            Assert.False(result.Succeeded);
            Assert.NotNull(result.Failure);
        }
    }
}
