namespace Auction.Application.Services.Auction;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using global::Auction.Application.Common;
using global::Auction.Application.Common.Models;
using global::Auction.Application.Interfaces;
using global::Auction.Domain.Entities;
using global::Auction.Domain.Enums;
using global::Auction.Domain.Exceptions;

public sealed partial class AuctionService
{
    public async Task<SellerAuctionWorkspaceDto> GetSellerWorkspaceAsync(
        Guid sellerId, Guid auctionId, CancellationToken ct)
    {
        await EnsureSellerWorkspaceOwnerAsync(sellerId, auctionId, ct);
        var pricing = await GetSellerAuctionPricingAsync(sellerId, auctionId, ct);
        var approvedAt = await _dbContext.AuctionStatusHistories.AsNoTracking()
            .Where(row => row.AuctionId == auctionId && !row.IsDeleted &&
                row.FromStatus == AuctionStatus.PendingApproval && row.ToStatus == AuctionStatus.Scheduled)
            .OrderByDescending(row => row.ChangedAt)
            .Select(row => (DateTimeOffset?)row.ChangedAt)
            .FirstOrDefaultAsync(ct);
        var offer = await _dbContext.AuctionWinnerOffers.AsNoTracking()
            .Where(row => row.AuctionId == auctionId && !row.IsDeleted)
            .OrderByDescending(row => row.OfferedAt)
            .Select(row => new SellerAuctionOfferDto(row.BidId, row.Status, row.Amount, row.OfferedAt,
                row.ExpiresAt, row.RespondedAt, row.ResponseReason))
            .FirstOrDefaultAsync(ct);
        var rejected = await _dbContext.AuctionStatusHistories.AsNoTracking().AnyAsync(row =>
            row.AuctionId == auctionId && !row.IsDeleted && row.FromStatus == AuctionStatus.PendingApproval
            && row.ToStatus == AuctionStatus.Cancelled && row.Reason != null && row.Reason.StartsWith("Rejected:"), ct);
        return new SellerAuctionWorkspaceDto(await GetByIdAsync(auctionId, ct), pricing.ReservePriceAmount, approvedAt, offer, rejected);
    }

    public async Task<PagedData<SellerAuctionBidDto>> ListSellerWorkspaceBidsAsync(
        Guid sellerId, Guid auctionId, Guid? bidderKey, bool oldestFirst, int page, int pageSize, CancellationToken ct)
    {
        await EnsureSellerWorkspaceOwnerAsync(sellerId, auctionId, ct);
        (page, pageSize) = PaginationConstants.Normalize(page, pageSize);
        var query = WorkspaceBids(auctionId);
        if (bidderKey is Guid bidKey)
        {
            var bidderId = await ResolveWorkspaceBidderAsync(query, bidKey, ct);
            query = query.Where(row => row.BidderId == bidderId);
        }

        var count = await query.CountAsync(ct);
        var ordered = oldestFirst
            ? query.OrderBy(row => row.PlacedAt).ThenBy(row => row.SequenceNo)
            : query.OrderByDescending(row => row.PlacedAt).ThenByDescending(row => row.SequenceNo);
        var rows = await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var names = await ResolveWorkspaceNamesAsync(rows.Select(row => row.BidderId).Distinct().ToArray(), ct);
        var items = rows.Select(row => new SellerAuctionBidDto(row.BidId, WorkspaceName(names, row.BidderId),
            row.Amount, row.PlacedAt, row.IsOutbid, row.IsWinning, row.IsInvalidated)).ToList();
        return new PagedData<SellerAuctionBidDto>(items, PaginationMetadata.Create(page, pageSize, count));
    }

    public async Task<PagedData<SellerAuctionParticipantDto>> ListSellerParticipantsAsync(
        Guid sellerId, Guid auctionId, Guid? bidderKey, int page, int pageSize, CancellationToken ct)
    {
        await EnsureSellerWorkspaceOwnerAsync(sellerId, auctionId, ct);
        (page, pageSize) = PaginationConstants.Normalize(page, Math.Min(pageSize, 20));
        var bids = WorkspaceBids(auctionId);
        var eligible = bids.Where(row => !row.IsInvalidated);
        var best = eligible.Where(row => !eligible.Any(other => other.BidderId == row.BidderId
            && (other.Amount > row.Amount || (other.Amount == row.Amount && other.SequenceNo < row.SequenceNo))));
        var ordered = best.OrderByDescending(row => row.Amount).ThenBy(row => row.SequenceNo);
        var query = (IQueryable<BidHistory>)ordered;
        var rankOffset = (page - 1) * pageSize;
        if (bidderKey is Guid bidKey)
        {
            var bidderId = await ResolveWorkspaceBidderAsync(bids, bidKey, ct);
            var bidderBest = await best.FirstOrDefaultAsync(row => row.BidderId == bidderId, ct);
            if (bidderBest is null)
                return new PagedData<SellerAuctionParticipantDto>([], PaginationMetadata.Create(page, pageSize, 0));
            rankOffset = await best.CountAsync(row => row.Amount > bidderBest.Amount ||
                (row.Amount == bidderBest.Amount && row.SequenceNo < bidderBest.SequenceNo), ct);
            query = ordered.Where(row => row.BidderId == bidderId).Skip((page - 1) * pageSize);
        }
        else
        {
            query = ordered.Skip(rankOffset);
        }

        var total = bidderKey.HasValue ? 1 : await best.CountAsync(ct);
        var rows = await query.Take(pageSize)
            .Select(row => new { row.BidId, row.BidderId, row.Amount, BidCount = eligible.Count(bid => bid.BidderId == row.BidderId) })
            .ToListAsync(ct);
        var ids = rows.Select(row => row.BidderId).ToArray();
        var names = await ResolveWorkspaceNamesAsync(ids, ct);
        var deposits = await _dbContext.AuctionDeposits.AsNoTracking()
            .Where(row => row.AuctionId == auctionId && !row.IsDeleted && ids.Contains(row.BidderId))
            .Select(row => new { row.BidderId, row.Amount, row.RatePercent, row.Status, row.CapturePurpose })
            .ToDictionaryAsync(row => row.BidderId, ct);

        var items = new List<SellerAuctionParticipantDto>(rows.Count);
        foreach (var batch in rows.Chunk(4))
        {
            var reputation = await Task.WhenAll(batch.Select(row => GetWorkspaceReputationAsync(row.BidderId, ct)));
            for (var index = 0; index < batch.Length; index++)
            {
                var row = batch[index];
                deposits.TryGetValue(row.BidderId, out var deposit);
                items.Add(new SellerAuctionParticipantDto(rankOffset + items.Count + 1, row.BidId, WorkspaceName(names, row.BidderId),
                    row.Amount, row.BidCount, reputation[index], deposit?.Amount, deposit?.RatePercent,
                    deposit?.Status, deposit?.CapturePurpose));
            }
        }

        return new PagedData<SellerAuctionParticipantDto>(items, PaginationMetadata.Create(page, pageSize, total));
    }

    private IQueryable<BidHistory> WorkspaceBids(Guid auctionId) =>
        _dbContext.BidHistories.AsNoTracking().Where(row => row.AuctionId == auctionId && !row.IsDeleted);

    private async Task EnsureSellerWorkspaceOwnerAsync(Guid sellerId, Guid auctionId, CancellationToken ct)
    {
        var owner = await _dbContext.Auctions.AsNoTracking().Where(row => row.Id == auctionId && !row.IsDeleted)
            .Select(row => (Guid?)row.SellerId).FirstOrDefaultAsync(ct);
        if (owner is null) throw NotFound(auctionId);
        if (owner != sellerId) throw new DomainException("FORBIDDEN", "Only the seller of the auction can access its workspace.", 403);
    }

    private static async Task<Guid> ResolveWorkspaceBidderAsync(IQueryable<BidHistory> bids, Guid bidKey, CancellationToken ct) =>
        await bids.Where(row => row.BidId == bidKey).Select(row => (Guid?)row.BidderId).FirstOrDefaultAsync(ct)
            ?? throw new DomainException("BID_NOT_FOUND", "The bid was not found in this auction.", 404);

    private async Task<IReadOnlyDictionary<Guid, UserPublicInfo>> ResolveWorkspaceNamesAsync(Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return new Dictionary<Guid, UserPublicInfo>();
        try
        {
            return await _users.GetPublicInfosAsync(ids, ct);
        }
        catch (DomainException ex) when (ex.StatusCode >= 500)
        {
            return new Dictionary<Guid, UserPublicInfo>();
        }
    }

    private static string WorkspaceName(IReadOnlyDictionary<Guid, UserPublicInfo> names, Guid id) =>
        names.TryGetValue(id, out var info) && !string.IsNullOrWhiteSpace(info.MaskedName)
            ? info.MaskedName : "Ẩn danh";

    private async Task<int?> GetWorkspaceReputationAsync(Guid bidderId, CancellationToken ct)
    {
        try
        {
            return (await _users.GetAuctionDepositProfileAsync(bidderId, cancellationToken: ct)).ReputationScore;
        }
        catch (DomainException ex) when (ex.StatusCode == 404 || ex.StatusCode >= 500)
        {
            return null;
        }
    }
}
