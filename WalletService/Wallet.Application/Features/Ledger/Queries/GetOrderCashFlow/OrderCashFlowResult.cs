namespace Wallet.Application.Features.Ledger.Queries.GetOrderCashFlow;

using System;
using System.Collections.Generic;
using Wallet.Application.Common.Models;

public sealed record CashFlowAmounts(
    decimal BuyerReceipts, decimal SellerCredits, decimal BuyerRefunds, decimal PlatformFees,
    decimal SimulatedShipping, decimal VoucherFunding, decimal SellerWithdrawals = 0m)
{
    public decimal TotalExpense => SellerCredits + BuyerRefunds + SimulatedShipping;
    public decimal NetPlatformRevenue => PlatformFees - VoucherFunding;
}

public sealed record CashFlowPoint(DateOnly Period, CashFlowAmounts Amounts);

public sealed record CashFlowEntry(
    Guid Id, string Kind, Guid? OrderId, Guid? SubOrderId, Guid? ReferenceId, decimal Amount,
    decimal? BalanceBefore, decimal? BalanceAfter, decimal SellerAmount, decimal PlatformFee,
    decimal Shipping, decimal Voucher, DateTimeOffset OccurredAt,
    decimal? EscrowBefore, decimal? EscrowAfter, decimal DepositAmount = 0m, decimal? AdditionalPaymentAmount = null);

public sealed record OrderCashFlowResult(
    decimal OrderEscrowBalance, decimal? PlatformWalletBalance, decimal PlatformNetRevenueBalance, CashFlowAmounts Totals, IReadOnlyList<CashFlowPoint> Points,
    PagedData<CashFlowEntry> Entries, decimal CustodyBalance = 0m);
