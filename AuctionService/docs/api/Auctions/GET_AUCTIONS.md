# GET /api/v1/auctions

Public list. Accepts repeated `categoryIds` UUIDs (at most 1000 distinct IDs), combined with the existing `keyword`, status, price and sort filters. Auction resolves matching candidate product IDs in Catalog before counting and paginating. The response remains `PagedData<AuctionSummaryDto>`. Invalid categories return 400 `VAL_INVALID_CATEGORY_FILTER`. Catalog failure returns a downstream dependency error (503 for unavailable service) so a partial page is never presented as complete.

When `sellerId` is present, the list is scoped to that shop. Drafts, pending approvals and soft-deleted states are excluded. It uses the same visibility rules as the public seller auction statistics.
