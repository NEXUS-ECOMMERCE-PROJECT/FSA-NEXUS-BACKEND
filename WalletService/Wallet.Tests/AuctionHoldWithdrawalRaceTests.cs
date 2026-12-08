namespace Wallet.Tests;

using Microsoft.EntityFrameworkCore;
using Wallet.Application.Features.AdminWallets.Commands.ProcessWithdrawal;
using Wallet.Application.Features.Holds.Commands.CreateHold;
using Wallet.Application.Features.Withdrawals.Commands.CancelWithdrawal;
using Wallet.Application.Features.Holds.Commands.ReleaseHold;
using Wallet.Application.Features.Withdrawals.Commands.RequestWithdrawal;
using Wallet.Domain.Entities;
using Wallet.Domain.Enums;
using Wallet.Domain.Exceptions;
using Wallet.Infrastructure.Persistence;
using Wallet.Tests.Support;
using Xunit;

[Collection(PostgresTestCollection.Name)]
public sealed class AuctionHoldWithdrawalRaceTests
{
    [DisposablePostgresFact]
    public async Task ConcurrentHoldAndWithdrawal_CannotOverreserve()
    {
        var options = await Setup();
        var owner = Guid.NewGuid();
        await using (var setup = new WalletDbContext(options))
        {
            setup.Wallets.Add(new WalletAccount
                { Id = Guid.NewGuid(), UserId = owner, Balance = 100000, Currency = CurrencyCode.Vnd });
            await setup.SaveChangesAsync();
        }
        var reference = Guid.NewGuid().ToString();
        var hold = new CreateHoldCommand(owner, "AUCTION_DEPOSIT", reference, 70000, "VND", null)
            { IdempotencyKey = $"hold:{reference}" };
        var withdrawal = new RequestWithdrawalCommand(70000, "VND", "bank", "123456", "Holder")
            { UserId = owner.ToString(), IdempotencyKey = $"wd-{reference}" };
        await using var a = new WalletDbContext(options);
        await using var b = new WalletDbContext(options);
        var results = await Task.WhenAll(
            Succeeds(() => new CreateHoldCommandHandler(a).Handle(hold, default)),
            Succeeds(() => new RequestWithdrawalCommandHandler(b).Handle(withdrawal, default)));
        Assert.Single(results, value => value);
        await using var verify = new WalletDbContext(options);
        var wallet = await verify.Wallets.SingleAsync(wallet => wallet.UserId == owner);
        Assert.Equal(30000m, wallet.AvailableBalance);
        Assert.Equal(results[0] ? 70000m : 0m, wallet.LockedBalance);
        Assert.Equal(results[1] ? 30000m : 100000m, wallet.Balance);
    }

    [DisposablePostgresFact]
    public async Task ConcurrentCancellationAndApproval_OnlyOneWins_AndTheDebitIsNeverRepeated()
    {
        var options = await Setup();
        var owner = Guid.NewGuid();
        Guid withdrawalId;
        await using (var setup = new WalletDbContext(options))
        {
            setup.Wallets.Add(new WalletAccount { UserId = owner, Balance = 100_000m, Currency = CurrencyCode.Vnd });
            await setup.SaveChangesAsync();
            var created = await new RequestWithdrawalCommandHandler(setup).Handle(
                new RequestWithdrawalCommand(70_000m, "VND", "VCB", "123456", "Seller")
                { UserId = owner.ToString(), IdempotencyKey = "wd-race-approve-cancel" }, default);
            withdrawalId = Guid.Parse(created.WithdrawalId);
        }

        await using var sellerContext = new WalletDbContext(options);
        await using var staffContext = new WalletDbContext(options);
        var results = await Task.WhenAll(
            TryTransition(() => new CancelWithdrawalCommandHandler(sellerContext).Handle(
                new CancelWithdrawalCommand(withdrawalId) { UserId = owner }, default)),
            TryTransition(() => new ProcessWithdrawalCommandHandler(staffContext).Handle(
                new ProcessWithdrawalCommand("Approve") { WithdrawalId = withdrawalId, AdminUserId = Guid.NewGuid().ToString() }, default)));
        Assert.Single(results, value => value);

        await using var verify = new WalletDbContext(options);
        var wallet = await verify.Wallets.SingleAsync(item => item.UserId == owner);
        var request = await verify.WithdrawalRequests.SingleAsync(item => item.Id == withdrawalId);
        var entries = await verify.WalletTransactions.Where(item => item.ReferenceId == withdrawalId).ToListAsync();
        Assert.Single(entries, entry => entry.Type == WalletTransactionType.WithdrawalDebit);
        Assert.Equal(results[0] ? 1 : 0, entries.Count(entry => entry.Type == WalletTransactionType.WithdrawalReversal));
        Assert.Equal(results[0] ? WithdrawalStatus.Cancelled : WithdrawalStatus.Approved, request.Status);
        Assert.Equal(results[0] ? 100_000m : 30_000m, wallet.Balance);
    }

    private static async Task<bool> TryTransition(Func<Task> action)
    {
        try { await action(); return true; }
        catch (BusinessRuleValidationException error) when (error.ErrorCode == "WITHDRAWAL_INVALID_TRANSITION")
        { return false; }
    }

    [DisposablePostgresFact]
    public async Task FrozenWallet_CannotCreateButCanReleaseExistingHold()
    {
        var options = await Setup();
        var owner = Guid.NewGuid();
        await using var context = new WalletDbContext(options);
        var wallet = new WalletAccount
            { Id = Guid.NewGuid(), UserId = owner, Balance = 100000, Currency = CurrencyCode.Vnd };
        context.Wallets.Add(wallet);
        await context.SaveChangesAsync();
        var reference = Guid.NewGuid().ToString();
        var command = new CreateHoldCommand(owner, "AUCTION_DEPOSIT", reference, 30000, "VND", null)
            { IdempotencyKey = $"hold:{reference}" };
        var created = await new CreateHoldCommandHandler(context).Handle(command, default);
        wallet.Status = "SUSPENDED";
        await context.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            new CreateHoldCommandHandler(context).Handle(command with
                { ReferenceId = reference + "-2", IdempotencyKey = $"hold:{reference}:2" }, default));
        Assert.Equal("WALLET_FROZEN", error.ErrorCode);
        var result = await new ReleaseHoldCommandHandler(context).Handle(
            new ReleaseHoldCommand("AUCTION_CANCELLED")
                { HoldId = created.Hold.HoldId, IdempotencyKey = $"release:{reference}" }, default);
        Assert.Equal("Released", result.Status);
        Assert.Equal(0, wallet.LockedBalance);
    }

    private static async Task<bool> Succeeds(Func<Task> action)
    {
        try { await action(); return true; }
        catch (InsufficientBalanceException) { return false; }
    }

    private static async Task<DbContextOptions<WalletDbContext>> Setup()
    {
        var connectionString = Environment.GetEnvironmentVariable("WALLET_STRIPE_TEST_DATABASE")
            ?? throw new InvalidOperationException("Disposable PostgreSQL test database is required.");
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql(connectionString).Options;
        await using var context = new WalletDbContext(options);
        await context.Database.MigrateAsync();
        return options;
    }
}
