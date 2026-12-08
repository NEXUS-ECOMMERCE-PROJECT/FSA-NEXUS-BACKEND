# POST /api/v1/products/auction-category-matches

Read-only public Catalog lookup for Auction. Request `AuctionCategoryMatchRequest` contains 1–100 `productIds` and 1–1000 `categoryIds`. The response `AuctionCategoryMatchResponse` contains matching `productIds` only. Catalog matches products in Active, InAuction or Auctioned status against their current category. Missing products and products outside those statuses are omitted. Empty IDs, invalid UUIDs and out-of-range batches return 400. No database writes.
