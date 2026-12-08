namespace Catalog.Tests;

using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Catalog.Infrastructure.Services.User;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

public sealed class UserClientTests
{
    [Fact]
    public async Task AdjustReputationAsync_IncludesPartnerUserIdInPayload()
    {
        var handler = new CapturingHandler("""{"appliedDelta":1}""");
        var client = new UserClient(new HttpClient(handler) { BaseAddress = new Uri("http://user.test/") }, NullLogger<UserClient>.Instance);
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();

        var ok = await client.AdjustReputationAsync(sellerId, 5, orderId, default, partnerUserId: buyerId);

        Assert.True(ok);
        Assert.Equal("/api/v1/internal/users/reputation-adjust", handler.LastPath);
        using var doc = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal(sellerId, doc.RootElement.GetProperty("userId").GetGuid());
        Assert.Equal(buyerId, doc.RootElement.GetProperty("partnerUserId").GetGuid());
        Assert.Equal("PositiveReview", doc.RootElement.GetProperty("reason").GetString());
        Assert.Equal(orderId.ToString("D"), doc.RootElement.GetProperty("referenceId").GetString());
    }

    [Fact]
    public async Task AdjustReputationAsync_SkipsNeutralThreeStarReview()
    {
        var handler = new CapturingHandler("""{"appliedDelta":0}""");
        var client = new UserClient(new HttpClient(handler) { BaseAddress = new Uri("http://user.test/") }, NullLogger<UserClient>.Instance);

        var ok = await client.AdjustReputationAsync(Guid.NewGuid(), 3, Guid.NewGuid(), default, partnerUserId: Guid.NewGuid(), reviewId: Guid.NewGuid());

        Assert.True(ok);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task SyncProductReviewReputationAsync_PostsLifecyclePayload()
    {
        var handler = new CapturingHandler("""{"appliedDelta":-3}""");
        var client = new UserClient(new HttpClient(handler) { BaseAddress = new Uri("http://user.test/") }, NullLogger<UserClient>.Instance);
        var sellerId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var reviewId = Guid.NewGuid();

        var ok = await client.SyncProductReviewReputationAsync(sellerId, buyerId, productId, orderId, reviewId, 1, "Published");

        Assert.True(ok);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal("/api/v1/internal/users/product-review-reputation", handler.LastPath);
        using var doc = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal(sellerId, doc.RootElement.GetProperty("sellerId").GetGuid());
        Assert.Equal(buyerId, doc.RootElement.GetProperty("buyerId").GetGuid());
        Assert.Equal(productId, doc.RootElement.GetProperty("productId").GetGuid());
        Assert.Equal(orderId, doc.RootElement.GetProperty("orderId").GetGuid());
        Assert.Equal(reviewId, doc.RootElement.GetProperty("reviewId").GetGuid());
        Assert.Equal((short)1, doc.RootElement.GetProperty("ratingStar").GetInt16());
        Assert.Equal("Published", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task SyncProductReviewReputationAsync_FallsBackOn404WithReviewReferencePrefix()
    {
        var handler = new CapturingHandler("""{"appliedDelta":1}""", firstStatusCode: HttpStatusCode.NotFound);
        var client = new UserClient(new HttpClient(handler) { BaseAddress = new Uri("http://user.test/") }, NullLogger<UserClient>.Instance);
        var sellerId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var reviewId = Guid.NewGuid();

        var ok = await client.SyncProductReviewReputationAsync(sellerId, buyerId, productId, orderId, reviewId, 5, "Published");

        Assert.True(ok);
        Assert.Equal(2, handler.CallCount);
        Assert.Equal("/api/v1/internal/users/reputation-adjust", handler.LastPath);
        using var doc = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal($"product-review:{reviewId:D}", doc.RootElement.GetProperty("referenceId").GetString());
        Assert.Equal(buyerId, doc.RootElement.GetProperty("partnerUserId").GetGuid());
    }

    private sealed class CapturingHandler(string responseBody, HttpStatusCode firstStatusCode = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public string? LastPath { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastPath = request.RequestUri!.AbsolutePath;
            LastBody = request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : null;
            var status = CallCount == 1 ? firstStatusCode : HttpStatusCode.OK;
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            };
        }
    }
}
