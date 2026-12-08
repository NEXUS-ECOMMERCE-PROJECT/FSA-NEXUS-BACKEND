namespace Notification.Tests;

using Microsoft.Extensions.Configuration;
using Notification.Api.Extensions;
using Xunit;

public sealed class AuctionNotificationSigningKeyTests
{
    [Fact]
    public void Select_ReportsActualPreferredSource_AndDetectsOneCharacterMismatch()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AuctionNotificationAuth:SigningKey"] = new string('a', 48),
            ["InternalSecurity:ServiceKey"] = new string('b', 48)
        }).Build();

        var actual = AuctionNotificationSigningKey.Select(config, new string('c', 48));
        var other = AuctionNotificationSigningKey.Select(config, new string('c', 47) + "d");

        Assert.Equal("AUCTION_NOTIFICATION_SIGNING_KEY", actual.Diagnostics.Source);
        Assert.True(actual.Diagnostics.IsUsable);
        Assert.Equal(48, actual.Diagnostics.Utf8ByteLength);
        Assert.NotEqual(actual.Diagnostics.Sha256Prefix, other.Diagnostics.Sha256Prefix);
        Assert.Equal(new string('c', 48), actual.Value);
    }

    [Fact]
    public void Select_ReportsConfiguredFallback_AndRejectsEmptyOverride()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AuctionNotificationAuth:SigningKey"] = new string('a', 48)
        }).Build();

        var configured = AuctionNotificationSigningKey.Select(config, null);
        var emptyOverride = AuctionNotificationSigningKey.Select(config, string.Empty);

        Assert.Equal("AuctionNotificationAuth:SigningKey", configured.Diagnostics.Source);
        Assert.True(configured.Diagnostics.IsUsable);
        Assert.Equal("AUCTION_NOTIFICATION_SIGNING_KEY", emptyOverride.Diagnostics.Source);
        Assert.False(emptyOverride.Diagnostics.IsUsable);
        Assert.Null(emptyOverride.Diagnostics.Sha256Prefix);
    }
}
