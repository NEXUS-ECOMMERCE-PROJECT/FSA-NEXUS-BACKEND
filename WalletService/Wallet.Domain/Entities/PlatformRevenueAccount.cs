namespace Wallet.Domain.Entities;

using System;

/// <summary>
/// The wallet that holds platform fee revenue earned from completed order settlements.
/// It is an ordinary wallet of a fixed system user; nobody logs in as it.
/// </summary>
public static class PlatformRevenueAccount
{
    public static readonly Guid UserId = new("f0f0f0f0-0000-0000-0000-000000000002");
}
