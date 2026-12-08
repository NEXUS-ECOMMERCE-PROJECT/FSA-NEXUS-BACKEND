namespace Wallet.Tests;

using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Wallet.Application.Features.Wallets.Commands.FreezeWallet;
using Wallet.Application.Features.AdminWallets.Queries.GetPlatformRevenue;
using Wallet.Application.Features.Checkout.Commands.PayOrderWithWallet;
using Wallet.Application.Features.Settlements.Commands.SettleOrderPayout;
using Wallet.Domain.Entities;
using Wallet.Domain.Enums;
using Wallet.Domain.Exceptions;
using Wallet.Tests.Support;
using Xunit;

public sealed class PlatformRevenueTests
{
    [Fact]
    public async Task FreezeWallet_BlocksFreezingPlatformRevenueSystemWallet()
    {
        using var context = new TestWalletDbContext(nameof(FreezeWallet_BlocksFreezingPlatformRevenueSystemWallet));

        var error = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            new FreezeWalletCommandHandler(context).Handle(
                new FreezeWalletCommand(PlatformRevenueAccount.UserId, "TEST") { ActorUserId = Guid.NewGuid().ToString() },
                default));

        Assert.Equal(403, error.StatusCode);
        Assert.Equal("SYSTEM_WALLET_PROTECTED", error.ErrorCode);
    }

    [Fact]
    public async Task GetPlatformRevenue_ReturnsSystemWalletBalance_AndFilteredSubOrderCommissions()
    {
        using var context = new TestWalletDbContext(nameof(GetPlatformRevenue_ReturnsSystemWalletBalance_AndFilteredSubOrderCommissions));
        var buyer = new WalletAccount { Id = Guid.NewGuid(), UserId = Guid.NewGuid(), Balance = 1_000_000m, Currency = CurrencyCode.Vnd };
        var seller = new WalletAccount { Id = Guid.NewGuid(), UserId = Guid.NewGuid(), Balance = 0m, Currency = CurrencyCode.Vnd };
        context.Wallets.AddRange(buyer, seller);
        await context.SaveChangesAsync();

        var order1 = Guid.NewGuid();
        var sub1 = Guid.NewGuid();
        var order2 = Guid.NewGuid();
        var sub2 = Guid.NewGuid();

        await new PayOrderWithWalletCommandHandler(context).Handle(
            new PayOrderWithWalletCommand(230_000m) { OrderId = order1, UserId = buyer.UserId.ToString() }, default);
        await new SettleOrderPayoutCommandHandler(context).Handle(
            new SettleOrderPayoutCommand("OrderPayout", order1, sub1, seller.UserId.ToString(), 180_000m, 20_000m, 30_000m, 0m, 230_000m, 0m), default);

        await new PayOrderWithWalletCommandHandler(context).Handle(
            new PayOrderWithWalletCommand(120_000m) { OrderId = order2, UserId = buyer.UserId.ToString() }, default);
        await new SettleOrderPayoutCommandHandler(context).Handle(
            new SettleOrderPayoutCommand("OrderPayout", order2, sub2, seller.UserId.ToString(), 95_000m, 5_000m, 20_000m, 0m, 120_000m, 0m), default);

        var handler = new GetPlatformRevenueQueryHandler(context);
        var all = await handler.Handle(new GetPlatformRevenueQuery(Page: 1, PageSize: 20), default);

        Assert.NotNull(all.SystemWalletId);
        Assert.Equal(PlatformRevenueAccount.UserId, all.SystemUserId);
        Assert.Equal(25_000m, all.CurrentBalance);
        Assert.Equal(25_000m, all.AllTimeCreditedAmount);
        Assert.Equal(25_000m, all.FilteredCreditedAmount);
        Assert.Equal(2, all.TotalTransactions);
        Assert.Equal(2, all.Transactions.Items.Count);

        var filtered = await handler.Handle(new GetPlatformRevenueQuery(Page: 1, PageSize: 20, SubOrderId: sub1), default);
        Assert.Equal(25_000m, filtered.CurrentBalance);
        Assert.Equal(25_000m, filtered.AllTimeCreditedAmount);
        Assert.Equal(20_000m, filtered.FilteredCreditedAmount);
        Assert.Equal(1, filtered.TotalTransactions);
        Assert.Single(filtered.Transactions.Items);
        Assert.Equal(sub1, filtered.Transactions.Items[0].SubOrderId);
    }
}
