namespace Commerce.Api.Controllers.Public;

using System;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Commerce.Api.Extensions;
using Commerce.Api.Filters;
using Commerce.Application.Services.AuctionOrder;
using Commerce.Application.Services.Order;
using Commerce.Domain.Enums;

[ApiController]
[Route("api/v1/auction-orders")]
public class AuctionOrdersController : ControllerBase
{
    private readonly IAuctionOrderService _auctionOrderService;

    public AuctionOrdersController(IAuctionOrderService auctionOrderService)
    {
        _auctionOrderService = auctionOrderService;
    }

    /// <summary>US1: Tiếp nhận settlement từ Auction Service tạo đơn đấu giá (Idempotency composite AuctionId, WinnerId).</summary>
    [HttpPost("settlement")]
    public async Task<IActionResult> ReceiveSettlement(
        [FromBody] AuctionSettlementRequest request,
        [FromServices] IConfiguration configuration,
        CancellationToken ct)
    {
        var denied = Commerce.Api.Security.InternalServiceKeyGuard.Check(Request, configuration);
        if (denied is not null)
        {
            return denied;
        }

        var result = await _auctionOrderService.ReceiveSettlementAsync(request, ct);
        if (result.IsNewlyCreated)
        {
            return StatusCode(StatusCodes.Status201Created, result.Response);
        }

        return Ok(result.Response);
    }

    /// <summary>US2: Winner gửi địa chỉ giao hàng và tính phí vận chuyển GHN chốt TotalAmount.</summary>
    [HttpPut("{auctionOrderId:guid}/shipping")]
    [RequireRole("buyer", "admin", "staff")]
    public async Task<IActionResult> SubmitShipping(
        [FromRoute] Guid auctionOrderId,
        [FromBody] SubmitAuctionShippingRequest request,
        CancellationToken ct)
    {
        if (!this.TryGetUserId(out var buyerId, out var authError))
        {
            return authError;
        }

        var response = await _auctionOrderService.SubmitShippingAsync(auctionOrderId, buyerId, request, ct);
        return Ok(response);
    }

    /// <summary>US3: Winner thanh toán đơn đấu giá qua Ví Nexus hoặc Stripe.</summary>
    [HttpPost("{auctionOrderId:guid}/pay")]
    [RequireRole("buyer", "admin", "staff")]
    public async Task<IActionResult> PayAuctionOrder(
        [FromRoute] Guid auctionOrderId,
        CancellationToken ct,
        [FromQuery] string? paymentMethod = null)
    {
        if (!this.TryGetUserId(out var buyerId, out var authError))
        {
            return authError;
        }

        var method = paymentMethod?.Trim().ToUpperInvariant() switch
        {
            null or "WALLET" => PaymentMethod.Wallet,
            "STRIPE" => PaymentMethod.Stripe,
            _ => throw new Commerce.Domain.Exceptions.CommerceDomainException(
                "INVALID_PAYMENT_METHOD", "Select Wallet or Stripe for this auction order.", 400)
        };
        string? bearerToken = Request.Headers.Authorization.ToString();
        var response = await _auctionOrderService.PayAuctionOrderAsync(auctionOrderId, buyerId, bearerToken, ct, method);
        return Ok(response);
    }

    /// <summary>US4: Seller tiếp nhận đơn hàng đấu giá trong hạn 24 giờ.</summary>
    [HttpPost("{auctionOrderId:guid}/accept")]
    [RequireRole("seller", "admin", "staff")]
    public async Task<IActionResult> SellerAccept(
        [FromRoute] Guid auctionOrderId,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] SellerAcceptAuctionOrderRequest? request,
        CancellationToken ct)
    {
        if (!this.TryGetUserId(out var sellerId, out var authError))
        {
            return authError;
        }

        var response = await _auctionOrderService.SellerAcceptAsync(auctionOrderId, sellerId, request ?? new SellerAcceptAuctionOrderRequest(), ct);
        return Ok(response);
    }

    /// <summary>US5: Seller từ chối đơn hàng đấu giá và kích hoạt hoàn tiền ví 100%.</summary>
    [HttpPost("{auctionOrderId:guid}/reject")]
    [RequireRole("seller", "admin", "staff")]
    public async Task<IActionResult> SellerReject(
        [FromRoute] Guid auctionOrderId,
        [FromBody] SellerRejectAuctionOrderRequest request,
        CancellationToken ct)
    {
        if (!this.TryGetUserId(out var sellerId, out var authError))
        {
            return authError;
        }

        var response = await _auctionOrderService.SellerRejectAsync(auctionOrderId, sellerId, request, ct);
        return Ok(response);
    }

    /// <summary>US8: Buyer xác nhận đã nhận hàng đấu giá và giải ngân Escrow cho Seller.</summary>
    [HttpPost("{auctionOrderId:guid}/confirm-receipt")]
    [RequireRole("buyer", "admin", "staff")]
    public async Task<IActionResult> ConfirmReceipt(
        [FromRoute] Guid auctionOrderId,
        CancellationToken ct)
    {
        if (!this.TryGetUserId(out var buyerId, out var authError))
        {
            return authError;
        }

        var response = await _auctionOrderService.ConfirmReceiptAsync(auctionOrderId, buyerId, ct);
        return Ok(response);
    }

    /// <summary>US3: Tra cứu danh sách đơn hàng đấu giá của Buyer (có phân trang và lọc trạng thái).</summary>
    [HttpGet("me")]
    [RequireRole("buyer", "admin", "staff")]
    public async Task<IActionResult> ListBuyerOrders(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] SubOrderStatus? status = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetUserId(out var buyerId, out var authError))
        {
            return authError;
        }

        if (page < 1) page = 1;
        if (pageSize < 1 || pageSize > 100) pageSize = 20;

        var response = await _auctionOrderService.ListBuyerOrdersAsync(buyerId, page, pageSize, status, ct);
        return Ok(response);
    }

    /// <summary>Lists auction orders in the admin sub-order workspace.</summary>
    [HttpGet("/api/v1/admin/sub-orders/auction-orders")]
    [RequireRole("admin")]
    public async Task<IActionResult> ListAdminOrders(
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20,
        [FromQuery, StringLength(100)] string? search = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetUserId(out _, out var authError)) return authError;
        return Ok(await _auctionOrderService.ListAdminOrdersAsync(page, pageSize, search, ct));
    }

    /// <summary>US9: Tra cứu chi tiết đơn hàng đấu giá.</summary>
    [HttpGet("{auctionOrderId:guid}")]
    [RequireRole("buyer", "seller", "admin", "staff")]
    public async Task<IActionResult> GetOrderDetail(
        [FromRoute] Guid auctionOrderId,
        CancellationToken ct)
    {
        if (!this.TryGetUserId(out var currentUserId, out var authError))
        {
            return authError;
        }

        var roles = HttpContext.GetUserRoles();
        var isAdminOrStaff = roles.Any(r => r is "admin" or "staff");
        var response = await _auctionOrderService.GetOrderDetailAsync(auctionOrderId, currentUserId, isAdminOrStaff, ct);
        return Ok(response);
    }

    /// <summary>
    /// Called by AuctionService (internal service key, no user) to complete the notification of a paid order: order number, total with shipping,
    /// seller deadline, buyer and seller. 404 when the order does not exist or was never paid.
    /// </summary>
    [HttpGet("/api/v1/internal/auction-orders/{orderId:guid}/notification-snapshot")]
    [Microsoft.AspNetCore.Authorization.AllowAnonymous]
    public async Task<IActionResult> GetNotificationSnapshot(
        [FromRoute] Guid orderId,
        [FromServices] Microsoft.Extensions.Configuration.IConfiguration configuration,
        CancellationToken ct)
    {
        var denied = Commerce.Api.Security.InternalServiceKeyGuard.Check(Request, configuration);
        if (denied is not null)
        {
            return denied;
        }

        var snapshot = await _auctionOrderService.GetNotificationSnapshotAsync(orderId, ct);
        return snapshot is null
            ? NotFound(new { errorCode = "AUCTION_ORDER_NOT_FOUND", message = "The auction order was not found or has not been paid." })
            : Ok(snapshot);
    }

    /// <summary>US9: Tra cứu danh sách đơn hàng đấu giá của Seller (có phân trang).</summary>
    [HttpGet("seller")]
    [RequireRole("seller", "admin", "staff")]
    public async Task<IActionResult> ListSellerOrders(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] SubOrderStatus? status = null,
        [FromQuery] Guid? auctionId = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetUserId(out var sellerId, out var authError))
        {
            return authError;
        }

        if (page < 1) page = 1;
        if (pageSize < 1 || pageSize > 100) pageSize = 20;

        var response = await _auctionOrderService.ListSellerOrdersAsync(sellerId, page, pageSize, ct, status, auctionId);
        return Ok(response);
    }

    /// <summary>Đổi địa chỉ nhận hàng của đơn đấu giá sau khi chốt giá.</summary>
    [HttpPatch("{auctionOrderId:guid}/shipping-address")]
    [RequireRole("buyer", "admin", "staff")]
    public async Task<IActionResult> ChangeAuctionShippingAddress(
        [FromRoute] Guid auctionOrderId,
        [FromBody] ChangeShippingAddressRequest request,
        CancellationToken ct)
    {
        if (!this.TryGetUserId(out var currentUserId, out var authError))
        {
            return authError;
        }

        var isAdminOrStaff = this.IsAdmin() || this.HasRole("staff");
        var response = await _auctionOrderService.ChangeAuctionShippingAddressAsync(currentUserId, auctionOrderId, request, isAdminOrStaff, ct);
        return Ok(response);
    }

    /// <summary>Theo dõi dòng thời gian hành trình giao hàng cho đơn đấu giá.</summary>
    [HttpGet("{id:guid}/shipments/timeline")]
    [RequireRole("buyer", "seller", "admin", "staff")]
    public async Task<IActionResult> GetAuctionShipmentTimeline(
        [FromRoute] Guid id,
        CancellationToken ct)
    {
        if (!this.TryGetUserId(out var currentUserId, out var authError))
        {
            return authError;
        }

        var isAdminOrStaff = this.IsAdmin() || this.HasRole("staff");
        var response = await _auctionOrderService.GetAuctionShipmentTimelineAsync(currentUserId, id, isAdminOrStaff, ct);
        return Ok(response);
    }

    /// <summary>Hủy đơn đấu giá trước khi người bán chấp nhận (hoàn tiền ví nếu đã thanh toán).</summary>
    [HttpPost("{id:guid}/cancel")]
    [RequireRole("buyer", "admin", "staff")]
    public async Task<IActionResult> CancelAuctionOrder(
        [FromRoute] Guid id,
        [FromBody] CancelAuctionOrderRequest request,
        CancellationToken ct)
    {
        if (!this.TryGetUserId(out var currentUserId, out var authError))
        {
            return authError;
        }

        var isAdminOrStaff = this.IsAdmin() || this.HasRole("staff");
        var response = await _auctionOrderService.CancelAuctionOrderAsync(currentUserId, id, request, isAdminOrStaff, ct);
        return Ok(response);
    }

    /// <summary>Tạo lại vận đơn GHN cho đơn đấu giá khi gặp sự cố mạng tạm thời.</summary>
    [HttpPost("{id:guid}/shipments/retry")]
    [RequireRole("seller", "admin", "staff")]
    public async Task<IActionResult> RetryAuctionShipment(
        [FromRoute] Guid id,
        CancellationToken ct)
    {
        if (!this.TryGetUserId(out var currentUserId, out var authError))
        {
            return authError;
        }

        var isAdminOrStaff = this.IsAdmin() || this.HasRole("staff");
        var response = await _auctionOrderService.RetryAuctionShipmentAsync(currentUserId, id, isAdminOrStaff, ct);
        return Ok(response);
    }
}
