namespace Commerce.Api.Controllers;

using Commerce.Api.Filters;
using Commerce.Application.Services.OrderShippingExpenses;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/v1/admin/sub-orders/shipping-expenses")]
[RequireRole("admin")]
public sealed class OrderShippingExpensesController(IOrderShippingExpensesService service) : ControllerBase
{
    /// <summary>Reports simulated shipping expenses for COD and legacy sub-orders.</summary>
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] OrderShippingExpensesRequest request, CancellationToken cancellationToken) =>
        Ok(await service.GetAsync(request, cancellationToken));
}
