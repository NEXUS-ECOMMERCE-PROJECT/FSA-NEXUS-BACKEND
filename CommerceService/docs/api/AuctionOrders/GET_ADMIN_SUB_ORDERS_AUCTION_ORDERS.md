# GET /api/v1/admin/sub-orders/auction-orders

Lists Commerce auction orders in the admin sub-order workspace. Requires Admin.
Optional query fields are `page` (default 1), `pageSize` (default 20, maximum 100)
and `search` (matches order number or product name). Commerce filters and paginates
before loading rows. The response is paged `AdminAuctionOrderSummary` with order and
auction IDs, product, status, source, winning price, deposit, shipping, remaining
amount including shipping, and creation date. Existing order-detail access rules apply.

| HTTP Status | Error Code | Condition |
| --- | --- | --- |
| 400 | Existing validation error | Invalid pagination or search input |
| 401 | UNAUTHORIZED | No authenticated caller |
| 403 | FORBIDDEN | Caller lacks the Admin role |

Verify admin authorization, pagination, and distinct winner and replacement orders.
