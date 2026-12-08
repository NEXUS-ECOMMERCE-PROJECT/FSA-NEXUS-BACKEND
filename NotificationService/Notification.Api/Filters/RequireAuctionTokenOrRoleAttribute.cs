namespace Notification.Api.Filters;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Filters;
using Notification.Api.Extensions;

/// <summary>Accepts Auction's scoped service JWT while preserving existing trusted callers.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequireAuctionTokenOrRoleAttribute(params string[] allowedRoles) : Attribute, IAsyncAuthorizationFilter
{
    public const string AuctionCallerItem = "AuctionScopedNotificationWriter";
    public bool AllowInternalKey { get; set; }

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var schemes = context.HttpContext.RequestServices.GetService<IAuthenticationSchemeProvider>();
        var hasAuctionScheme = schemes is not null &&
            await schemes.GetSchemeAsync(AuctionNotificationAuth.Scheme) is not null;
        var authentication = hasAuctionScheme
            ? await context.HttpContext.AuthenticateAsync(AuctionNotificationAuth.Scheme) : null;
        var principal = authentication?.Principal;
        var serviceId = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()
            ["AuctionNotificationAuth:ServiceUserId"] ?? "00000000-0000-0000-0000-0000000000a1";
        if (authentication?.Succeeded == true && principal?.HasClaim("sub", serviceId) == true &&
            principal.HasClaim("scope", "auction.notifications.write"))
        {
            context.HttpContext.Items[AuctionCallerItem] = true;
            return;
        }

        if (AllowInternalKey)
            new RequireServiceKeyOrRoleAttribute(allowedRoles).OnAuthorization(context);
        else
            new RequireRoleAttribute(allowedRoles).OnAuthorization(context);
    }
}
