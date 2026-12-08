namespace Commerce.Application.Services.Order;

using System;
using System.Collections.Generic;
using Commerce.Domain.ValueObjects;

public sealed record ShopQuoteItem(
    Guid CartItemId,
    Guid ProductId,
    Guid SkuId,
    string ProductName,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal);

public sealed record ShopOrderQuote(
    Guid SellerId,
    string ShopName,
    List<ShopQuoteItem> Items,
    decimal ItemsAmount,
    decimal ProductDiscountAmount,
    decimal ShopDiscountAmount,
    decimal SystemDiscountAmount,
    decimal DiscountAmount,
    decimal ShippingFeeAmount,
    decimal TotalAmount);

/// <summary>One voucher that was applied to a quote, with what it took off and for which shop (null for a platform-wide voucher spread over shops).</summary>
public sealed record AppliedVoucherDetail(string Code, string ScopeType, Guid? OwnerSellerId, decimal DiscountAmount);

/// <summary>A voucher the buyer asked for that was left out, with a stable reason code (NOT_FOUND, NOT_ACTIVE, NOT_STARTED, EXPIRED, MIN_ORDER_NOT_MET, USAGE_LIMIT_REACHED, USER_LIMIT_REACHED, SCOPE_MISMATCH, EVALUATION_FAILED).</summary>
public sealed record RejectedVoucherDetail(string Code, string ReasonCode);

public sealed record CheckoutQuoteResponse(
    Guid QuoteId,
    decimal GrandTotal,
    decimal WalletBalance,
    List<ShopOrderQuote> Shops,
    List<string> AppliedVouchers,
    List<string>? Warnings,
    DateTimeOffset ExpiredAt,
    List<AppliedVoucherDetail>? AppliedVoucherDetails = null,
    List<RejectedVoucherDetail>? RejectedVouchers = null);

public sealed record PriceDropDto(
    Guid SkuId,
    string ProductName,
    decimal OldPrice,
    decimal NewPrice,
    decimal SavedAmount);

public sealed record CreateOrderResponse(
    Guid OrderId,
    string OrderNo,
    decimal TotalAmount,
    string Status,
    DateTimeOffset PaymentDeadlineAt,
    string? PaymentUrl,
    List<Guid> SubOrderIds,
    DateTimeOffset CreatedAt,
    List<PriceDropDto>? AppliedPriceDrops = null);

public sealed record SubOrderItemResponse(
    Guid OrderItemId,
    Guid ProductId,
    Guid SkuId,
    string ProductName,
    string? SkuCode,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    decimal? UnitPriceAfterDiscount = null);

public sealed record SubOrderDetailResponse(
    Guid SubOrderId,
    string SubOrderNo,
    Guid OrderId,
    Guid BuyerId,
    Guid SellerId,
    string ShopName,
    string Status,
    string PaymentMethod,
    ShippingAddressSnapshot ShippingAddress,
    string ContactPhone,
    decimal ItemsAmount,
    decimal ProductDiscountAmount,
    decimal ShopDiscountAmount,
    decimal SystemDiscountAmount,
    decimal DiscountAmount,
    decimal ShippingFeeAmount,
    decimal TotalAmount,
    DateTimeOffset CreatedAt,
    List<SubOrderItemResponse> Items,
    string? CarrierCode = null,
    string? TrackingCode = null,
    bool ShipmentPendingCreation = false,
    string? LabelPrintUrl = null,
    DateTimeOffset? SellerAcceptedAt = null,
    DateTimeOffset? ShippedAt = null,
    DateTimeOffset? DeliveredAt = null,
    List<AppliedVoucherDetail>? AppliedVouchers = null,
    decimal SellerReceiveAmount = 0m,
    decimal PlatformFeeAmount = 0m,
    decimal? PlatformFeePercent = null);

public sealed record SubOrderShipmentInfo(
    Guid SubOrderId,
    string SubOrderNo,
    Guid SellerId,
    string ShopName,
    string Status,
    string? CarrierCode,
    string? TrackingCode,
    DateTimeOffset? ShippedAt,
    DateTimeOffset? DeliveredAt,
    string? LabelPrintUrl = null,
    List<SubOrderItemResponse>? Items = null);

public sealed record SellerAcceptOrderResponse(
    Guid SubOrderId,
    string SubOrderNo,
    string Status,
    DateTimeOffset AcceptedAt,
    string? TrackingCode,
    string? CarrierCode,
    string? LabelPrintUrl);

public sealed record SellerRejectOrderResponse(
    Guid SubOrderId,
    string SubOrderNo,
    string Status,
    string CancellationReason,
    DateTimeOffset RejectedAt);

public sealed record RetryShipmentResponse(
    Guid SubOrderId,
    string SubOrderNo,
    string TrackingCode,
    string CarrierCode,
    string LabelPrintUrl,
    DateTimeOffset CreatedAt);

public sealed record TimelineEventDto(
    string Status,
    string Title,
    string Description,
    DateTimeOffset OccurredAt,
    string? Location = null);

public sealed record ShipmentTimelineResponse(
    Guid SubOrderId,
    string SubOrderNo,
    Guid OrderId,
    string? CarrierCode,
    string? CarrierName,
    string? TrackingCode,
    string? LabelPrintUrl,
    string CurrentStatus,
    DateTimeOffset? EstimatedDeliveryAt,
    Commerce.Domain.ValueObjects.ShippingAddressSnapshot ShippingAddress,
    List<TimelineEventDto> Timeline,
    List<SubOrderItemResponse>? Items = null);

public sealed record ShipmentTrackingResponse(
    Guid OrderId,
    string OrderNo,
    List<SubOrderShipmentInfo> Shipments);

public sealed record OrderSummaryResponse(
    Guid OrderId,
    string OrderNo,
    decimal TotalAmount,
    string Status,
    DateTimeOffset PaymentDeadlineAt,
    int SubOrderCount,
    DateTimeOffset CreatedAt);

public sealed record OrderResponse(
    Guid Id,
    string OrderNo,
    Guid BuyerId,
    string Status,
    decimal TotalAmount,
    DateTimeOffset PaymentDeadlineAt,
    DateTimeOffset CreatedAt,
    List<SubOrderDetailResponse> SubOrders,
    List<AppliedVoucherDetail>? AppliedVouchers = null,
    decimal TotalItemsAmount = 0m,
    decimal TotalShippingFeeAmount = 0m,
    decimal TotalDiscountAmount = 0m);

public sealed record SubOrderSummaryResponse(
    Guid SubOrderId,
    string SubOrderNo,
    Guid OrderId,
    Guid BuyerId,
    Guid SellerId,
    string Status,
    string PaymentMethod,
    decimal ItemsAmount,
    decimal ShippingFeeAmount,
    decimal TotalAmount,
    decimal SellerReceiveAmount,
    int ItemCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SellerAcceptedAt,
    DateTimeOffset? ShippedAt,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CancelledAt,
    string? CarrierCode = null,
    string? TrackingCode = null,
    string? LabelPrintUrl = null,
    bool ShipmentPendingCreation = false,
    List<SubOrderItemResponse>? Items = null,
    decimal PlatformFeeAmount = 0m,
    decimal? PlatformFeePercent = null,
    bool IsEscrowSettled = false,
    decimal SystemDiscountAmount = 0m,
    string? ShopName = null
);

public sealed record AdminSubOrderRevenueSummaryResponse(
    int TotalSubOrders,
    int CompletedSubOrders,
    int SettledSubOrders,
    int PendingSettlementSubOrders,
    decimal TotalItemsAmount,
    decimal TotalShippingFeeAmount,
    decimal TotalSellerReceiveAmount,
    decimal TotalPlatformFeeAmount,
    decimal TotalSystemDiscountAmount,
    decimal NetPlatformRevenueAmount,
    decimal SettledSellerWalletAmount,
    int PlatformVoucherBuyerCount,
    int PlatformVoucherUseCount,
    decimal PlatformVoucherDiscountAmount
);

public sealed record ConfirmReceiptResponse(
    Guid SubOrderId,
    string Status,
    DateTimeOffset CompletedAt,
    bool EscrowSettled,
    decimal AmountSettled
);

public sealed record OrderCompleteResponse(
    Guid OrderId,
    string OrderNo,
    string Status,
    DateTimeOffset CompletedAt,
    int CompletedSubOrderCount,
    List<Guid> CompletedSubOrderIds
);

public sealed record CancelSubOrderResponse(
    Guid SubOrderId,
    string Status,
    DateTimeOffset CancelledAt,
    decimal RefundAmount,
    bool InventoryReleased,
    bool CarrierShipmentCancelled,
    string? RefundStatus = null,
    Guid? RefundTransactionId = null
);

public sealed record RepayOrderResponse(
    Guid OrderId,
    string Status,
    decimal TotalAmount,
    DateTimeOffset PaidAt,
    Guid? WalletTransactionId,
    string? PaymentUrl = null
);

public sealed record OrderRefundResponse(
    Guid Id,
    Guid? OrderId,
    Guid? SubOrderId,
    decimal Amount,
    string RefundType,
    string Status,
    string ReasonCode,
    string? ReasonNote,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt
);

public sealed record SubOrderFinancialBreakdownResponse(
    Guid SubOrderId,
    string SubOrderNo,
    Guid SellerId,
    Guid BuyerId,
    decimal TotalAmount,
    decimal ItemsAmount,
    decimal ProductDiscountAmount,
    decimal ShopDiscountAmount,
    decimal SystemDiscountAmount,
    decimal ShippingFeeAmount,
    decimal PlatformFeeAmount,
    decimal SellerReceiveAmount,
    bool IsEscrowSettled,
    string Status,
    string PaymentMethod,
    DateTimeOffset? CompletedAt,
    decimal? PlatformFeePercent = null
);

public sealed record ChangeShippingAddressResponse(
    Guid TargetId,
    string TargetType,
    string NewAddressText,
    decimal OldShippingFee,
    decimal NewShippingFee,
    decimal TotalAmount,
    DateTimeOffset UpdatedAt
);

/// <summary>Outcome of a dispute refund. Status is Refunded, AlreadyRefunded, ManualProcessingRequired or Failed (nothing moved, safe to retry).</summary>
public sealed record SubOrderDisputeRefundResponse(
    string Status,
    decimal Amount,
    Guid? RefundId,
    string? Message);

public sealed record RefundDetailResponse(
    Guid Id,
    Guid SubOrderId,
    string SubOrderNo,
    Guid BuyerId,
    Guid SellerId,
    decimal Amount,
    string Reason,
    string Status,
    string? SellerNote,
    string? RejectReason,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt
);

public sealed record DisputeRefundResponse(
    Guid SubOrderId,
    Guid RefundId,
    decimal Amount,
    string Status,
    DateTimeOffset CompletedAt
);
