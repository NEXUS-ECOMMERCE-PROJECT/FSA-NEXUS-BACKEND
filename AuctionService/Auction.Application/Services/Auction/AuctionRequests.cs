namespace Auction.Application.Services.Auction;

using System;
using System.Collections.Generic;
using global::Auction.Domain.Enums;

// The start price and the schedule are always chosen by the seller. Fields are nullable so that a missing value
// is reported with a clear message. The one exception is BidStepAmount when creating or recreating an auction:
// left empty, it becomes the default percent of the start price (see DEFAULT_AUCTION_POLICY).

/// <summary>SkuId là mã biến thể (variant) của Catalog. ProductId không nhận từ client, được lấy từ Catalog theo SkuId.</summary>
public sealed record CreateAuctionRequest(
    Guid? SkuId,
    decimal? StartPriceAmount,
    decimal? BidStepAmount,
    DateTimeOffset? ScheduledStartAt,
    DateTimeOffset? ScheduledEndAt,
    decimal? ReservePriceAmount = null,
    decimal? BuyNowPriceAmount = null);

public sealed record UpdateAuctionRequest(
    decimal? StartPriceAmount,
    decimal? BidStepAmount,
    DateTimeOffset? ScheduledStartAt,
    DateTimeOffset? ScheduledEndAt,
    decimal? ReservePriceAmount = null,
    decimal? BuyNowPriceAmount = null,
    int? MinReputationToBid = null);

public sealed record CancelAuctionRequest(string? Reason);

/// <summary>Dữ liệu admin gửi khi huỷ cưỡng chế một phiên. Lý do là bắt buộc.</summary>
public sealed record ForceCancelAuctionRequest(string? Reason);

/// <summary>Dữ liệu admin/staff gửi khi từ chối duyệt một phiên đấu giá đang chờ duyệt. Lý do là bắt buộc.</summary>
public sealed record RejectAuctionRequest(string? Reason);

public sealed record RecreateAuctionRequest(
    decimal? StartPriceAmount,
    decimal? BidStepAmount,
    DateTimeOffset? ScheduledStartAt,
    DateTimeOffset? ScheduledEndAt,
    decimal? ReservePriceAmount = null,
    decimal? BuyNowPriceAmount = null);

public sealed record RejectBelowReserveRequest(string? Reason = null);

/// <summary>Trạng thái kết quả thanh toán do Commerce gửi về AuctionService.</summary>
public enum SettlementPaymentStatus
{
    /// <summary>Thanh toán đã thành công.</summary>
    Paid = 0,
    /// <summary>Thanh toán thất bại.</summary>
    Failed = 1,
    /// <summary>Thanh toán đã hết hạn.</summary>
    Expired = 2,
    /// <summary>Thanh toán đã bị huỷ.</summary>
    Cancelled = 3,
    /// <summary>Seller đã chấp nhận đơn sau khi Buyer thanh toán. Auction chốt bán sản phẩm ở Catalog.</summary>
    SellerAccepted = 4,
    /// <summary>Seller từ chối đơn (Commerce đã hoàn tiền Buyer). Phiên chuyển Failed và nhả sản phẩm.</summary>
    SellerRejected = 5,
    /// <summary>Seller không duyệt đơn trong hạn (Commerce đã hoàn tiền Buyer). Xử lý giống SellerRejected.</summary>
    SellerExpired = 6,
    /// <summary>Buyer không thanh toán trước hạn. Xử lý giống Expired.</summary>
    PaymentTimedOut = 7
}

/// <summary>Dữ liệu Commerce gửi để cập nhật kết quả thanh toán của phiên đấu giá.</summary>
public sealed record SettlementPaymentStatusRequest(
    Guid? OrderId,
    Guid? WinnerId,
    SettlementPaymentStatus? Status,
    decimal? Amount,
    DateTimeOffset? PaidAt,
    string? EventId,
    string? OrderSource = null,
    DateTimeOffset? OccurredAt = null,
    string? OrderNo = null,
    decimal? TotalAmount = null,
    DateTimeOffset? SellerRespondDeadlineAt = null);

/// <summary>Dữ liệu người về nhì gửi khi chấp nhận lời mời mua lại (API 07). AcceptedPrice bắt buộc phải khớp giá mời.</summary>
public sealed record AcceptSecondChanceRequest(decimal? AcceptedPrice);

/// <summary>Dữ liệu bidder gửi khi từ chối lời mời trở thành người thắng. Lý do là tuỳ chọn.</summary>
public sealed record DeclineWinnerOfferRequest(string? Reason);

public sealed record AuctionListFilter(
    string? Status = null,
    string? Keyword = null,
    Guid? SellerId = null,
    Guid? ProductId = null,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    int? EndingWithinMinutes = null,
    string? SortBy = null,
    IReadOnlyList<Guid>? CategoryIds = null);

public sealed record InvalidateBidRequest(string? Reason = null);

public sealed record WatchAuctionRequest(bool NotifyOnNewBid = true);

public sealed record CreateAuctionReportRequest(AuctionReportReason? Reason, string? Description);

public sealed record DismissAuctionReportsRequest(string? Note = null);

/// <summary>Admin-only request (test environments only, see AdminTimeControls:Enabled) to adjust auction start/end schedule for testing.</summary>
public sealed record AdminUpdateAuctionScheduleRequest(
    int? RemainingSeconds = null,
    DateTimeOffset? ScheduledStartAt = null,
    DateTimeOffset? ScheduledEndAt = null,
    string? Reason = null);

/// <summary>Admin-only request (test environments only, see AdminTimeControls:Enabled) to fast-forward or adjust post-auction deadlines (12h reserve approval, 24h payment, second-chance offer) for testing.</summary>
public sealed record AdminUpdateSettlementDeadlinesRequest(
    int? SellerApprovalRemainingSeconds = null,
    int? PaymentRemainingSeconds = null,
    int? WinnerOfferRemainingSeconds = null,
    DateTimeOffset? SellerApprovalDeadlineAt = null,
    DateTimeOffset? PaymentDeadlineAt = null,
    DateTimeOffset? WinnerOfferExpiresAt = null,
    string? Reason = null);