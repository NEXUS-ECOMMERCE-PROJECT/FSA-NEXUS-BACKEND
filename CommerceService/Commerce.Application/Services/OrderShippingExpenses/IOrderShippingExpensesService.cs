namespace Commerce.Application.Services.OrderShippingExpenses;

public interface IOrderShippingExpensesService
{
    Task<OrderShippingExpensesResponse> GetAsync(OrderShippingExpensesRequest request, CancellationToken cancellationToken);
}
