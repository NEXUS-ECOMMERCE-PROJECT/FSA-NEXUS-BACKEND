namespace Wallet.Application.Features.AdminWallets.Queries.GetPlatformRevenue;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Wallet.Application.Common;
using Wallet.Application.Common.Models;
using Wallet.Application.Interfaces;
using Wallet.Domain.Entities;
using Wallet.Domain.Enums;

internal sealed class GetPlatformRevenueQueryHandler
    : IRequestHandler<GetPlatformRevenueQuery, PlatformRevenueResponse>
{
    private readonly IWalletDbContext _context;

    public GetPlatformRevenueQueryHandler(IWalletDbContext context)
    {
        _context = context;
    }

    public async Task<PlatformRevenueResponse> Handle(
        GetPlatformRevenueQuery request,
        CancellationToken cancellationToken)
    {
        var (page, pageSize) = PaginationConstants.Normalize(request.Page, request.PageSize);

        var systemWallet = await _context.Wallets
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.UserId == PlatformRevenueAccount.UserId, cancellationToken);

        if (systemWallet is null)
        {
            return new PlatformRevenueResponse(
                null,
                PlatformRevenueAccount.UserId,
                0m,
                0m,
                0m,
                0,
                new PagedData<PlatformRevenueTransactionItem>(
                    Array.Empty<PlatformRevenueTransactionItem>(),
                    PaginationMetadata.Create(page, pageSize, 0)));
        }

        var baseQuery = _context.WalletTransactions
            .AsNoTracking()
            .Where(t => t.WalletId == systemWallet.Id
                && t.Type == WalletTransactionType.PlatformFeeCredit
                && t.Status == TransactionStatus.Success);

        var allTimeCredited = await baseQuery
            .SumAsync(t => (decimal?)t.Amount, cancellationToken) ?? 0m;

        var filteredQuery = baseQuery;
        if (request.SubOrderId.HasValue && request.SubOrderId.Value != Guid.Empty)
        {
            filteredQuery = filteredQuery.Where(t => t.ReferenceId == request.SubOrderId.Value);
        }

        if (request.FromDate.HasValue)
        {
            var fromDate = request.FromDate.Value.ToUniversalTime();
            filteredQuery = filteredQuery.Where(t => t.CreatedAt >= fromDate);
        }

        if (request.ToDate.HasValue)
        {
            var toDate = request.ToDate.Value.ToUniversalTime();
            filteredQuery = filteredQuery.Where(t => t.CreatedAt <= toDate);
        }

        var totalCount = await filteredQuery.CountAsync(cancellationToken);
        var filteredCredited = await filteredQuery
            .SumAsync(t => (decimal?)t.Amount, cancellationToken) ?? 0m;

        var items = await filteredQuery
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(t => new PlatformRevenueTransactionItem(
                t.Id,
                t.ReferenceId,
                t.Amount,
                t.BalanceBefore,
                t.BalanceAfter,
                t.Status.ToString(),
                t.Note,
                t.CreatedAt))
            .ToListAsync(cancellationToken);

        return new PlatformRevenueResponse(
            systemWallet.Id,
            PlatformRevenueAccount.UserId,
            systemWallet.Balance,
            allTimeCredited,
            filteredCredited,
            totalCount,
            new PagedData<PlatformRevenueTransactionItem>(
                items,
                PaginationMetadata.Create(page, pageSize, totalCount)));
    }
}
