namespace Wallet.Application.Features.BankAccounts.Commands.UpdateBankAccount;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using MediatR;
using Wallet.Application.Common.Validation;
using Wallet.Application.Features.Withdrawals;

public sealed record UpdateBankAccountCommand(
    [Required, StringLength(150, MinimumLength = 2)] string BankName,
    [Required, StringLength(100, MinimumLength = 4)] string AccountNumber,
    [Required, StringLength(255, MinimumLength = 2)] string AccountHolderName)
    : IRequest<BankAccountResponse>, IRequestValidation
{
    [JsonIgnore] public Guid UserId { get; init; }
    [JsonIgnore] public Guid BankAccountId { get; init; }

    public IEnumerable<ValidationResult> ValidateRequest()
    {
        var userError = RequestValidation.ValidateGuid(UserId, nameof(UserId), "User ID");
        if (userError is not null) yield return userError;

        var accountError = RequestValidation.ValidateGuid(BankAccountId, nameof(BankAccountId), "Bank account ID");
        if (accountError is not null) yield return accountError;

        foreach (var error in WithdrawalWorkflow.ValidateManualBankDetails(
            BankName, AccountNumber, AccountHolderName, nameof(BankName), "Bank name"))
        {
            yield return error;
        }
    }
}
