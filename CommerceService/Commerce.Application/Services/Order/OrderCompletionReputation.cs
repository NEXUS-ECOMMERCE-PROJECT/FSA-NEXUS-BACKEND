namespace Commerce.Application.Services.Order;

using Commerce.Application.Common.Extensions;
using Commerce.Application.Interfaces;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

public static class OrderCompletionReputation
{
    private const int RetryBatchSize = 50;

    public static void Queue(ICommerceDbContext db, SubOrder subOrder)
    {
        db.AddAuditLog(AuditAction.SubOrderReputationQueued, nameof(SubOrder), subOrder.Id.ToString());
    }

    public static async Task TryAwardAsync(
        ICommerceDbContext db, IUserClient? user, SubOrder subOrder, ILogger logger, CancellationToken ct)
    {
        if (user is null)
        {
            return;
        }

        await TryAwardRoleAsync(db, user, subOrder, forSeller: false, logger, ct);
        if (subOrder.IsEscrowSettled && subOrder.SellerReceiveAmount > 0m && subOrder.PaymentMethod != PaymentMethod.Cod)
        {
            await TryAwardRoleAsync(db, user, subOrder, forSeller: true, logger, ct);
        }
    }

    public static async Task RetryPendingAsync(
        ICommerceDbContext db, IUserClient? user, ILogger logger, CancellationToken ct)
    {
        if (user is null)
        {
            return;
        }

        var auditLogs = db.AuditLogs.Where(log => log.EntityName == nameof(SubOrder));
        var queued = auditLogs.Where(log => log.Action == AuditAction.SubOrderReputationQueued);
        var completed = db.SubOrders.AsNoTracking()
            .Where(sub => sub.Status == SubOrderStatus.Completed && queued.Any(log => log.EntityId == sub.Id.ToString()));

        var buyerPending = await completed
            .Where(sub => !auditLogs.Any(log => log.EntityId == sub.Id.ToString() &&
                log.Action == AuditAction.BuyerCompletionReputationConfirmed))
            .OrderBy(sub => sub.CompletedAt).ThenBy(sub => sub.Id)
            .Take(RetryBatchSize).ToListAsync(ct);

        foreach (var subOrder in buyerPending)
        {
            await TryAwardRoleAsync(db, user, subOrder, forSeller: false, logger, ct);
        }

        var sellerPending = await completed
            .Where(sub => sub.IsEscrowSettled && sub.SellerReceiveAmount > 0m && sub.PaymentMethod != PaymentMethod.Cod &&
                !auditLogs.Any(log => log.EntityId == sub.Id.ToString() &&
                    log.Action == AuditAction.SellerCompletionReputationConfirmed))
            .OrderBy(sub => sub.CompletedAt).ThenBy(sub => sub.Id)
            .Take(RetryBatchSize).ToListAsync(ct);

        foreach (var subOrder in sellerPending)
        {
            await TryAwardRoleAsync(db, user, subOrder, forSeller: true, logger, ct);
        }
    }

    private static async Task TryAwardRoleAsync(
        ICommerceDbContext db, IUserClient user, SubOrder subOrder, bool forSeller, ILogger logger, CancellationToken ct)
    {
        var userId = forSeller ? subOrder.SellerId : subOrder.BuyerId;
        var role = forSeller ? "Seller" : "Buyer";
        var action = forSeller ? AuditAction.SellerCompletionReputationConfirmed : AuditAction.BuyerCompletionReputationConfirmed;
        var entityId = subOrder.Id.ToString();
        try
        {
            var result = await user.AdjustReputationAsync(new ReputationAdjustRequest(
                UserId: userId,
                TargetRole: role,
                PartnerUserId: forSeller ? subOrder.BuyerId : subOrder.SellerId,
                ScoreDelta: 1,
                Reason: "OrderCompleted",
                ReferenceType: "Order",
                ReferenceId: subOrder.SubOrderNo,
                Note: $"Reward for successfully completed sub-order {subOrder.SubOrderNo}."), ct);

            if (result is null)
            {
                return;
            }

            db.AddAuditLog(action, nameof(SubOrder), entityId, userId: userId.ToString(),
                newValues: new { result.AppliedDelta, result.IsDuplicate });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to confirm the {Role} reputation reward for sub-order {SubOrderId}.", role, subOrder.Id);
        }
    }
}
