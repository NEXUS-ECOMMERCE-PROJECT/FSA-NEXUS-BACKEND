namespace Commerce.Application.Services.OrderShippingExpenses;

using Commerce.Application.Common.Models;

public sealed record OrderShippingExpense(Guid OrderId, Guid SubOrderId, string SubOrderNo, decimal Amount, DateTimeOffset OccurredAt, bool IsCod);
public sealed record OrderShippingPoint(DateOnly Period, decimal Amount, decimal CodAmount);
public sealed record OrderShippingExpensesResponse(
    decimal HeldForSellers, decimal HeldShipping, decimal HeldPlatformFees, decimal HeldVoucherFunding, decimal Total, decimal CodTotal, IReadOnlyList<OrderShippingPoint> Points, PagedData<OrderShippingExpense> Entries);
