namespace Commerce.Api.Workers;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Commerce.Application.Services.AuctionOrder;
using Commerce.Application.Interfaces;
using Commerce.Application.Services.Order;
using Commerce.Application.Services.Order.NotificationNotices;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;

public sealed class PaymentTimeoutWorker : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<PaymentTimeoutWorker> _logger;
    private readonly TimeSpan _checkInterval = TimeSpan.FromMinutes(1);
    private int _stripeAuctionScanOffset;

    public PaymentTimeoutWorker(
        IServiceProvider serviceProvider,
        ILogger<PaymentTimeoutWorker> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("[PaymentTimeoutWorker] Background service started. Interval: {Interval}", _checkInterval);

        using var timer = new PeriodicTimer(_checkInterval);

        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await ProcessExpiredOrdersAsync(includeDeliveredAutoComplete: false, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "[PaymentTimeoutWorker] Unhandled error during expired orders processing cycle.");
            }
        }

        _logger.LogInformation("[PaymentTimeoutWorker] Background service is stopping.");
    }

    internal Task ProcessExpiredOrdersAsync(CancellationToken ct) =>
        ProcessExpiredOrdersAsync(includeDeliveredAutoComplete: true, ct);

    private async Task ProcessExpiredOrdersAsync(bool includeDeliveredAutoComplete, CancellationToken ct)
    {
        using var scope = _serviceProvider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ICommerceDbContext>();
        var fulfillmentClient = scope.ServiceProvider.GetRequiredService<IFulfillmentClient>();
        var auctionClient = scope.ServiceProvider.GetService<IAuctionClient>();
        var walletClient = scope.ServiceProvider.GetService<IWalletClient>();
        var settlementService = scope.ServiceProvider.GetService<ISettlementService>();
        var userClient = scope.ServiceProvider.GetService<IUserClient>();
        var catalogClient = scope.ServiceProvider.GetService<ICatalogClient>();
        var configuration = scope.ServiceProvider.GetService<Microsoft.Extensions.Configuration.IConfiguration>();
        var voucherLifecycleService = scope.ServiceProvider.GetService<Commerce.Application.Services.Discount.IVoucherLifecycleService>();
        var notificationSettings = scope.ServiceProvider.GetService<INotificationSettings>();

        var now = DateTimeOffset.UtcNow;

        // Reputation penalties owed by buyers who refused a delivery are retried here until User confirms them. A failure of this step
        // must never stop the payment timeouts below.
        var refusalPenalties = scope.ServiceProvider.GetService<Commerce.Application.Services.Delivery.BuyerRefusalPenaltyService>();
        if (refusalPenalties != null)
        {
            try
            {
                await refusalPenalties.RetryPendingAsync(50, ct);
                await refusalPenalties.RetryRevocationsAsync(50, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "[PaymentTimeoutWorker] Retrying the pending buyer-refusal penalties failed.");
            }
        }

        // Refunds from the refund fund that were approved but not yet confirmed by the Wallet are repeated here.
        var refundFund = scope.ServiceProvider.GetService<Commerce.Application.Services.RefundFund.RefundFundService>();
        if (refundFund != null)
        {
            try
            {
                await refundFund.RetryPendingAsync(50, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "[PaymentTimeoutWorker] Retrying the pending refund fund cases failed.");
            }
        }

        var expiredOrders = await dbContext.Orders
            .Include(o => o.SubOrders)
            .Where(o => o.Status == OrderStatus.PendingPayment
                && o.PaymentDeadlineAt < now
                && !o.SubOrders.Any(so => so.PaymentMethod == PaymentMethod.Cod))
            .OrderBy(o => o.PaymentDeadlineAt)
            .Take(50)
            .ToListAsync(ct);

        if (expiredOrders.Count > 0)
        {
            var ordersToCancel = new List<Commerce.Domain.Entities.Order>();
            foreach (var order in expiredOrders)
            {
                if (order.SubOrders.Any(so => so.PaymentMethod == PaymentMethod.Stripe) && walletClient != null)
                {
                    var directStatus = await walletClient.GetDirectPaymentStatusAsync(order.Id, order.BuyerId, ct);
                    if (directStatus is { Found: true, IsPaid: true })
                    {
                        order.Status = OrderStatus.Paid;
                        order.PaymentAttemptCount++;
                        order.UpdatedAt = now;
                        if (!string.IsNullOrWhiteSpace(directStatus.TransactionId) &&
                            Guid.TryParse(directStatus.TransactionId, out var parsedDirectTxId))
                        {
                            order.WalletTransactionId = parsedDirectTxId;
                        }

                        foreach (var so in order.SubOrders.Where(s => s.Status != SubOrderStatus.Cancelled))
                        {
                            var prev = so.Status;
                            so.Status = SubOrderStatus.Paid;
                            so.PaidAt = now;
                            so.SellerRespondDeadlineAt = now.Add(OrderPaidNotices.SellerAnswerWindow);
                            so.UpdatedAt = now;
                            if (order.WalletTransactionId.HasValue)
                            {
                                so.WalletTransactionId = order.WalletTransactionId;
                            }

                            OrderPaidNotices.Enqueue(dbContext, notificationSettings, so);
                            dbContext.OrderStatusHistories.Add(new OrderStatusHistory
                            {
                                Id = Guid.NewGuid(),
                                SubOrderId = so.Id,
                                FromStatus = prev,
                                ToStatus = SubOrderStatus.Paid,
                                ActorRole = OrderActorRole.Buyer,
                                Reason = "[Paid] Stripe payment confirmed during timeout reconciliation.",
                                CreatedAt = now
                            });
                        }

                        await dbContext.SaveChangesAsync(ct);

                        if (voucherLifecycleService != null)
                        {
                            try
                            {
                                await voucherLifecycleService.CommitOrderVouchersAsync(order.Id, ct);
                            }
                            catch (Exception cvEx)
                            {
                                _logger.LogWarning(cvEx, "[PaymentTimeoutWorker] Failed to commit vouchers for reconciled Stripe Order '{OrderId}'.", order.Id);
                            }
                        }

                        try
                        {
                            await fulfillmentClient.CommitStockAsync(order.Id, ct);
                        }
                        catch (Exception stockEx)
                        {
                            _logger.LogError(stockEx, "[PaymentTimeoutWorker] Failed to commit stock for reconciled Stripe Order '{OrderId}'.", order.Id);
                        }

                        continue;
                    }

                    try
                    {
                        await walletClient.ExpireDirectPaymentAsync(order.Id, ct);
                    }
                    catch (Exception expireEx)
                    {
                        _logger.LogWarning(expireEx, "[PaymentTimeoutWorker] Failed to expire Stripe direct payment for Order '{OrderId}'.", order.Id);
                    }
                }

                ordersToCancel.Add(order);
            }

            if (ordersToCancel.Count > 0)
            {
                _logger.LogInformation("[PaymentTimeoutWorker] Found {Count} expired pending-payment orders to cancel.", ordersToCancel.Count);
                var orderIds = ordersToCancel.Select(o => o.Id).ToList();

                bool stockReleased = false;
                try
                {
                    var releaseResult = await fulfillmentClient.BatchReleaseStockAsync(orderIds, ct);
                    stockReleased = releaseResult.IsSuccess;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[PaymentTimeoutWorker] Outbound stock release failed for {Count} expired orders; setting InventoryReleased = false.", orderIds.Count);
                }

                try
                {
                    // 1. Cập nhật trạng thái Order và SubOrder trong bộ nhớ
                    foreach (var order in ordersToCancel)
                    {
                        order.Status = OrderStatus.Cancelled;
                        OrderPaymentTimeoutNotices.Enqueue(dbContext, notificationSettings, order);

                        foreach (var so in order.SubOrders)
                        {
                            // A sub-order that was already cancelled (for example a COD sub-order the buyer or seller cancelled while the parent
                            // order stayed pending) already has its cancellation record. Adding a second one violates the unique index and used to
                            // make the whole batch fail, so one such order stopped every payment timeout.
                            if (so.Status == SubOrderStatus.Cancelled) continue;

                            so.Status = SubOrderStatus.Cancelled;
                            so.CancelledAt = now;

                            dbContext.OrderCancellations.Add(new OrderCancellation
                            {
                                Id = Guid.NewGuid(),
                                SubOrderId = so.Id,
                                CancelledBy = null,
                                ActorRole = OrderActorRole.System,
                                ReasonCode = CancellationReasonCode.PaymentTimeout,
                                ReasonNote = "Payment timeout expired after deadline.",
                                WasPaid = false,
                                InventoryReleased = stockReleased
                            });
                        }
                    }

                    // 2. Batch giải phóng voucher đã giữ chỗ cho tất cả các đơn trong đợt quét
                    var usages = await dbContext.DiscountCodeUsages
                        .Where(u => u.OrderId.HasValue && orderIds.Contains(u.OrderId.Value) && u.Status == DiscountUsageStatus.Reserved)
                        .ToListAsync(ct);

                    if (usages.Count > 0)
                    {
                        var discountCodeIds = usages.Select(u => u.DiscountCodeId).Distinct().ToList();
                        var discountCodes = await dbContext.DiscountCodes
                            .Where(d => discountCodeIds.Contains(d.Id))
                            .ToDictionaryAsync(d => d.Id, ct);

                        foreach (var usage in usages)
                        {
                            usage.Status = DiscountUsageStatus.Released;
                            usage.ReleasedAt = now;

                            if (discountCodes.TryGetValue(usage.DiscountCodeId, out var code))
                            {
                                code.ReservedCount = Math.Max(0, code.ReservedCount - 1);
                            }
                        }
                    }

                    // 3. Batch commit toàn bộ thay đổi database bằng 1 lần SaveChangesAsync duy nhất
                    await dbContext.SaveChangesAsync(ct);
                    _logger.LogInformation("[PaymentTimeoutWorker] Successfully processed cancellations for {Count} expired orders (InventoryReleased: {InventoryReleased}).", ordersToCancel.Count, stockReleased);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[PaymentTimeoutWorker] Error during batch cancellation of expired orders.");
                }
            }
        }

        // Reconcile successful Stripe payments even when the buyer closes the checkout tab.
        const int reconciliationBatchSize = 50;
        var pendingStripeAuctionOrders = await dbContext.AuctionOrders.AsNoTracking()
            .Where(order => order.Status == SubOrderStatus.PendingPayment &&
                order.PaymentMethod == PaymentMethod.Stripe && order.PaymentDeadlineAt >= now)
            .OrderBy(order => order.Id)
            .Skip(_stripeAuctionScanOffset).Take(reconciliationBatchSize)
            .Select(order => new { order.Id, order.BuyerId })
            .ToListAsync(ct);
        _stripeAuctionScanOffset = pendingStripeAuctionOrders.Count == reconciliationBatchSize
            ? _stripeAuctionScanOffset + reconciliationBatchSize
            : 0;

        foreach (var pendingOrder in pendingStripeAuctionOrders)
        {
            try
            {
                using var reconciliationScope = _serviceProvider.CreateScope();
                var auctionOrders = reconciliationScope.ServiceProvider.GetService<IAuctionOrderService>();
                if (auctionOrders is not null)
                    await auctionOrders.GetOrderDetailAsync(pendingOrder.Id, pendingOrder.BuyerId, cancellationToken: ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "[PaymentTimeoutWorker] Could not reconcile Stripe for auction order '{OrderId}'.", pendingOrder.Id);
            }
        }

        // 2. Quét đơn đấu giá quá hạn thanh toán 24 giờ
        var expiredAuctionOrders = await dbContext.AuctionOrders
            .Where(a => a.Status == SubOrderStatus.PendingPayment && a.PaymentDeadlineAt < now)
            .OrderBy(a => a.PaymentDeadlineAt)
            .Take(50)
            .ToListAsync(ct);

        if (expiredAuctionOrders.Count > 0)
        {
            try
            {
                var callbacks = new System.Collections.Generic.Dictionary<Guid, OrderStatusHistory>();
                foreach (var auctionOrder in expiredAuctionOrders)
                {
                    if (auctionOrder.PaymentMethod == PaymentMethod.Stripe)
                    {
                        var auctionOrders = scope.ServiceProvider.GetService<IAuctionOrderService>();
                        if (auctionOrders is null || walletClient is null)
                            continue;

                        var detail = await auctionOrders.GetOrderDetailAsync(auctionOrder.Id, auctionOrder.BuyerId, cancellationToken: ct);
                        if (detail.Status != nameof(SubOrderStatus.PendingPayment))
                            continue;

                        var stripe = await walletClient.GetDirectPaymentStatusAsync(auctionOrder.Id, auctionOrder.BuyerId, ct);
                        if (stripe is null || stripe.IsPaid ||
                            (!stripe.Found && auctionOrder.UpdatedAt > now.AddMinutes(-2)) ||
                            (stripe.Found && !await walletClient.ExpireDirectPaymentAsync(auctionOrder.Id, ct)))
                            continue;
                    }

                    auctionOrder.RowVersion++;
                    auctionOrder.Status = SubOrderStatus.Cancelled;
                    auctionOrder.CancelledAt = now;

                    dbContext.OrderCancellations.Add(new OrderCancellation
                    {
                        Id = Guid.NewGuid(),
                        AuctionOrderId = auctionOrder.Id,
                        SubOrderId = null,
                        CancelledBy = null,
                        ActorRole = OrderActorRole.System,
                        ReasonCode = CancellationReasonCode.PaymentTimeout,
                        ReasonNote = "Auction payment deadline expired after 24 hours.",
                        WasPaid = false,
                        InventoryReleased = true
                    });

                    var history = new OrderStatusHistory
                    {
                        Id = Guid.NewGuid(),
                        AuctionOrderId = auctionOrder.Id,
                        FromStatus = SubOrderStatus.PendingPayment,
                        ToStatus = SubOrderStatus.Cancelled,
                        ActorRole = OrderActorRole.System,
                        Reason = "Auction payment deadline expired after 24 hours.",
                        AuctionCallbackStatus = "PaymentTimedOut"
                    };
                    dbContext.OrderStatusHistories.Add(history);
                    callbacks[auctionOrder.Id] = history;
                }

                await dbContext.SaveChangesAsync(ct);
                _logger.LogInformation("[PaymentTimeoutWorker] Auto-cancelled {Count} expired AuctionOrders in batch.", callbacks.Count);

                if (auctionClient != null)
                {
                    foreach (var auctionOrder in expiredAuctionOrders.Where(order => callbacks.ContainsKey(order.Id)))
                    {
                        try
                        {
                            if (await auctionClient.NotifyPaymentStatusAsync(
                                auctionOrder.AuctionId,
                                new AuctionPaymentStatusCallbackRequest(
                                    OrderId: auctionOrder.Id,
                                    WinnerId: auctionOrder.BuyerId,
                                    Status: "PaymentTimedOut",
                                    EventId: callbacks[auctionOrder.Id].Id,
                                    OrderSource: auctionOrder.OrderSource.ToWireValue(),
                                    OccurredAt: now
                                ),
                                ct))
                            {
                                callbacks[auctionOrder.Id].AuctionCallbackSentAt = DateTimeOffset.UtcNow;
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "[PaymentTimeoutWorker] Failed to dispatch PaymentTimedOut callback for AuctionOrder '{OrderId}'.", auctionOrder.Id);
                        }
                    }
                    await dbContext.SaveChangesAsync(ct);
                }

                // Lưu ý: Không tự gọi UserService trừ điểm uy tín Buyer tại đây.
                // Auction Service sẽ chủ động gọi API 20 (auction-violations) để tăng ViolationStreak và trừ uy tín Buyer khi nhận callback PaymentTimedOut.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[PaymentTimeoutWorker] Failed to cancel expired AuctionOrders batch.");
            }
        }

        // 3. Quét đơn đấu giá đã thanh toán nhưng Seller không duyệt sau 24 giờ
        var expiredSellerOrders = await dbContext.AuctionOrders
            .Where(a => a.Status == SubOrderStatus.Paid && a.SellerRespondDeadlineAt.HasValue && a.SellerRespondDeadlineAt < now)
            .OrderBy(a => a.SellerRespondDeadlineAt)
            .Take(50)
            .ToListAsync(ct);

        if (expiredSellerOrders.Count > 0)
        {
            try
            {
                foreach (var auctionOrder in expiredSellerOrders)
                {
                    auctionOrder.Status = SubOrderStatus.Cancelled;
                    auctionOrder.CancelledAt = now;

                    var cancellationId = Guid.NewGuid();
                    dbContext.OrderCancellations.Add(new OrderCancellation
                    {
                        Id = cancellationId,
                        AuctionOrderId = auctionOrder.Id,
                        SubOrderId = null,
                        CancelledBy = null,
                        ActorRole = OrderActorRole.System,
                        ReasonCode = CancellationReasonCode.SellerRejected,
                        ReasonNote = "Seller response deadline expired after 24 hours.",
                        WasPaid = true,
                        InventoryReleased = true
                    });

                    var refundAmount = auctionOrder.TotalAmount ?? auctionOrder.RemainingAmount;
                    bool refundSuccess = false;
                    if (walletClient != null)
                    {
                        try
                        {
                            refundSuccess = await walletClient.RefundOrderPaymentAsync(
                                auctionOrder.Id,
                                auctionOrder.BuyerId.ToString(),
                                refundAmount,
                                "Seller response deadline expired after 24 hours.",
                                null,
                                ct);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "[PaymentTimeoutWorker] Failed to refund wallet for expired seller AuctionOrder '{OrderId}'.", auctionOrder.Id);
                        }
                    }

                    dbContext.OrderRefunds.Add(new OrderRefund
                    {
                        Id = Guid.NewGuid(),
                        AuctionOrderId = auctionOrder.Id,
                        CancellationId = cancellationId,
                        RefundType = RefundType.Full,
                        Amount = refundAmount,
                        Status = refundSuccess ? RefundStatus.Completed : RefundStatus.WalletPending,
                        ReasonCode = "SellerExpired",
                        ReasonNote = "Seller response deadline expired after 24 hours.",
                        ActorRole = OrderActorRole.System,
                        RequestedBy = null,
                        CompletedAt = refundSuccess ? now : null
                    });

                    dbContext.OrderStatusHistories.Add(new OrderStatusHistory
                    {
                        Id = Guid.NewGuid(),
                        AuctionOrderId = auctionOrder.Id,
                        FromStatus = SubOrderStatus.Paid,
                        ToStatus = SubOrderStatus.Cancelled,
                        ActorRole = OrderActorRole.System,
                        Reason = "Seller response deadline expired after 24 hours."
                    });
                }

                await dbContext.SaveChangesAsync(ct);
                _logger.LogInformation("[PaymentTimeoutWorker] Auto-cancelled and refunded {Count} seller-expired AuctionOrders.", expiredSellerOrders.Count);

                if (auctionClient != null)
                {
                    foreach (var auctionOrder in expiredSellerOrders)
                    {
                        try
                        {
                            await auctionClient.NotifyPaymentStatusAsync(
                                auctionOrder.AuctionId,
                                new AuctionPaymentStatusCallbackRequest(
                                    OrderId: auctionOrder.Id,
                                    WinnerId: auctionOrder.BuyerId,
                                    Status: "SellerExpired",
                                    EventId: Guid.NewGuid(),
                                    OrderSource: auctionOrder.OrderSource.ToWireValue(),
                                    OccurredAt: now
                                ),
                                ct);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "[PaymentTimeoutWorker] Failed to dispatch SellerExpired callback for AuctionOrder '{OrderId}'.", auctionOrder.Id);
                        }
                    }
                }

                if (userClient != null)
                {
                    foreach (var auctionOrder in expiredSellerOrders)
                    {
                        try
                        {
                            await userClient.CreatePenaltyAsync(new UserPenaltyRequest(
                                UserId: auctionOrder.SellerId,
                                TargetRole: "Seller",
                                ViolationType: "SellerResponseTimeout",
                                ReferenceType: "AuctionOrder",
                                ReferenceId: auctionOrder.OrderNo,
                                Reason: "Seller response deadline expired after 24 hours.",
                                CustomScoreDeduction: 5,
                                PolicyClauseCode: "POLICY-AUC-SELLER-TIMEOUT"
                            ), ct);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "[PaymentTimeoutWorker] Fail-safe: Failed to apply penalty on Seller '{SellerId}' for expired AuctionOrder '{OrderNo}'.", auctionOrder.SellerId, auctionOrder.OrderNo);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[PaymentTimeoutWorker] Failed to process seller-expired AuctionOrders batch.");
            }
        }

        // 3b. Quét đơn hàng thường (SubOrders) đã thanh toán nhưng Seller không duyệt sau 24 giờ
        var expiredSellerSubOrders = await dbContext.SubOrders
            .Include(s => s.Items)
            .Where(s => s.Status == SubOrderStatus.Paid && s.SellerRespondDeadlineAt.HasValue && s.SellerRespondDeadlineAt < now)
            .OrderBy(s => s.SellerRespondDeadlineAt)
            .Take(50)
            .ToListAsync(ct);

        if (expiredSellerSubOrders.Count > 0)
        {
            try
            {
                foreach (var so in expiredSellerSubOrders)
                {
                    so.Status = SubOrderStatus.Cancelled;
                    so.CancelledAt = now;
                    so.UpdatedAt = now;

                    var cancellationId = Guid.NewGuid();
                    dbContext.OrderCancellations.Add(new OrderCancellation
                    {
                        Id = cancellationId,
                        SubOrderId = so.Id,
                        CancelledBy = null,
                        ActorRole = OrderActorRole.System,
                        ReasonCode = CancellationReasonCode.SellerRejected,
                        ReasonNote = "Seller response deadline expired after 24 hours.",
                        WasPaid = true,
                        InventoryReleased = true
                    });

                    dbContext.OrderStatusHistories.Add(new OrderStatusHistory
                    {
                        Id = Guid.NewGuid(),
                        SubOrderId = so.Id,
                        FromStatus = SubOrderStatus.Paid,
                        ToStatus = SubOrderStatus.Cancelled,
                        ActorRole = OrderActorRole.System,
                        Reason = "Seller response deadline expired after 24 hours.",
                        CreatedAt = now
                    });

                    // Hoàn tiền ví nếu đã thanh toán trực tuyến (Wallet / Stripe)
                    if ((so.PaymentMethod == PaymentMethod.Wallet || so.PaymentMethod == PaymentMethod.Stripe) && walletClient != null)
                    {
                        var refund = new OrderRefund
                        {
                            Id = Guid.NewGuid(),
                            SubOrderId = so.Id,
                            OrderId = so.OrderId,
                            CancellationId = cancellationId,
                            RefundType = RefundType.Full,
                            Amount = so.TotalAmount,
                            Status = RefundStatus.WalletPending,
                            ReasonCode = "SELLER_TIMEOUT",
                            ReasonNote = "Seller response deadline expired after 24 hours.",
                            ActorRole = OrderActorRole.System,
                            RequestedBy = null,
                            RequestedAt = now
                        };
                        dbContext.OrderRefunds.Add(refund);

                        try
                        {
                            var walletResult = await walletClient.RefundSubOrderPaymentAsync(
                                so.Id, so.OrderId, so.BuyerId.ToString(), so.TotalAmount, "Seller response deadline expired after 24 hours.", ct);
                            await RefundOutcome.ApplyAsync(dbContext, refund, walletResult, ct, notificationSettings);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "[PaymentTimeoutWorker] Failed to refund wallet for expired seller SubOrder '{SubOrderId}'.", so.Id);
                        }
                    }

                    // Enqueue order-decisions notification (outcome = AcceptanceTimedOut)
                    OrderDecisionNotices.EnqueueAcceptanceTimedOut(dbContext, notificationSettings, so);

                    // Nhả tồn kho
                    try
                    {
                        var itemsToRelease = so.Items
                            .Select(i => new StockReservationItem(i.SkuId, i.Quantity, so.SellerId))
                            .ToList();
                        await fulfillmentClient.ReleaseSubOrderStockAsync(so.OrderId, itemsToRelease, "SellerAcceptanceTimeout", ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "[PaymentTimeoutWorker] Failed to release warehouse stock for expired seller SubOrder '{SubOrderId}'.", so.Id);
                    }

                    // Phạt điểm uy tín seller nếu có userClient
                    if (userClient != null)
                    {
                        try
                        {
                            await userClient.CreatePenaltyAsync(new UserPenaltyRequest(
                                UserId: so.SellerId,
                                TargetRole: "Seller",
                                ViolationType: "SellerResponseTimeout",
                                ReferenceType: "SubOrder",
                                ReferenceId: so.SubOrderNo,
                                Reason: "Seller response deadline expired after 24 hours.",
                                CustomScoreDeduction: 5,
                                PolicyClauseCode: "POLICY-SEC-3.2"
                            ), ct);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "[PaymentTimeoutWorker] Failed to apply penalty on Seller '{SellerId}' for expired SubOrder '{SubOrderNo}'.", so.SellerId, so.SubOrderNo);
                        }
                    }
                }

                await dbContext.SaveChangesAsync(ct);
                _logger.LogInformation("[PaymentTimeoutWorker] Auto-cancelled {Count} seller-expired SubOrders in batch.", expiredSellerSubOrders.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[PaymentTimeoutWorker] Failed to process seller-expired SubOrders batch.");
            }
        }

        // 4. Quét và giải phóng các voucher reservations mồ côi quá hạn 16 phút
        if (voucherLifecycleService != null)
        {
            try
            {
                await voucherLifecycleService.ReleaseExpiredReservationsAsync(ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[PaymentTimeoutWorker] Failed to sweep expired orphan voucher reservations.");
            }
        }

        // 5. Tự động hoàn tất các đơn con đã giao (Delivered) quá thời hạn khiếu nại (mặc định 3 ngày / 4320 phút)
        if (includeDeliveredAutoComplete)
        {
            try
            {
                await DeliveredAutoCompleteWorker.ProcessDeliveredSubOrdersAsync(_serviceProvider, _logger, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[PaymentTimeoutWorker] Error during auto-completion sweep of delivered SubOrders.");
            }
        }

        // 6. Quét bù đối soát hoàn tiền bị treo (Self-healing requested refunds)
        await ReconcilePendingRefundsAsync(dbContext, walletClient, ct);

        // 6. Quét bù đối soát giải ngân Escrow cho Shop (Self-healing unsettled seller escrow)
        await ReconcileUnsettledEscrowsAsync(dbContext, walletClient, ct, settlementService);
        await OrderCompletionReputation.RetryPendingAsync(dbContext, userClient, _logger, ct);
    }

    /// <summary>
    /// A refund is retried only after this long since it was created or last touched, and a worker that picks one up holds it for the same
    /// time: the person or flow that decided it may still be waiting for the wallet's answer.
    /// </summary>
    internal static readonly TimeSpan RefundRetryLease = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Retries refunds that were decided but not yet confirmed by the wallet (<see cref="RefundStatus.WalletPending"/>). A refund that is
    /// only waiting for a decision (<see cref="RefundStatus.Requested"/>, e.g. a buyer's request) is never touched here.
    /// </summary>
    internal async Task ReconcilePendingRefundsAsync(
        ICommerceDbContext dbContext,
        IWalletClient? walletClient,
        CancellationToken ct)
    {
        if (walletClient == null) return;

        try
        {
            var cutoff = DateTimeOffset.UtcNow - RefundRetryLease;
            var pendingRefunds = await dbContext.OrderRefunds
                .Where(r => r.Status == RefundStatus.WalletPending && !r.IsDeleted && r.UpdatedAt <= cutoff)
                .OrderBy(r => r.RequestedAt)
                .Take(50)
                .ToListAsync(ct);

            if (pendingRefunds.Count == 0) return;

            _logger.LogInformation("[PaymentTimeoutWorker] Found {Count} decided refunds waiting for the wallet.", pendingRefunds.Count);

            int reconciledCount = 0;

            foreach (var refund in pendingRefunds)
            {
                try
                {
                    // Only one worker (or the approving request) takes a refund: the claim succeeds for a single caller.
                    if (!await TryClaimRefundAsync(dbContext, refund, ct)) continue;

                    WalletRefundResult result = WalletRefundResult.Failure("REFUND_TARGET_NOT_FOUND");
                    SubOrder? refundedSubOrder = null;

                    if (refund.SubOrderId.HasValue)
                    {
                        refundedSubOrder = await dbContext.SubOrders.FirstOrDefaultAsync(s => s.Id == refund.SubOrderId.Value, ct);

                        if (refundedSubOrder != null)
                        {
                            result = await walletClient.RefundSubOrderPaymentAsync(
                                refundedSubOrder.Id,
                                refundedSubOrder.OrderId,
                                refundedSubOrder.BuyerId.ToString(),
                                refund.Amount,
                                refund.ReasonNote ?? "Reconciliation refund retry",
                                ct);
                        }
                    }
                    else if (refund.OrderId.HasValue)
                    {
                        var order = await dbContext.Orders
                            .AsNoTracking()
                            .FirstOrDefaultAsync(o => o.Id == refund.OrderId.Value, ct);

                        if (order != null)
                        {
                            var refunded = await walletClient.RefundOrderPaymentAsync(
                                order.Id,
                                order.BuyerId.ToString(),
                                refund.Amount,
                                refund.ReasonNote ?? "Reconciliation refund retry",
                                null,
                                ct);
                            result = refunded ? WalletRefundResult.Success() : WalletRefundResult.Failure("WALLET_REFUND_FAILED");
                        }
                    }

                    if (await RefundOutcome.ApplyAsync(dbContext, refund, result, ct))
                    {
                        // A buyer's request that was approved is finished the same way the approving request finishes it.
                        if (refund.ReasonCode == "BUYER_REQUEST" && refundedSubOrder != null && refundedSubOrder.Status != SubOrderStatus.Refunded)
                        {
                            var now = DateTimeOffset.UtcNow;
                            var fromStatus = refundedSubOrder.Status;
                            refundedSubOrder.Status = SubOrderStatus.Refunded;
                            refundedSubOrder.CompletedAt = now;
                            dbContext.OrderStatusHistories.Add(new OrderStatusHistory
                            {
                                Id = Guid.NewGuid(),
                                SubOrderId = refundedSubOrder.Id,
                                FromStatus = fromStatus,
                                ToStatus = SubOrderStatus.Refunded,
                                ActorRole = OrderActorRole.System,
                                Reason = "Approved refund confirmed by the wallet.",
                                CreatedAt = now
                            });
                        }
                        reconciledCount++;
                    }
                    else if (refund.Status == RefundStatus.WalletPending)
                    {
                        refund.FailureCode = result.ErrorCode ?? "WALLET_REFUND_FAILED";
                    }

                    await dbContext.SaveChangesAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[PaymentTimeoutWorker] Failed to reconcile refund '{RefundId}'. Will retry next cycle.", refund.Id);
                }
            }

            if (reconciledCount > 0)
            {
                _logger.LogInformation("[PaymentTimeoutWorker] Successfully reconciled {Count}/{Total} pending refunds.", reconciledCount, pendingRefunds.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PaymentTimeoutWorker] Error during pending refunds reconciliation sweep.");
        }
    }

    /// <summary>
    /// Takes a refund for this worker with a conditional update: it succeeds only if the refund is still waiting for the wallet and nobody
    /// touched it since it was read (the touch time is the lease). Relational providers do it atomically in the database; a provider that
    /// cannot run set-based updates (the in-memory one used by unit tests) falls back to a plain write.
    /// </summary>
    internal static async Task<bool> TryClaimRefundAsync(ICommerceDbContext dbContext, OrderRefund refund, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (dbContext.Database.IsRelational())
        {
            var seen = refund.UpdatedAt;
            var claimed = await dbContext.OrderRefunds
                .Where(r => r.Id == refund.Id && r.Status == RefundStatus.WalletPending && r.UpdatedAt == seen)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.UpdatedAt, now), ct);
            if (claimed == 1)
            {
                refund.UpdatedAt = now;
                return true;
            }
            return false;
        }

        refund.UpdatedAt = now;
        await dbContext.SaveChangesAsync(ct);
        return true;
    }

    internal async Task ReconcileUnsettledEscrowsAsync(
        ICommerceDbContext dbContext,
        IWalletClient? walletClient,
        CancellationToken ct,
        ISettlementService? settlementService = null)
    {
        if (walletClient == null && settlementService == null) return;

        try
        {
            // A payout that needs a finance decision, or whose next attempt is not due, must not occupy one of the 50 slots of a scan:
            // otherwise a few stuck orders would starve every order behind them.
            var dueNow = DateTimeOffset.UtcNow;
            var unsettledSubOrders = await dbContext.SubOrders
                .Where(s => s.Status == SubOrderStatus.Completed &&
                            !s.IsEscrowSettled &&
                            s.PaymentMethod == PaymentMethod.Wallet &&
                            (s.SellerReceiveAmount > 0m || (s.SettlementProtocolVersion >= 2 && s.TotalAmount > 0m)) &&
                            !dbContext.SettlementSnapshots.Any(n => n.SubOrderId == s.Id &&
                                (n.Status == SettlementSnapshotStatus.NeedsFinance ||
                                 (n.Status == SettlementSnapshotStatus.Pending && n.NextRetryAt != null && n.NextRetryAt > dueNow))))
                .OrderBy(s => s.CompletedAt)
                .Take(50)
                .ToListAsync(ct);

            if (unsettledSubOrders.Count == 0) return;

            _logger.LogInformation("[PaymentTimeoutWorker] Found {Count} completed sub-orders with unsettled escrow to reconcile.", unsettledSubOrders.Count);

            int settledCount = 0;
            var now = DateTimeOffset.UtcNow;

            foreach (var so in unsettledSubOrders)
            {
                try
                {
                    var succeeded = settlementService != null
                        ? await settlementService.SettleSubOrderAsync(so, ct, respectBackoff: true)
                        : await walletClient!.SettleSellerSubOrderAsync(
                            so.Id,
                            so.SellerId,
                            so.SellerReceiveAmount,
                            idempotencyKey: $"settle-{so.Id}",
                            cancellationToken: ct);

                    if (succeeded)
                    {
                        so.IsEscrowSettled = true;
                        so.UpdatedAt = now;
                        settledCount++;
                    }
                    else
                    {
                        _logger.LogWarning("[PaymentTimeoutWorker] Settlement returned false for SubOrder '{SubOrderId}' during reconciliation.", so.Id);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[PaymentTimeoutWorker] Failed to settle escrow for SubOrder '{SubOrderId}' during reconciliation. Will retry next cycle.", so.Id);
                }
            }

            if (settledCount > 0)
            {
                await dbContext.SaveChangesAsync(ct);
                _logger.LogInformation("[PaymentTimeoutWorker] Successfully reconciled {Count}/{Total} unsettled escrows.", settledCount, unsettledSubOrders.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PaymentTimeoutWorker] Error during unsettled escrow reconciliation sweep.");
        }
    }
}
