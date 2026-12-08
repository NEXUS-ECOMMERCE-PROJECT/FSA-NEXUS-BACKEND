namespace Auction.Application.Services.Auction;

using System;
using global::Auction.Domain.Enums;

public sealed record SellerAuctionWorkspaceDto(
    AuctionDetailDto Detail, decimal? ReservePriceAmount, DateTimeOffset? ApprovedAt,
    SellerAuctionOfferDto? SecondChance, bool Rejected);

public sealed record SellerAuctionOfferDto(
    Guid BidKey, AuctionWinnerOfferStatus Status, decimal Amount,
    DateTimeOffset OfferedAt, DateTimeOffset ExpiresAt, DateTimeOffset? RespondedAt, string? ResponseReason);

public sealed record SellerAuctionBidDto(
    Guid BidKey, string DisplayName, decimal Amount, DateTimeOffset PlacedAt,
    bool IsOutbid, bool IsWinning, bool IsInvalidated);

public sealed record SellerAuctionParticipantDto(
    int Rank, Guid BidKey, string DisplayName, decimal HighestAmount, int BidCount,
    int? Reputation, decimal? DepositAmount, decimal? DepositRate,
    DepositStatus? DepositStatus, string? DepositPurpose);
