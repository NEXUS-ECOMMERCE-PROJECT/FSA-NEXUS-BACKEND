# 02 — YARP Route Catalog & Downstream Cluster Specification

This document maps every public REST prefix exposed by the Gateway to its downstream microservice cluster. The route table is the single source of truth in `Gateway/appsettings.json`, mirrored byte for byte in `Gateway/appsettings.example.json`.

---

## 1. Downstream Clusters

| Cluster Identifier | Destination Address | Target Service |
|:---|:---|:---|
| `user-cluster` | `http://localhost:8001` | UserService |
| `catalog-cluster` | `http://localhost:8002` | CatalogService |
| `commerce-cluster` | `http://localhost:8003` | CommerceService |
| `log-cluster` | `http://localhost:8004` | LogService |
| `auction-cluster` | `http://localhost:8005` | AuctionService |
| `fulfillment-cluster` | `http://localhost:8006` | FulfillmentService |
| `notification-cluster` | `http://localhost:8007` | NotificationService |
| `wallet-cluster` | `http://localhost:8008` | WalletService |
| `checkheal-cluster` | `http://localhost:8009` | CheckHealService |

---

## 2. Inbound Routes

One route per public resource prefix. Every route uses a `{**catch-all}` pattern, which also matches the bare prefix because an ASP.NET Core catch-all accepts an empty remainder.

| Route Identifier | Match Path | Cluster | Representative Endpoints |
|:---|:---|:---|:---|
| `auth-route` | `/api/v1/auth/{**catch-all}` | `user-cluster` | `POST /api/v1/auth/login`, `POST /api/v1/auth/register`, `POST /api/v1/auth/otp/verify` |
| `user-me-route` | `/api/v1/me/{**catch-all}` | `user-cluster` | `GET /api/v1/me`, `PATCH /api/v1/me` |
| `users-route` | `/api/v1/users/{**catch-all}` | `user-cluster` | `GET /api/v1/users/{userId}`, `POST /api/v1/users/auth/test` |
| `sellers-route` | `/api/v1/sellers/{**catch-all}` | `user-cluster` | `POST /api/v1/sellers/registration`, `GET /api/v1/sellers/profile` |
| `admin-users-route` | `/api/v1/admin/users/{**catch-all}` | `user-cluster` | `GET /api/v1/admin/users`, `PUT /api/v1/admin/users/{userId}/roles` |
| `admin-roles-route` | `/api/v1/admin/roles/{**catch-all}` | `user-cluster` | `GET /api/v1/admin/roles` |
| `admin-seller-registrations-route` | `/api/v1/admin/seller-registrations/{**catch-all}` | `user-cluster` | `GET /api/v1/admin/seller-registrations`, `PUT .../{id}/approve` |
| `admin-sellers-route` | `/api/v1/admin/sellers/{**catch-all}` | `user-cluster` | `GET /api/v1/admin/sellers/{sellerId}` |
| `admin-penalties-route` | `/api/v1/admin/penalties/{**catch-all}` | `user-cluster` | `GET /api/v1/admin/penalties`, `PUT .../{id}/revoke` |
| `admin-reports-route` | `/api/v1/admin/reports/{**catch-all}` | `user-cluster` | `GET /api/v1/admin/reports`, `PUT .../{id}/resolve` |
| `admin-reviews-route` | `/api/v1/admin/reviews/{**catch-all}` | `user-cluster` | `PUT /api/v1/admin/reviews/{id}/hide` |
| `admin-product-reviews-list-route` | `/api/v1/admin/reviews` (`GET`, `Order: -1`) | `catalog-cluster` | `GET /api/v1/admin/reviews` |
| `admin-product-reviews-moderate-route` | `/api/v1/admin/reviews/{id}/moderate` (`Order: -1`) | `catalog-cluster` | `PATCH /api/v1/admin/reviews/{id}/moderate` |
| `admin-configs-route` | `/api/v1/admin/configs/{**catch-all}` | `user-cluster` | `GET /api/v1/admin/configs`, `PUT /api/v1/admin/configs` |
| `reputation-route` | `/api/v1/reputation/{**catch-all}` | `user-cluster` | `GET /api/v1/reputation/policy` |
| `reviews-route` | `/api/v1/reviews/{**catch-all}` | `user-cluster` | `POST /api/v1/reviews` |
| `categories-route` | `/api/v1/categories/{**catch-all}` | `catalog-cluster` | `GET /api/v1/categories`, `GET /api/v1/categories/{id}` |
| `products-route` | `/api/v1/products/{**catch-all}` | `catalog-cluster` | `GET /api/v1/products`, `GET /api/v1/products/{id}` |
| `variants-route` | `/api/v1/variants/{**catch-all}` | `catalog-cluster` | `GET /api/v1/variants/{id}`, `PUT /api/v1/variants/{id}` |
| `images-route` | `/api/v1/images/{**catch-all}` | `catalog-cluster` | `PATCH /api/v1/images/{id}`, `DELETE /api/v1/images/{id}` |
| `seller-products-route` | `/api/v1/seller/products/{**catch-all}` | `catalog-cluster` | `GET /api/v1/seller/products` |
| `carts-route` | `/api/v1/carts/{**catch-all}` | `commerce-cluster` | `GET /api/v1/carts/me`, `GET /api/v1/carts/active` |
| `orders-route` | `/api/v1/orders/{**catch-all}` | `commerce-cluster` | `GET /api/v1/orders/{id}`, `GET /api/v1/orders/buyer/{buyerId}` |
| `checkouts-route` | `/api/v1/checkouts/{**catch-all}` | `commerce-cluster` | `POST /api/v1/checkouts/quote` |
| `sub-orders-route` | `/api/v1/sub-orders/{**catch-all}` | `commerce-cluster` | `GET /api/v1/sub-orders/{subOrderId}`, `POST .../cancel`, `POST .../refund` |
| `admin-commerce-suborders-route` | `/api/v1/admin/sub-orders/{**catch-all}` | `commerce-cluster` | `GET /api/v1/admin/sub-orders/revenue-summary` (settled seller wallet amounts and platform voucher usage), `GET /api/v1/admin/sub-orders/shipping-expenses` (courier fees and unsettled prepaid allocations), `GET /api/v1/admin/sub-orders/auction-orders` (auction orders for Admin) |
| `logs-route` | `/api/v1/logs/{**catch-all}` | `log-cluster` | `GET /api/v1/logs`, `GET /api/v1/logs/event-types` |
| `auctions-route` | `/api/v1/auctions/{**catch-all}` | `auction-cluster` | `GET /api/v1/auctions`, `GET /api/v1/auctions/{id}/bids` |
| `notification-hub-route` | `/hubs/notifications/{**catch-all}` | `notification-cluster` | SignalR theo tài khoản có JWT |
| `warehouses-route` | `/api/v1/warehouses/{**catch-all}` | `fulfillment-cluster` | `GET /api/v1/warehouses`, `GET /api/v1/warehouses/{id}` |
| `inventories-route` | `/api/v1/inventories/{**catch-all}` | `fulfillment-cluster` | `POST /api/v1/inventories/initialize`, `GET .../{skuId}` |
| `commerce-shipments-order-route` | `/api/v1/shipments/order/{**catch-all}` | `commerce-cluster` | `GET /api/v1/shipments/order/{orderId}` |
| `shipments-route` | `/api/v1/shipments/{**catch-all}` | `fulfillment-cluster` | `GET /api/v1/shipments/tracking/{trackingNumber}` |
| `webhooks-ghn-route` | `/api/v1/webhooks/ghn/{**catch-all}` | `fulfillment-cluster` | `POST /api/v1/webhooks/ghn` (GHN carrier callbacks) |
| `notifications-route` | `/api/v1/notifications/{**catch-all}` | `notification-cluster` | `GET /api/v1/notifications/me`, `GET /api/v1/notifications/preferences` |
| `admin-notifications-route` | `/api/v1/admin/notifications/{**catch-all}` | `notification-cluster` | `GET /api/v1/admin/notifications` |
| `admin-notifications-health-route` | `/api/v1/admin/health/{**catch-all}` | `notification-cluster` | `GET /api/v1/admin/health/broker` |
| `wallets-route` | `/api/v1/wallets/{**catch-all}` | `wallet-cluster` | `GET /api/v1/wallets/me`, `POST /api/v1/wallets/transfers` |
| `admin-wallets-route` | `/api/v1/admin/wallets/{**catch-all}` | `wallet-cluster` | `PATCH /api/v1/admin/wallets/withdrawals/{id}`, `GET /api/v1/admin/wallets/ledger/cash-flow` (includes signed net platform revenue) |
| `refunds-route` | `/api/v1/refunds/{**catch-all}` | `commerce-cluster` | `GET /api/v1/refunds`, `GET /api/v1/refunds/{id}` |
| `admin-auction-reports-route` | `/api/v1/admin/auction-reports/{**catch-all}` | `auction-cluster` | `GET /api/v1/admin/auction-reports` |
| `healthcheck-route` | `/api/v1/healthcheck/{**catch-all}` | `checkheal-cluster` | `GET /api/v1/healthcheck/status`, `GET /api/v1/healthcheck/services` |
| `health-route` | `/health/{**catch-all}` | `checkheal-cluster` | `GET /health/live`, `GET /health/ready` |

---

## 3. Routing Invariants

1. **Plural only.** No singular resource route exists, and none may be added as a route, alias, or path transform.
2. **One pattern per prefix.** A separate `-direct` route is redundant because `{**catch-all}` matches the empty remainder.
3. **Prefix specificity.** Literal sub-paths (`commerce-shipments-order-route` at `/api/v1/shipments/order/{**}`) take precedence over broader wildcards (`shipments-route` at `/api/v1/shipments/{**}`) naturally through ASP.NET Core URL scoring without manual Order values.
4. **Admin is partitioned by domain.** `/api/v1/admin/users`, `/api/v1/admin/roles`, `/api/v1/admin/sellers`, `/api/v1/admin/wallets`, `/api/v1/admin/notifications`, and `/api/v1/admin/health` each reach their own cluster. A single `/api/v1/admin/{**catch-all}` route to UserService is prohibited.
5. **Internal APIs never appear here.** No YARP route targets `/internal/`. External calls to `/api/v1/notifications/email/**` are blocked at Gateway with 403 Forbidden.
6. **Gateway-local `/health`.** `Program.cs` maps its own `GET /health` endpoint, which takes precedence over `health-route`. Only the deeper probes proxy to CheckHeal.
7. **Webhook envelope bypass.** Third-party webhooks requiring flat responses (e.g. `/api/v1/wallets/vnpay/ipn`, `/api/v1/webhooks/ghn`) bypass `ResponseEnvelopeMiddleware` to return the downstream provider's native payload directly.

Commerce receives the optional `paymentMethod` query parameter on the auction-order payment route. The existing proxy carries the Stripe checkout URL.
