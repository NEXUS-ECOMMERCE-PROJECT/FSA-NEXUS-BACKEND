namespace Wallet.Application.Features.BankAccounts.Commands.UpdateBankAccount;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Wallet.Application.Common.Extensions;
using Wallet.Application.Interfaces;
using Wallet.Domain.Entities;
using Wallet.Domain.Enums;
using Wallet.Domain.Exceptions;

internal sealed class UpdateBankAccountCommandHandler(IWalletDbContext context)
    : IRequestHandler<UpdateBankAccountCommand, BankAccountResponse>
{
    public async Task<BankAccountResponse> Handle(UpdateBankAccountCommand request, CancellationToken cancellationToken)
    {
        var userId = request.UserId.ToString();
        var bankName = request.BankName.Trim();
        var accountNumber = request.AccountNumber.Trim();
        var accountHolderName = request.AccountHolderName.Trim();

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.LockAuctionKeyAsync($"bank-account:{userId}", cancellationToken);

        var accounts = await context.BankAccounts.Where(item => item.UserId == userId).ToListAsync(cancellationToken);
        var target = accounts.SingleOrDefault(item => item.Id == request.BankAccountId)
            ?? throw new EntityNotFoundException("BANK_ACCOUNT_NOT_FOUND", nameof(BankAccount), request.BankAccountId);
        if (accounts.Any(item => item.Id != target.Id &&
            string.Equals(item.BankName.Trim(), bankName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.AccountNumber.Trim(), accountNumber, StringComparison.Ordinal)))
        {
            throw new BusinessRuleValidationException(
                "BANK_ACCOUNT_DUPLICATE", "This bank account is already saved for the user.", 409);
        }

        if (target.BankName != bankName || target.AccountNumber != accountNumber ||
            target.AccountHolderName != accountHolderName)
        {
            context.AddAuditLog(AuditAction.BankAccountChange, nameof(BankAccount), target.Id.ToString(),
                oldValues: new { target.BankName },
                newValues: new
                {
                    BankName = bankName,
                    AccountNumberChanged = target.AccountNumber != accountNumber,
                    AccountHolderChanged = target.AccountHolderName != accountHolderName
                },
                userId: userId);
            target.BankName = bankName;
            target.AccountNumber = accountNumber;
            target.AccountHolderName = accountHolderName;
            target.UpdatedAt = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return BankAccountResponse.FromEntity(target);
    }
}
