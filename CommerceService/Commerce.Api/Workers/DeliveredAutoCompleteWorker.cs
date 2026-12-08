namespace Commerce.Api.Workers;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Commerce.Application.Interfaces;
using Commerce.Application.Services.Order;
using Commerce.Application.Services.Order.NotificationNotices;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>
/// Automatically completes Delivered sub-orders whose buyer confirmation grace period (default 3 days / 4320 minutes)
/// has elapsed, settling funds to both the seller wallet and the system platform revenue wallet.
/// </summary>
public sealed class DeliveredAutoCompleteWorker : BackgroundService
{
    public const int DefaultGraceMinutes = 4320; // 3 days
    private const int DefaultPollSeconds = 60;
    private const int BatchSize = 50;

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<DeliveredAutoCompleteWorker> _logger;
    private readonly TimeSpan _pollInterval;

    public DeliveredAutoCompleteWorker(
        IServiceProvider serviceProvider,
        ILogger<DeliveredAutoCompleteWorker> logger,
        IConfiguration? configuration = null)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;

        var pollSeconds = configuration?.GetValue<int?>("OrderLifecycle:AutoCompletePollSeconds") ?? DefaultPollSeconds;
        pollSeconds = Math.Clamp(pollSeconds, 5, 3600);
        _pollInterval = TimeSpan.FromSeconds(pollSeconds);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("[DeliveredAutoCompleteWorker] Background job started. PollInterval: {Interval}", _pollInterval);

        using var timer = new PeriodicTimer(_pollInterval);

        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[DeliveredAutoCompleteWorker] Unhandled error during delivered sub-order auto-completion cycle.");
            }
        }

        _logger.LogInformation("[DeliveredAutoCompleteWorker] Background job is stopping.");
    }

    internal Task<int> ProcessBatchAsync(CancellationToken ct) =>
        ProcessDeliveredSubOrdersAsync(_serviceProvider, _logger, ct);

    internal static async Task<int> ProcessDeliveredSubOrdersAsync(
        IServiceProvider serviceProvider,
        ILogger logger,
        CancellationToken ct)
    {
        using var scope = serviceProvider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ICommerceDbContext>();
        var walletClient = scope.ServiceProvider.GetService<IWalletClient>();
        var settlementService = scope.ServiceProvider.GetService<ISettlementService>();
        var userClient = scope.ServiceProvider.GetService<IUserClient>();
        var catalogClient = scope.ServiceProvider.GetService<ICatalogClient>();
        var configuration = scope.ServiceProvider.GetService<IConfiguration>();
        var notificationSettings = scope.ServiceProvider.GetService<INotificationSettings>();

        var autoCompleteMinutes = configuration?.GetValue<int?>("OrderLifecycle:AutoCompleteDeliveredMinutes") ?? DefaultGraceMinutes;
        if (autoCompleteMinutes <= 0)
        {
            autoCompleteMinutes = DefaultGraceMinutes;
        }

        var now = DateTimeOffset.UtcNow;
        var deliveryCutoff = now.AddMinutes(-autoCompleteMinutes);

        var deliveredSubOrders = await dbContext.SubOrders
            .Include(s => s.Items)
            .Include(s => s.Order!)
                .ThenInclude(o => o.SubOrders)
            .Where(s =>
                !s.IsDeleted &&
                s.Status == SubOrderStatus.Delivered &&
                s.DeliveredAt.HasValue &&
                s.DeliveredAt.Value <= deliveryCutoff)
            .OrderBy(s => s.DeliveredAt)
            .Take(BatchSize)
            .ToListAsync(ct);

        if (deliveredSubOrders.Count == 0)
        {
            return 0;
        }

        logger.LogInformation(
            "[DeliveredAutoCompleteWorker] Found {Count} delivered SubOrders past {Minutes}m confirmation window to auto-complete.",
            deliveredSubOrders.Count,
            autoCompleteMinutes);

        foreach (var so in deliveredSubOrders)
        {
            so.Status = SubOrderStatus.Completed;
            so.CompletedAt = now;
            so.UpdatedAt = now;
            OrderCompletionReputation.Queue(dbContext, so);

            dbContext.OrderStatusHistories.Add(new OrderStatusHistory
            {
                Id = Guid.NewGuid(),
                SubOrderId = so.Id,
                FromStatus = SubOrderStatus.Delivered,
                ToStatus = SubOrderStatus.Completed,
                ActorRole = OrderActorRole.System,
                Reason = "Order automatically completed after 3-day delivery confirmation window.",
                CreatedAt = now
            });

            // Settle payout to seller wallet + platform fee to system revenue wallet (skip wallet for COD)
            bool autoSettled = so.PaymentMethod == PaymentMethod.Cod;
            if ((walletClient != null || settlementService != null) && so.PaymentMethod != PaymentMethod.Cod
                && (so.SellerReceiveAmount > 0m || (settlementService != null && so.SettlementProtocolVersion >= 2 && so.TotalAmount > 0m)))
            {
                try
                {
                    var settled = settlementService != null
                        ? await settlementService.SettleSubOrderAsync(so, ct)
                        : await walletClient!.SettleSellerSubOrderAsync(
                            so.Id,
                            so.SellerId,
                            so.SellerReceiveAmount,
                            idempotencyKey: $"settle-auto-{so.Id}",
                            cancellationToken: ct);

                    if (settled)
                    {
                        autoSettled = true;
                        logger.LogInformation(
                            "[DeliveredAutoCompleteWorker] Auto-completed SubOrder '{SubOrderId}' settled successfully. SellerAmount: {SellerAmount}, PlatformFee: {PlatformFee}",
                            so.Id,
                            so.SellerReceiveAmount,
                            so.PlatformFeeAmount);
                    }
                    else
                    {
                        logger.LogWarning(
                            "[DeliveredAutoCompleteWorker] Auto-completed SubOrder '{SubOrderId}' settlement returned false.",
                            so.Id);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(
                        ex,
                        "[DeliveredAutoCompleteWorker] Failed to settle escrow for auto-completed SubOrder '{SubOrderId}'.",
                        so.Id);
                }
            }
            else if (so.PaymentMethod != PaymentMethod.Cod && so.SellerReceiveAmount == 0m && so.TotalAmount == 0m)
            {
                autoSettled = true;
            }

            so.IsEscrowSettled = autoSettled;

            OrderCompletionNotices.Enqueue(dbContext, notificationSettings, so);
            if (autoSettled && so.PaymentMethod != PaymentMethod.Cod && so.SellerReceiveAmount > 0m)
            {
                OrderSettlementNotices.Enqueue(dbContext, notificationSettings, so, so.SellerReceiveAmount);
            }

            if (catalogClient != null && so.Items.Count > 0)
            {
                try
                {
                    var productIds = so.Items.Select(i => i.ProductId);
                    await catalogClient.SyncPurchasesBatchAsync(so.BuyerId, so.Id, productIds, now, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(
                        ex,
                        "[DeliveredAutoCompleteWorker] Failed to sync purchases to Catalog for auto-completed SubOrder '{SubOrderId}'.",
                        so.Id);
                }
            }

            if (so.Order != null && so.Order.SubOrders.All(s =>
                    s.IsDeleted ||
                    s.Id == so.Id ||
                    s.Status == SubOrderStatus.Completed ||
                    s.Status == SubOrderStatus.Cancelled ||
                    s.Status == SubOrderStatus.Refunded))
            {
                so.Order.Status = OrderStatus.Completed;
                so.Order.UpdatedAt = now;
            }
        }

        await dbContext.SaveChangesAsync(ct);
        foreach (var subOrder in deliveredSubOrders)
        {
            await OrderCompletionReputation.TryAwardAsync(dbContext, userClient, subOrder, logger, ct);
        }

        logger.LogInformation(
            "[DeliveredAutoCompleteWorker] Successfully auto-completed {Count} delivered SubOrders.",
            deliveredSubOrders.Count);

        return deliveredSubOrders.Count;
    }
}
