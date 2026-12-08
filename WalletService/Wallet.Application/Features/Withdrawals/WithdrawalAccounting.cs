namespace Wallet.Application.Features.Withdrawals;

using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Wallet.Application.Interfaces;
using Wallet.Domain.Entities;
using Wallet.Domain.Enums;

internal static class WithdrawalAccounting
{
    internal static Task<Guid?> FindDebitIdAsync(
        IWalletDbContext context, WithdrawalRequest withdrawal, CancellationToken cancellationToken) =>
        context.WalletTransactions.Where(item =>
            item.WalletId == withdrawal.WalletId &&
            item.ReferenceId == withdrawal.Id &&
            item.Type == WalletTransactionType.WithdrawalDebit &&
            item.Status == TransactionStatus.Success)
            .Select(item => (Guid?)item.Id)
            .FirstOrDefaultAsync(cancellationToken);

    internal static WalletTransaction RecordDebit(
        IWalletDbContext context, WalletAccount wallet, WithdrawalRequest withdrawal, decimal balanceBefore) =>
        Record(context, wallet, withdrawal, WalletTransactionType.WithdrawalDebit, balanceBefore,
            $"Withdrawal to {withdrawal.BankName}, {WithdrawalWorkflow.MaskAccount(withdrawal.BankAccountNumber)}; fee {withdrawal.Fee.ToString("0.00", CultureInfo.InvariantCulture)}");

    internal static async Task<WalletTransaction?> RefundPendingAsync(
        IWalletDbContext context, WalletAccount wallet, WithdrawalRequest withdrawal, string note,
        CancellationToken cancellationToken)
    {
        if (await FindDebitIdAsync(context, withdrawal, cancellationToken) is not null)
            return Refund(context, wallet, withdrawal, note);

        // A pending withdrawal created before debit-on-request only reserved funds.
        wallet.ReleaseLockedFunds(withdrawal.Amount);
        return null;
    }

    internal static WalletTransaction Refund(
        IWalletDbContext context, WalletAccount wallet, WithdrawalRequest withdrawal, string note)
    {
        var balanceBefore = wallet.Balance;
        wallet.Deposit(withdrawal.Amount);
        return Record(context, wallet, withdrawal, WalletTransactionType.WithdrawalReversal, balanceBefore, note);
    }

    private static WalletTransaction Record(
        IWalletDbContext context, WalletAccount wallet, WithdrawalRequest withdrawal,
        WalletTransactionType type, decimal balanceBefore, string note)
    {
        var entry = new WalletTransaction
        {
            WalletId = wallet.Id,
            UserId = wallet.UserId.ToString(),
            Type = type,
            Amount = withdrawal.Amount,
            Currency = wallet.Currency.ToString(),
            BalanceBefore = balanceBefore,
            BalanceAfter = wallet.Balance,
            ReferenceId = withdrawal.Id,
            Status = TransactionStatus.Success,
            Note = note
        };
        context.WalletTransactions.Add(entry);
        return entry;
    }
}
