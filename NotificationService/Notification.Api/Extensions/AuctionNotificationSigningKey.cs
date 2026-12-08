namespace Notification.Api.Extensions;

using System.Security.Cryptography;
using System.Text;

public static class AuctionNotificationSigningKey
{
    public sealed record Diagnostics(string Source, int Utf8ByteLength, string? Sha256Prefix, bool IsUsable);

    public sealed record Selection(string? Value, Diagnostics Diagnostics);

    public static Selection Select(IConfiguration configuration) =>
        Select(configuration, Environment.GetEnvironmentVariable("AUCTION_NOTIFICATION_SIGNING_KEY"));

    // The explicit environment value also lets tests verify the runtime precedence without
    // changing process-wide environment variables while other tests are running.
    public static Selection Select(IConfiguration configuration, string? environmentValue)
    {
        var source = environmentValue is not null ? "AUCTION_NOTIFICATION_SIGNING_KEY" :
            configuration["AuctionNotificationAuth:SigningKey"] is not null ? "AuctionNotificationAuth:SigningKey" :
            "InternalSecurity:ServiceKey";
        var value = environmentValue ?? configuration["AuctionNotificationAuth:SigningKey"]
            ?? configuration["InternalSecurity:ServiceKey"];
        var bytes = value is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(value);
        var usable = !string.IsNullOrWhiteSpace(value) && bytes.Length >= 32;
        var fingerprint = usable ? Convert.ToHexString(SHA256.HashData(bytes))[..16] : null;
        return new Selection(value, new Diagnostics(source, bytes.Length, fingerprint, usable));
    }
}
