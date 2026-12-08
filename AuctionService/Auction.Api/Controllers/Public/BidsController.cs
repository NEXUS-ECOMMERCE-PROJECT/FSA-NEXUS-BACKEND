namespace Auction.Api.Controllers;

using System;
using System.Threading;
using System.Threading.Tasks;
using Auction.Api.Extensions;
using Auction.Application.Common.Models;
using Auction.Application.Services.Bid;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/v1/auctions/{auctionId:guid}/bids")]
public class BidsController : ControllerBase
{
    private readonly IBidService _bidService;

    public BidsController(IBidService bidService)
    {
        _bidService = bidService;
    }

    /// <summary>Lists bids for a specific auction (newest first, bidder names are masked).</summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedData<BidDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedData<BidDto>>> ListByAuctionId(
        [FromRoute] Guid auctionId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var bids = await _bidService.ListBidsByAuctionIdAsync(auctionId, page, pageSize, ct);
        if (!this.HasRole("admin") && !this.HasRole("staff") && !this.HasRole("seller"))
        {
            Guid? currentUserId = this.TryGetUserId(out var uid, out _) ? uid : null;
            var maskedItems = bids.Items
                .Select(b => currentUserId.HasValue && b.BidderId == currentUserId.Value
                    ? b
                    : b with { BidderId = Guid.Empty })
                .ToList();
            return Ok(new PagedData<BidDto>(maskedItems, bids.Pagination));
        }

        return Ok(bids);
    }

    /// <summary>Admin or Staff lists all bids placed by a specific bidder in an auction (newest first).</summary>
    [HttpGet("~/api/v1/admin/auctions/{auctionId:guid}/bidders/{bidderId:guid}/bids")]
    [ProducesResponseType(typeof(PagedData<BidDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListBidderBidsByAuction(
        [FromRoute] Guid auctionId,
        [FromRoute] Guid bidderId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (!this.TryGetUserId(out _, out var errorResult)) return errorResult;
        if (!this.HasRole("admin") && !this.HasRole("staff"))
            return this.ForbiddenError("Only admin or staff accounts can access this resource.", "ROLE_NOT_ALLOWED");

        var bids = await _bidService.ListBidderBidsByAuctionAsync(auctionId, bidderId, page, pageSize, ct);
        return Ok(bids);
    }

    /// <summary>Seller lists all bids placed by a specific bidder in their own auction (newest first).</summary>
    [HttpGet("~/api/v1/seller/auctions/{auctionId:guid}/bidders/{bidderId:guid}/bids")]
    [ProducesResponseType(typeof(PagedData<BidDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListSellerBidderBidsByAuction(
        [FromRoute] Guid auctionId,
        [FromRoute] Guid bidderId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (!this.TryGetUserId(out var sellerId, out var errorResult)) return errorResult;
        if (!this.HasRole("seller"))
            return this.ForbiddenError("Only seller accounts can access this resource.", "ROLE_NOT_ALLOWED");

        var bids = await _bidService.ListSellerBidderBidsByAuctionAsync(sellerId, auctionId, bidderId, page, pageSize, ct);
        return Ok(bids);
    }

    /// <summary>Buyer lists their own bids across auctions (newest first).</summary>
    [HttpGet("~/api/v1/me/bids")]
    [ProducesResponseType(typeof(PagedData<MyBidDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListMyBids(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (!this.TryGetUserId(out var userId, out var errorResult)) return errorResult;
        if (!this.HasRole("buyer") && !this.HasRole("seller"))
            return this.ForbiddenError("Only buyer or seller accounts can use bids.");

        var result = await _bidService.ListMyBidsAsync(userId, page, pageSize, ct);
        return Ok(result);
    }

    /// <summary>Buyer places a bid. Needs the Idempotency-Key and If-Match (auction row version) headers.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(PlaceBidResponse), StatusCodes.Status201Created)]
    public async Task<IActionResult> PlaceBid([FromRoute] Guid auctionId, [FromBody] PlaceBidRequest request, CancellationToken ct)
    {
        if (!this.TryGetUserId(out var userId, out var errorResult)) return errorResult;
        if (!this.HasRole("buyer") && !this.HasRole("seller"))
            return this.ForbiddenError("Only buyer or seller accounts can use bids.");

        var actor = new ActorContext(userId, this.GetTraceId(), this.GetClientIp());
        var result = await _bidService.PlaceBidAsync(
            actor, auctionId, this.GetIdempotencyKey(), Request.Headers["If-Match"].ToString(), request, ct);

        return StatusCode(StatusCodes.Status201Created, result);
    }
}