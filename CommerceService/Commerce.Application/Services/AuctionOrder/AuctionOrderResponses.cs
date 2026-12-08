namespace Commerce.Application.Services.AuctionOrder;

using System;
using System.Collections.Generic;

public sealed record AuctionSettlementResponse(
    Guid OrderId,
    string OrderNo,
    Guid AuctionId,
    Guid WinnerId,
    string Status,
    DateTimeOffset PaymentDeadlineAt
);

public sealed record AuctionOrderDetailResponse(
    Guid Id,
    string OrderNo,
    Guid AuctionId,
    Guid BuyerId,
    Guid SellerId,
    Guid? WinningBidId,
    Guid ProductId,
    Guid? SkuId,
    string ProductName,
    string? ImageUrl,
    string? SkuAttributes,
    decimal WinningAmount,
    decimal DepositAmount,
    decimal RemainingAmount,
    string OrderSource,
    string? ShippingAddress,
    string? ContactPhone,
    decimal? ShippingFeeAmount,
    decimal? TotalAmount,
    decimal SellerReceiveAmount,
    decimal PlatformFeeAmount,
    string Status,
    string PaymentMethod,
    Guid? WalletTransactionId,
    DateTimeOffset PaymentDeadlineAt,
    DateTimeOffset? SellerRespondDeadlineAt,
    DateTimeOffset? PaidAt,
    DateTimeOffset? SellerAcceptedAt,
    DateTimeOffset? ShippedAt,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CancelledAt,
    DateTimeOffset CreatedAt,
    string? CarrierCode = null,
    string? TrackingCode = null,
    string? LabelPrintUrl = null,
    DateTimeOffset? EstimatedDeliveryAt = null,
    AuctionOrderInvoiceResponse? Invoice = null
);

public sealed record AuctionOrderInvoiceResponse(string InvoiceNo, string Status, DateTimeOffset IssuedAt, decimal TotalAmount);

public sealed record AuctionOrderSummaryResponse(
    Guid Id,
    string OrderNo,
    Guid AuctionId,
    Guid BuyerId,
    Guid SellerId,
    string ProductName,
    string? ImageUrl,
    decimal WinningAmount,
    decimal? TotalAmount,
    string Status,
    DateTimeOffset PaymentDeadlineAt,
    DateTimeOffset CreatedAt,
    Guid? WinningBidId,
    string? OrderSource,
    decimal DepositAmount,
    decimal? ShippingFeeAmount,
    string? CarrierCode = null,
    string? TrackingCode = null,
    string? LabelPrintUrl = null,
    DateTimeOffset? PaidAt = null,
    DateTimeOffset? CancelledAt = null,
    bool PaymentFailed = false,
    string? CancellationReason = null
)
{
    public AuctionOrderSummaryResponse(
        Guid id,
        string orderNo,
        Guid auctionId,
        Guid buyerId,
        Guid sellerId,
        string productName,
        string? imageUrl,
        decimal winningAmount,
        decimal? totalAmount,
        string status,
        DateTimeOffset paymentDeadlineAt,
        DateTimeOffset createdAt)
        : this(id, orderNo, auctionId, buyerId, sellerId, productName, imageUrl, winningAmount, totalAmount, status, paymentDeadlineAt, createdAt, null, null, 0m, null, null, null, null)
    {
    }
}

public sealed record PayAuctionOrderResponse(
    Guid OrderId,
    string OrderNo,
    string Status,
    DateTimeOffset? PaidAt,
    DateTimeOffset? SellerRespondDeadlineAt,
    Guid? WalletTransactionId,
    string? PaymentUrl = null
);

public sealed record SellerRespondResponse(
    Guid OrderId,
    string OrderNo,
    string Status,
    string Action,
    DateTimeOffset RespondedAt,
    string? TrackingCode = null,
    decimal? RefundAmount = null
);

public sealed record ConfirmReceiptResponse(
    Guid OrderId,
    string OrderNo,
    string Status,
    DateTimeOffset CompletedAt
);

public sealed record PagedAuctionOrderSummary(
    IReadOnlyList<AuctionOrderSummaryResponse> Items,
    int PageIndex,
    int PageSize,
    int TotalCount,
    int TotalPages,
    bool HasPreviousPage,
    bool HasNextPage
);

/// <summary>The order data the "order paid" notification needs. Total includes shipping; it is not the winning amount.</summary>
public sealed record AuctionOrderNotificationSnapshot(
    Guid OrderId,
    string OrderNo,
    decimal TotalAmount,
    DateTimeOffset PaidAt,
    DateTimeOffset SellerRespondDeadlineAt,
    Guid BuyerId,
    Guid SellerId,
    string Status);

public sealed record CancelAuctionOrderResponse(
    Guid AuctionOrderId,
    string OrderNo,
    string Status,
    decimal RefundedAmount,
    DateTimeOffset CancelledAt
);

public sealed record RetryAuctionShipmentResponse(
    Guid AuctionOrderId,
    string OrderNo,
    string TrackingCode,
    string CarrierCode,
    string? LabelPrintUrl,
    DateTimeOffset RetriedAt
);

public sealed record AdminAuctionOrderSummary(
    Guid Id, Guid AuctionId, string OrderNo, string ProductName, string Status,
    string OrderSource, decimal WinningAmount, decimal DepositAmount, decimal? ShippingFeeAmount,
    decimal? TotalAmount, DateTimeOffset CreatedAt);
