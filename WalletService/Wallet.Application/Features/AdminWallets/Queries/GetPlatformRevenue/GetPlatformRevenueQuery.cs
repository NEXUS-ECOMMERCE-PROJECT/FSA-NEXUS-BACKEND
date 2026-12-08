namespace Wallet.Application.Features.AdminWallets.Queries.GetPlatformRevenue;

using System;
using MediatR;
using Wallet.Application.Common.Models;

public sealed record GetPlatformRevenueQuery(
    int Page = 1,
    int PageSize = 20,
    DateTimeOffset? FromDate = null,
    DateTimeOffset? ToDate = null,
    Guid? SubOrderId = null) : IRequest<PlatformRevenueResponse>;

public sealed record PlatformRevenueTransactionItem(
    Guid TransactionId,
    Guid? SubOrderId,
    decimal Amount,
    decimal BalanceBefore,
    decimal BalanceAfter,
    string Status,
    string? Note,
    DateTimeOffset CreatedAt);

public sealed record PlatformRevenueResponse(
    Guid? SystemWalletId,
    Guid SystemUserId,
    decimal CurrentBalance,
    decimal AllTimeCreditedAmount,
    decimal FilteredCreditedAmount,
    int TotalTransactions,
    PagedData<PlatformRevenueTransactionItem> Transactions);
