namespace Wallet.Application.Features.Ledger.Queries.GetOrderCashFlow;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Wallet.Application.Common;
using Wallet.Application.Common.Models;
using Wallet.Application.Interfaces;
using Wallet.Domain.Entities;
using Wallet.Domain.Enums;
using Wallet.Domain.Exceptions;

internal sealed class GetOrderCashFlowQueryHandler(IWalletDbContext context)
    : IRequestHandler<GetOrderCashFlowQuery, OrderCashFlowResult>
{
    private const int Allocation = -1;
    private const int SellerWithdrawal = -2;
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public async Task<OrderCashFlowResult> Handle(GetOrderCashFlowQuery request, CancellationToken ct)
    {
        var from = request.FromDate.ToUniversalTime();
        var to = request.ToDate.ToUniversalTime();
        if (from.Year < 2000 || to.Year > 9998 || from >= to || (to - from).TotalDays > 36600 ||
            request.Bucket is not ("day" or "month" or "quarter" or "year"))
        {
            throw InvalidRange();
        }

        var periods = new List<DateOnly>();
        for (var period = StartOfPeriod(from.ToOffset(VietnamOffset).DateTime, request.Bucket);
             new DateTimeOffset(period.ToDateTime(TimeOnly.MinValue), VietnamOffset) < to;
             period = NextPeriod(period, request.Bucket))
        {
            if (periods.Count == 400) throw InvalidRange();
            periods.Add(period);
        }

        var (page, pageSize) = PaginationConstants.Normalize(request.Page, request.PageSize);
        var platformWallet = context.Wallets.AsNoTracking().Where(w => w.UserId == PlatformRevenueAccount.UserId);
        var transactions = context.WalletTransactions.AsNoTracking().Where(t =>
            t.Status == TransactionStatus.Success && t.ReferenceId != null &&
            (t.Type == WalletTransactionType.PurchaseDebit ||
             t.Type == WalletTransactionType.DirectGatewayPayment ||
             t.Type == WalletTransactionType.OrderPaymentAdjustmentDebit ||
             t.Type == WalletTransactionType.OrderPaymentAdjustmentRefund ||
             t.Type == WalletTransactionType.EscrowCancellationRefund ||
             t.Type == WalletTransactionType.RefundCredit ||
             t.Type == WalletTransactionType.AuctionDepositRefund ||
             t.Type == WalletTransactionType.RefundFundRefund ||
             t.Type == WalletTransactionType.EscrowRelease ||
             t.Type == WalletTransactionType.PlatformSubsidyCredit ||
             (t.Type == WalletTransactionType.PlatformFeeCredit && platformWallet.Any(w => w.Id == t.WalletId))));
        var settlements = context.OrderSettlements.AsNoTracking().Where(s => s.CreatedAt >= from && s.CreatedAt < to);

        var deposits = context.AuctionDepositEscrows.AsNoTracking();
        var withdrawals = context.WithdrawalRequests.AsNoTracking();
        var data = transactions.Select(t => new
        {
            t.Id, CreatedAt = t.Type == WalletTransactionType.DirectGatewayPayment ? t.UpdatedAt : t.CreatedAt,
            Type = (int)t.Type,
            OrderId = t.Type == WalletTransactionType.AuctionDepositRefund
                ? deposits.Where(d => d.HoldId == t.ReferenceId).Select(d => (Guid?)d.OrderId).FirstOrDefault()
                : null,
            SubOrderId = (Guid?)null,
            t.ReferenceId, t.Amount, Before = (decimal?)t.BalanceBefore, After = (decimal?)t.BalanceAfter,
            Seller = 0m, Fee = 0m, Shipping = 0m, Voucher = 0m,
            Deposit = t.Type == WalletTransactionType.PurchaseDebit || t.Type == WalletTransactionType.DirectGatewayPayment
                ? deposits.Where(d => d.OrderId == t.ReferenceId).Sum(d => (decimal?)d.OriginalAmount) ?? 0m
                : 0m
        }).Where(t => t.CreatedAt >= from && t.CreatedAt < to).Concat(settlements.Select(s => new
        {
            s.Id, s.CreatedAt, Type = Allocation, OrderId = (Guid?)s.ParentOrderId, SubOrderId = (Guid?)s.SubOrderId,
            ReferenceId = (Guid?)null, Amount = s.OrderEscrowAmount + s.DepositEscrowAmount,
            Before = (decimal?)null, After = (decimal?)null, Seller = s.SellerReceiveAmount,
            Fee = s.PlatformFeeAmount, Shipping = s.ShippingAmount, Voucher = s.SubsidyAmount, Deposit = s.DepositEscrowAmount
        })).Concat(withdrawals
            .Where(w => w.Status == WithdrawalStatus.Completed && w.CompletedAt >= from && w.CompletedAt < to)
            .Select(w => new
            {
                w.Id, CreatedAt = w.CompletedAt!.Value, Type = SellerWithdrawal, OrderId = (Guid?)null, SubOrderId = (Guid?)null,
                ReferenceId = (Guid?)w.Id, Amount = w.NetAmount,
                Before = (decimal?)null, After = (decimal?)null, Seller = 0m,
                Fee = 0m, Shipping = 0m, Voucher = 0m, Deposit = 0m
            }));

        var allSettlements = context.OrderSettlements.AsNoTracking();
        var movements = data.Where(e =>
            (e.Type != (int)WalletTransactionType.EscrowRelease &&
             e.Type != (int)WalletTransactionType.PlatformFeeCredit &&
             e.Type != (int)WalletTransactionType.PlatformSubsidyCredit) ||
            !allSettlements.Any(s => s.SubOrderId == e.ReferenceId &&
                (e.Type == (int)WalletTransactionType.EscrowRelease && s.EscrowReleaseTransactionId == e.Id ||
                 e.Type == (int)WalletTransactionType.PlatformFeeCredit && s.PlatformFeeAmount == e.Amount ||
                 e.Type == (int)WalletTransactionType.PlatformSubsidyCredit && s.SubsidyTransactionId == e.Id)));
        var count = await movements.CountAsync(ct);
        var offset = (long)(page - 1) * pageSize;
        var rows = offset >= count ? [] : await movements
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).ThenBy(e => e.Type)
            .Skip((int)offset).Take(pageSize).ToListAsync(ct);
        var settlementIds = rows.Where(e => e.Type == Allocation).Select(e => e.Id.ToString()).ToArray();
        var audit = settlementIds.Length == 0 ? [] : await context.AuditLogs.AsNoTracking()
            .Where(a => a.Action == AuditAction.OrderSettlement && a.EntityName == nameof(OrderSettlement)
                && settlementIds.Contains(a.EntityId))
            .OrderByDescending(a => a.CreatedAt).Select(a => new { a.EntityId, a.OldValues, a.NewValues }).ToListAsync(ct);
        var settlementAudit = audit.ToLookup(a => a.EntityId);
        var entries = rows.Select(e =>
        {
            var type = (WalletTransactionType)e.Type;
            var order = type is WalletTransactionType.PurchaseDebit or WalletTransactionType.DirectGatewayPayment
                or WalletTransactionType.OrderPaymentAdjustmentDebit or WalletTransactionType.OrderPaymentAdjustmentRefund
                or WalletTransactionType.EscrowCancellationRefund;
            var subOrder = type is WalletTransactionType.EscrowRelease or WalletTransactionType.PlatformFeeCredit
                or WalletTransactionType.PlatformSubsidyCredit;
            var snapshot = settlementAudit[e.Id.ToString()].FirstOrDefault();
            var payment = type is WalletTransactionType.PurchaseDebit or WalletTransactionType.DirectGatewayPayment;
            var kind = e.Type switch { Allocation => "OrderAllocation", SellerWithdrawal => "SellerWithdrawal", _ => type.ToString() };
            var total = payment ? e.Amount + e.Deposit : e.Amount;
            return new CashFlowEntry(e.Id, kind,
                e.OrderId ?? (order ? e.ReferenceId : null), e.SubOrderId ?? (subOrder ? e.ReferenceId : null),
                e.ReferenceId, total, e.Before, e.After, e.Seller, e.Fee, e.Shipping, e.Voucher, e.CreatedAt,
                payment ? 0m : ReadEscrow(snapshot?.OldValues),
                payment ? total : ReadEscrow(snapshot?.NewValues), e.Deposit, payment ? e.Amount : null);
        }).ToArray();

        var aggregates = await data
            .GroupBy(e => new
            {
                Year = e.CreatedAt.UtcDateTime.AddHours(7).Year,
                Month = request.Bucket == "year" ? 1 : e.CreatedAt.UtcDateTime.AddHours(7).Month,
                Day = request.Bucket == "day" ? e.CreatedAt.UtcDateTime.AddHours(7).Day : 1,
                e.Type
            })
            .Select(g => new { g.Key, Amount = g.Sum(e => e.Type == Allocation ? e.Shipping : e.Amount + e.Deposit), Voucher = g.Sum(e => e.Voucher) })
            .ToListAsync(ct);

        var groups = aggregates.ToLookup(e => StartOfPeriod(new DateTime(e.Key.Year, e.Key.Month, e.Key.Day), request.Bucket));
        var points = periods.Select(period =>
        {
            var values = groups[period].ToLookup(e => e.Key.Type, e => e.Amount);
            decimal Sum(WalletTransactionType type) => values[(int)type].Sum();
            var voucher = groups[period].Sum(e => e.Voucher);
            return new CashFlowPoint(period, new CashFlowAmounts(
                Sum(WalletTransactionType.PurchaseDebit) + Sum(WalletTransactionType.DirectGatewayPayment)
                    + Sum(WalletTransactionType.OrderPaymentAdjustmentDebit),
                Sum(WalletTransactionType.EscrowRelease) + Sum(WalletTransactionType.PlatformSubsidyCredit),
                Sum(WalletTransactionType.OrderPaymentAdjustmentRefund) + Sum(WalletTransactionType.EscrowCancellationRefund)
                    + Sum(WalletTransactionType.RefundCredit) + Sum(WalletTransactionType.RefundFundRefund)
                    + Sum(WalletTransactionType.AuctionDepositRefund),
                Sum(WalletTransactionType.PlatformFeeCredit), values[Allocation].Sum(), voucher, values[SellerWithdrawal].Sum()));
        }).ToArray();

        var totals = new CashFlowAmounts(
            points.Sum(p => p.Amounts.BuyerReceipts), points.Sum(p => p.Amounts.SellerCredits),
            points.Sum(p => p.Amounts.BuyerRefunds), points.Sum(p => p.Amounts.PlatformFees),
            points.Sum(p => p.Amounts.SimulatedShipping), points.Sum(p => p.Amounts.VoucherFunding),
            points.Sum(p => p.Amounts.SellerWithdrawals));
        var balance = await context.OrderEscrows.AsNoTracking()
            .SumAsync(e => (decimal?)e.RemainingAmount, ct) ?? 0m;
        balance += await deposits.SumAsync(e => (decimal?)e.RemainingAmount, ct) ?? 0m;
        var custodyBalance = balance + (await context.Wallets.AsNoTracking().SumAsync(w => (decimal?)w.Balance, ct) ?? 0m)
            + (await withdrawals.Where(w => w.Status == WithdrawalStatus.Approved || w.Status == WithdrawalStatus.Processing)
                .SumAsync(w => (decimal?)w.NetAmount, ct) ?? 0m);
        var platformBalance = await platformWallet.Select(w => (decimal?)w.Balance).FirstOrDefaultAsync(ct);
        var platformNetRevenueBalance = await transactions
            .Where(t => t.Type == WalletTransactionType.PlatformFeeCredit)
            .Select(t => (decimal?)t.Amount)
            .Concat(context.OrderSettlements.AsNoTracking().Select(s => (decimal?)-s.SubsidyAmount))
            .SumAsync(ct) ?? 0m;
        return new OrderCashFlowResult(balance, platformBalance, platformNetRevenueBalance, totals, points,
            new PagedData<CashFlowEntry>(entries, PaginationMetadata.Create(page, pageSize, count)), custodyBalance);
    }

    private static decimal? ReadEscrow(string? values)
    {
        if (string.IsNullOrEmpty(values)) return null;
        using var document = JsonDocument.Parse(values);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
        decimal? total = null;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if ((property.Name.Equals("OrderEscrowRemaining", StringComparison.OrdinalIgnoreCase) ||
                 property.Name.Equals("DepositEscrowRemaining", StringComparison.OrdinalIgnoreCase)) &&
                property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDecimal(out var amount))
            {
                total = (total ?? 0m) + amount;
            }
        }
        return total;
    }

    private static DateOnly StartOfPeriod(DateTime date, string bucket) => bucket switch
    {
        "day" => DateOnly.FromDateTime(date),
        "month" => new(date.Year, date.Month, 1),
        "quarter" => new(date.Year, (date.Month - 1) / 3 * 3 + 1, 1),
        _ => new(date.Year, 1, 1)
    };

    private static DateOnly NextPeriod(DateOnly date, string bucket) => bucket switch
    {
        "day" => date.AddDays(1),
        "month" => date.AddMonths(1),
        "quarter" => date.AddMonths(3),
        _ => date.AddYears(1)
    };

    private static BusinessRuleValidationException InvalidRange() =>
        new("VAL_INVALID_ARGUMENT", "Select a valid date range with at most 400 periods.", 400);
}
