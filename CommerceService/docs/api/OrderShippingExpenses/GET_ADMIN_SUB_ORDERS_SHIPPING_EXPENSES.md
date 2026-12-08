# GET /api/v1/admin/sub-orders/shipping-expenses

Admin only. Read-only supplement to Wallet's order cash flow report. Use the existing Gateway sub-orders route.
The request accepts inclusive `fromDate`, exclusive `toDate`, `bucket` (day, month, quarter, year),
`page` (1 or greater) and `pageSize` (1–100). Buckets use Vietnam time.
A successful response contains `heldForSellers` (current expected payout on paid, unsettled,
non-COD sub-orders), `total`, `codTotal`, `points` and paginated `entries`. Shipping expenses are simulated,
based on completed and settled COD or legacy sub-orders with recorded shipping. V2 wallet shipping
is sourced separately from Wallet committed allocations to prevent duplicate expenses.
Each entry contains order ID, sub-order ID and number, amount, completion time and whether the order is COD. `codTotal` and each point’s `codAmount` isolate simulated COD shipping.
Returns 400 VAL_INVALID_INPUT for invalid dates or buckets, 401 if unauthenticated and 403 if the role is denied.
Uses the recorded transition to completed where available, even if the order is later refunded. No balance mutations or migration. Verify completion, cancellation, protocol filtering, bucket boundaries and pagination.

The current unsettled prepaid breakdown also returns heldShipping, heldPlatformFees and heldVoucherFunding in VND. These snapshots use the same orders as heldForSellers and are independent of the selected dates.

The held seller, shipping and platform totals include paid auction orders awaiting Wallet settlement. Auction allocations confirmed by Wallet are excluded.
