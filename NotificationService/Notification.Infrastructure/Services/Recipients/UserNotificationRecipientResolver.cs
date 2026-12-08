namespace Notification.Infrastructure.Services.Recipients;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Notification.Application.Interfaces;
public sealed class UserNotificationRecipientResolver(HttpClient http, IConfiguration config) : INotificationRecipientResolver
{
    public async Task<string?> ResolveAsync(Guid userId, CancellationToken ct = default)
    {
        var key = config["INTERNAL_SERVICE_SECRET"] ?? config["InternalSecurity:ServiceKey"];
        if (string.IsNullOrWhiteSpace(key)) throw new HttpRequestException("Recipient service authentication is not configured.");
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/internal/users/contact-info")
        {
            Content = JsonContent.Create(new { userId })
        };
        request.Headers.Add("X-Internal-Service-Key", key);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var contact = await response.Content.ReadFromJsonAsync<Contact>(cancellationToken: ct);
        if (contact?.UserId != userId || string.IsNullOrWhiteSpace(contact.Email) || contact.Email.Length > 254 ||
            !new EmailAddressAttribute().IsValid(contact.Email)) throw new HttpRequestException("Recipient service returned invalid contact data.");
        return contact.Email;
    }
    private sealed record Contact(Guid UserId, string Email);
}
