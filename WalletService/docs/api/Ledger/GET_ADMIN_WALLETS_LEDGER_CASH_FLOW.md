# GET /api/v1/admin/wallets/ledger/cash-flow

## Route and permissions

Wallet, admin only. Read-only CQRS query. The Gateway uses the existing admin wallets route.

## Query

`fromDate` is inclusive and `toDate` is exclusive (ISO 8601 instants).
Optional `bucket`: day, month, quarter or year, interpreted in Vietnam time. Default month.
`page` starts at 1; `pageSize` is between 1 and 100. Maximum series length is 400 periods.

## Response

Pure DTO with current order escrow balance, current platform fee wallet balance (null when it
does not exist), period totals, time series and paginated entries. Payment and V2 allocation
entries include per-order escrow before and after when backed by payment or audit data.
Source records are successful Wallet transactions and persisted V2 allocations. Escrow allocation
is reported separately from cash credits. Shipping in committed Wallet settlements is counted as
simulated GHN settlement. Product and checkout quotes are not cash events. Older settlements
may lack fee credits; allocation alone never counts as fee received. COD is tracked by Commerce.
Internal fee credits do not increase gross receipts. Voucher funding is included in seller payouts
and shown separately for net platform earnings.

Auction receipts include the captured deposit applied to the same order. `depositAmount`
and `additionalPaymentAmount` split the receipt. Deposits still locked in buyer wallets
are excluded. Settlement entries split released funds into seller, platform and GHN.
`SellerWithdrawal` is emitted once per completed withdrawal at its confirmation time,
using the net bank transfer. `custodyBalance` includes wallet balances, remaining order and
captured deposit escrow, and approved or processing withdrawals still awaiting confirmation.
`sellerWithdrawals` is separate from platform expenses and revenue.

## Errors

400 for invalid pagination, bucket, date order or excessive series length. 401 for missing
authentication and 403 for authenticated non-admin requests. The service uses its existing error
envelope and validation codes.

## Verification

Build Wallet and verify totals, successful transaction filters, pagination, replay, GHN allocation,
time buckets and order escrow balances. No new persistence or money writes are required.
