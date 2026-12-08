namespace Notification.Application.Services.Email;

using System;
using System.Globalization;
using System.Net;

public static class OtpEmailContentBuilder
{
    public static (string Subject, string HtmlBody) Build(
        string fullName,
        string otp,
        int expiresInMinutes,
        string purpose)
    {
        var normalizedPurpose = NormalizePurpose(purpose);
        var subject = normalizedPurpose switch
        {
            "password_reset" => "Nexus - Password Reset Verification Code",
            "seller_registration" => "Nexus - Seller Account Verification Code",
            _ => "Nexus - Your Verification Code (OTP)"
        };

        var htmlBody = BuildHtml(fullName, otp, Math.Max(1, expiresInMinutes), normalizedPurpose, expiresAtUtc: null);
        return (subject, htmlBody);
    }

    public static (string Subject, string HtmlBody) BuildDispatch(
        string fullName,
        string otp,
        string purpose,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt)
    {
        var normalizedPurpose = NormalizePurpose(purpose);
        var subject = normalizedPurpose switch
        {
            "password_reset" => "Nexus - Password reset verification code",
            "seller_registration" => "Nexus - Seller registration verification code",
            _ => "Nexus - Registration verification code"
        };

        var remainingMinutes = Math.Max(1, (int)Math.Ceiling((expiresAt - issuedAt).TotalMinutes));
        var htmlBody = BuildHtml(fullName, otp, remainingMinutes, normalizedPurpose, expiresAt.ToUniversalTime());
        return (subject, htmlBody);
    }

    private static string NormalizePurpose(string? purpose)
        => string.IsNullOrWhiteSpace(purpose) ? "registration" : purpose.Trim().ToLowerInvariant();

    private static string BuildHtml(
        string fullName,
        string otp,
        int expiresInMinutes,
        string normalizedPurpose,
        DateTimeOffset? expiresAtUtc)
    {
        var displayName = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(fullName) ? "Customer" : fullName.Trim());
        var encodedOtp = WebUtility.HtmlEncode(otp);
        var durationLabel = expiresInMinutes == 1 ? "1 minute" : $"{expiresInMinutes} minutes";

        var (badgeText, headline, actionMessage) = normalizedPurpose switch
        {
            "password_reset" => (
                "PASSWORD RESET",
                "Reset your Nexus password",
                "We received a request to reset the password for your Nexus account. Enter the one-time verification code below to continue."
            ),
            "seller_registration" => (
                "SELLER ONBOARDING",
                "Verify your Seller application",
                "Please enter the one-time verification code below to confirm your business email address and continue your Seller onboarding on Nexus."
            ),
            _ => (
                "ACCOUNT VERIFICATION",
                "Verify your Nexus account",
                "Thank you for registering on the Nexus platform. Enter the one-time verification code below to activate your account."
            )
        };

        var utcExpiryHtml = expiresAtUtc.HasValue
            ? $" &bull; Expires at <strong>{expiresAtUtc.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC</strong>"
            : string.Empty;

        var preheader = $"Your Nexus verification code is {encodedOtp}. Valid for {durationLabel}.";

        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1.0">
                <meta name="color-scheme" content="light">
                <meta name="supported-color-schemes" content="light">
                <title>{{WebUtility.HtmlEncode(headline)}}</title>
                <style>
                    @media only screen and (max-width: 600px) {
                        .email-shell { padding: 16px 10px !important; }
                        .email-header { padding: 24px 20px !important; }
                        .email-body { padding: 24px 20px !important; }
                        .email-footer { padding: 18px 20px !important; }
                        .otp-digits { font-size: 30px !important; letter-spacing: 6px !important; }
                    }
                </style>
            </head>
            <body style="margin: 0; padding: 0; background-color: #f1f5f9; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; color: #0f172a; -webkit-font-smoothing: antialiased;">
                <span style="display: none !important; visibility: hidden; opacity: 0; color: transparent; height: 0; width: 0; overflow: hidden; mso-hide: all;">{{preheader}}</span>
                <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%" style="background-color: #f1f5f9; width: 100%;">
                    <tr>
                        <td align="center" class="email-shell" style="padding: 36px 16px;">
                            <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%" style="max-width: 560px; width: 100%; background-color: #ffffff; border: 1px solid #e2e8f0; border-radius: 16px; overflow: hidden; box-shadow: 0 8px 24px rgba(15, 23, 42, 0.06);">
                                <tr>
                                    <td class="email-header" style="background-color: #0284c7; background-image: linear-gradient(135deg, #0369a1 0%, #0284c7 55%, #0ea5e9 100%); padding: 28px 32px; text-align: left;">
                                        <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%">
                                            <tr>
                                                <td>
                                                    <span style="display: inline-block; padding: 5px 12px; border-radius: 999px; background-color: rgba(255, 255, 255, 0.18); color: #ffffff; font-size: 11px; font-weight: 700; letter-spacing: 1.4px; text-transform: uppercase;">NEXUS &bull; {{badgeText}}</span>
                                                </td>
                                            </tr>
                                            <tr>
                                                <td style="padding-top: 14px;">
                                                    <h1 style="margin: 0; font-size: 22px; line-height: 1.3; font-weight: 700; color: #ffffff;">{{WebUtility.HtmlEncode(headline)}}</h1>
                                                </td>
                                            </tr>
                                            <tr>
                                                <td style="padding-top: 6px;">
                                                    <p style="margin: 0; font-size: 13px; line-height: 1.4; color: #e0f2fe;">Nexus E-Commerce &amp; Auction Platform</p>
                                                </td>
                                            </tr>
                                        </table>
                                    </td>
                                </tr>
                                <tr>
                                    <td class="email-body" style="padding: 32px 32px 26px 32px; background-color: #ffffff;">
                                        <p style="margin: 0 0 14px 0; font-size: 16px; line-height: 1.5; color: #0f172a;">Hello <strong>{{displayName}}</strong>,</p>
                                        <p style="margin: 0 0 24px 0; font-size: 15px; line-height: 1.65; color: #475569;">{{WebUtility.HtmlEncode(actionMessage)}}</p>

                                        <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%" style="background-color: #f0f9ff; border: 1.5px dashed #38bdf8; border-radius: 12px;">
                                            <tr>
                                                <td align="center" style="padding: 22px 16px;">
                                                    <div style="font-size: 11px; font-weight: 700; letter-spacing: 1.6px; text-transform: uppercase; color: #0369a1; margin-bottom: 10px;">One-Time Verification Code</div>
                                                    <div class="otp-digits" style="font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, 'Liberation Mono', 'Courier New', monospace; font-size: 36px; font-weight: 800; letter-spacing: 8px; color: #0f172a; line-height: 1.2; padding-left: 8px;">{{encodedOtp}}</div>
                                                    <div style="margin-top: 12px; font-size: 13px; line-height: 1.5; color: #0369a1;">Valid for <strong>{{durationLabel}}</strong>{{utcExpiryHtml}}</div>
                                                </td>
                                            </tr>
                                        </table>

                                        <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%" style="margin-top: 24px; background-color: #fffbeb; border-left: 4px solid #f59e0b; border-radius: 6px;">
                                            <tr>
                                                <td style="padding: 12px 16px; font-size: 13px; line-height: 1.55; color: #92400e;">
                                                    <strong>Security notice:</strong> Never share this code with anyone. Nexus staff will never ask you for your OTP or password.
                                                </td>
                                            </tr>
                                        </table>

                                        <p style="margin: 22px 0 0 0; font-size: 13px; line-height: 1.6; color: #64748b;">If you did not request this verification code, you can safely ignore this email.</p>
                                    </td>
                                </tr>
                                <tr>
                                    <td class="email-footer" style="background-color: #f8fafc; border-top: 1px solid #e2e8f0; padding: 18px 32px; text-align: center;">
                                        <p style="margin: 0 0 4px 0; font-size: 12px; line-height: 1.5; color: #64748b;">&copy; {{DateTime.UtcNow.Year}} Nexus E-Commerce &amp; Auction Ecosystem. All rights reserved.</p>
                                        <p style="margin: 0; font-size: 11px; line-height: 1.5; color: #94a3b8;">This is an automated transactional email sent by Nexus Notification Service.</p>
                                    </td>
                                </tr>
                            </table>
                        </td>
                    </tr>
                </table>
            </body>
            </html>
            """;
    }
}
