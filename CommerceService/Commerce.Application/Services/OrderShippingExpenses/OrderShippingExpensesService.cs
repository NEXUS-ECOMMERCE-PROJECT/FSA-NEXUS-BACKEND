namespace Commerce.Application.Services.OrderShippingExpenses;

using Microsoft.EntityFrameworkCore;
using Commerce.Application.Common;
using Commerce.Application.Common.Models;
using Commerce.Application.Interfaces;
using Commerce.Application.Services.Settlement;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;
using Commerce.Domain.Exceptions;

internal sealed class OrderShippingExpensesService(ICommerceDbContext db) : IOrderShippingExpensesService
{
    public async Task<OrderShippingExpensesResponse> GetAsync(OrderShippingExpensesRequest request, CancellationToken cancellationToken)
    {
        var from = request.FromDate.ToUniversalTime();
        var to = request.ToDate.ToUniversalTime();
        var maxDays = request.Bucket == "day" ? 400 : 36600;
        if (from.Year < 2000 || to.Year > 9998 || from >= to || (to - from).TotalDays > maxDays ||
            request.Bucket is not ("day" or "month" or "quarter" or "year"))
        {
            throw new CommerceDomainException("VAL_INVALID_INPUT", "Select a valid date range and reporting period.", 400);
        }

        var orders = db.SubOrders.AsNoTracking().Where(s => !s.IsDeleted);
        var expenses = orders.Where(s => s.IsEscrowSettled && s.ShippingFeeAmount > 0m &&
                (s.PaymentMethod == PaymentMethod.Cod || s.SettlementProtocolVersion < 2))
            .Select(s => new
            {
                s.Id, s.OrderId, s.SubOrderNo, s.ShippingFeeAmount, IsCod = s.PaymentMethod == PaymentMethod.Cod,
                CompletedAt = db.OrderStatusHistories
                    .Where(h => h.SubOrderId == s.Id && h.ToStatus == SubOrderStatus.Completed)
                    .Min(h => (DateTimeOffset?)h.CreatedAt)
                    ?? (s.Status == SubOrderStatus.Completed ? s.CompletedAt : null)
            })
            .Where(s => s.CompletedAt >= from && s.CompletedAt < to);
        var (page, pageSize) = PaginationConstants.Normalize(request.Page, request.PageSize);
        var count = await expenses.CountAsync(cancellationToken);
        var offset = (long)(page - 1) * pageSize;
        var items = offset >= count ? [] : await expenses.OrderByDescending(s => s.CompletedAt).ThenByDescending(s => s.Id)
            .Skip((int)offset).Take(pageSize)
            .Select(s => new OrderShippingExpense(s.OrderId, s.Id, s.SubOrderNo, s.ShippingFeeAmount, s.CompletedAt!.Value, s.IsCod))
            .ToListAsync(cancellationToken);

        var groups = await expenses.GroupBy(s => new
        {
            Year = s.CompletedAt!.Value.UtcDateTime.AddHours(7).Year,
            Month = request.Bucket == "year" ? 1 : s.CompletedAt!.Value.UtcDateTime.AddHours(7).Month,
            Day = request.Bucket == "day" ? s.CompletedAt!.Value.UtcDateTime.AddHours(7).Day : 1
        }).Select(g => new { g.Key, Total = g.Sum(s => s.ShippingFeeAmount), Cod = g.Sum(s => s.IsCod ? s.ShippingFeeAmount : 0m) }).ToListAsync(cancellationToken);
        var points = groups.GroupBy(g => new DateOnly(g.Key.Year,
                request.Bucket == "quarter" ? (g.Key.Month - 1) / 3 * 3 + 1 : g.Key.Month, g.Key.Day))
            .Select(g => new OrderShippingPoint(g.Key, g.Sum(s => s.Total), g.Sum(s => s.Cod))).OrderBy(p => p.Period).ToArray();

        var held = await orders.Where(s => !s.IsEscrowSettled && s.PaymentMethod != PaymentMethod.Cod &&
                (s.Status == SubOrderStatus.Paid || s.Status == SubOrderStatus.Confirmed ||
                 s.Status == SubOrderStatus.Shipping || s.Status == SubOrderStatus.Delivered ||
                 s.Status == SubOrderStatus.Returning || s.Status == SubOrderStatus.Completed))
            .GroupBy(s => 1)
            .Select(g => new {
                Seller = g.Sum(s => s.SellerReceiveAmount), Shipping = g.Sum(s => s.ShippingFeeAmount),
                Fees = g.Sum(s => s.PlatformFeeAmount), Voucher = g.Sum(s => s.SystemDiscountAmount)
            }).SingleOrDefaultAsync(cancellationToken);

        var heldAuctions = await db.AuctionOrders.AsNoTracking()
            .Where(order => !order.IsDeleted && order.PaidAt != null &&
                (order.Status == SubOrderStatus.Paid || order.Status == SubOrderStatus.Confirmed ||
                 order.Status == SubOrderStatus.Shipping || order.Status == SubOrderStatus.Delivered ||
                 order.Status == SubOrderStatus.Returning ||
                 (order.Status == SubOrderStatus.Completed && order.SettlementProtocolVersion >= 2)) &&
                !db.SettlementSnapshots.Any(snapshot => snapshot.OrderId == order.Id &&
                    snapshot.BusinessType == SettlementService.AuctionPayout &&
                    snapshot.Status == SettlementSnapshotStatus.Completed && !snapshot.IsDeleted))
            .GroupBy(order => 1)
            .Select(group => new
            {
                Seller = group.Sum(order => order.SellerReceiveAmount),
                Shipping = group.Sum(order => order.ShippingFeeAmount ?? 0m),
                Fees = group.Sum(order => order.PlatformFeeAmount),
            }).SingleOrDefaultAsync(cancellationToken);

        return new OrderShippingExpensesResponse((held?.Seller ?? 0m) + (heldAuctions?.Seller ?? 0m),
            (held?.Shipping ?? 0m) + (heldAuctions?.Shipping ?? 0m), (held?.Fees ?? 0m) + (heldAuctions?.Fees ?? 0m), held?.Voucher ?? 0m, points.Sum(p => p.Amount), points.Sum(p => p.CodAmount), points,
            new PagedData<OrderShippingExpense>(items, PaginationMetadata.Create(page, pageSize, count)));
    }
}
