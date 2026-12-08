namespace Commerce.Application.Services.Order.NotificationNotices;

using System;
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Generates deterministic GUIDs (UUIDv5 equivalent via MD5) for notification events.
/// This ensures deduplication both at the local database index (IX_NotificationOutbox_EventId)
/// and at NotificationService boundary (idempotency key).
/// </summary>
public static class NotificationEventIdGenerator
{
    public static Guid Generate(string eventKind, Guid entityId, string stateOrAction = "", int version = 0)
    {
        var raw = string.IsNullOrEmpty(stateOrAction) && version == 0
            ? $"{eventKind}:{entityId:N}"
            : $"{eventKind}:{entityId:N}:{stateOrAction}:{version}";
        return new Guid(MD5.HashData(Encoding.UTF8.GetBytes(raw)));
    }
}
