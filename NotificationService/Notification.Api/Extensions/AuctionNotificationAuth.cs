namespace Notification.Api.Extensions;

using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

public static class AuctionNotificationAuth
{
    public const string Scheme = "AuctionNotifications";
    public const string Policy = "AuctionNotificationWriter";

    public static void AddAuctionNotificationAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddWalletNotificationAuth(configuration);
        var keySelection = AuctionNotificationSigningKey.Select(configuration);
        var signingKey = keySelection.Value;
        services.AddSingleton(keySelection.Diagnostics);
        var serviceId = configuration["AuctionNotificationAuth:ServiceUserId"]
            ?? "00000000-0000-0000-0000-0000000000a1";

        services.AddAuthentication().AddJwtBearer(Scheme, options =>
        {
            options.MapInboundClaims = false;
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var path = context.Request.Path.Value?.TrimEnd('/');
                    if (!HttpMethods.IsPost(context.Request.Method) ||
                        !new[] { "/api/v1/notifications/auction-failed", "/api/v1/notifications/auction-cancelled",
                            "/api/v1/notifications/auction-winner-offers", "/api/v1/notifications/auction-order-payments",
                            "/api/v1/notifications/auction-outbids", "/api/v1/notifications/auction-winners",
                            "/api/v1/notifications/auction-watchlist-bids", "/api/v1/notifications/auction-report-resolved",
                            "/api/v1/notifications/auction-deposits",
                            "/api/v1/notifications/auction-reserve-approval-needed",
                            "/api/v1/notifications/auction-reserve-restriction",
                            "/api/v1/notifications/in-app", "/api/v1/notifications/auction-starts",
                            "/api/v1/notifications/auction-seller-results",
                            "/api/v1/notifications/auction-payment-timeouts",
                            "/api/v1/notifications/auction-seller-payment-timeouts",
                            "/api/v1/notifications/auction-cancellations" }.Contains(path, StringComparer.OrdinalIgnoreCase))
                        context.NoResult();
                    return Task.CompletedTask;
                },
                OnChallenge = context =>
                {
                    var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                        .CreateLogger("Notification.AuctionAuthentication");
                    logger.LogWarning("Auction notification authentication rejected: {FailureType}; path {Path}; trace {TraceId}",
                        context.AuthenticateFailure?.GetType().Name ?? "MissingOrInvalidBearer",
                        context.Request.Path.Value, context.HttpContext.TraceIdentifier);
                    return Task.CompletedTask;
                }
            };
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = "auction-service",
                ValidAudience = "nexus-auction-notifications",
                ValidateIssuerSigningKey = true,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                IssuerSigningKey = string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32
                    ? null : new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                ClockSkew = TimeSpan.FromSeconds(15),
                ValidateLifetime = true
            };
        });
        services.AddAuthorization(options => options.AddPolicy(Policy, policy =>
        {
            policy.AddAuthenticationSchemes(Scheme);
            policy.RequireAuthenticatedUser();
            policy.RequireClaim("sub", serviceId);
            policy.RequireClaim("scope", "auction.notifications.write");
        }));
    }
}
