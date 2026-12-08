# Gateway

Part of the [FPT Software Nexus e-commerce backend](../README.md). Port **8080**.

The single entry point for the frontend, built on YARP. It validates JWTs, rate-limits sensitive routes, blocks identity spoofing, attaches the user's identity to forwarded requests, and merges every service's Swagger document. It has no database and no business logic.

## Contents
1. [Request pipeline](#1-request-pipeline)
2. [Run it](#2-run-it)
3. [Configuration](#3-configuration)
4. [Routes](#4-routes)
5. [Testing](#5-testing)
6. [Project layout](#6-project-layout)

## 1. Request pipeline

| Step | Middleware | What it does |
|---|---|---|
| 1 | `GlobalExceptionMiddleware` | Catches every error and returns `application/problem+json` with a `traceId` |
| 2 | `ClientContextMiddleware` | Blocks external requests that set `x-user-*` or `x-internal-service-key` headers themselves (403), and blocks `/api/v1/notifications/email/*` from outside |
| 3 | CORS | `AllowFrontend` policy with credentials for SignalR; restricted to `Cors:AllowedOrigins` when set |
| 4 | Authentication / Authorization | Validates the JWT Bearer token (issuer, audience, signature). A separate scheme lets AuctionService post notifications |
| 5 | `SensitiveRateLimitMiddleware` | Per-IP limits on sensitive routes (below). Counts in Redis, falls back to memory |
| 6 | `AdminAuthorizationGuardMiddleware` | `/api/v1/admin/*` and `/api/v1/auction-settlements` need the `admin`, `staff` or `administrator` role (401 when not logged in, 403 for the wrong role) |
| 7 | `IdempotencyGuardMiddleware` | For POST/PUT/PATCH with `Idempotency-Key`: an empty key or one over 128 characters returns 400 |
| 8 | `ResponseEnvelopeMiddleware` | Normalizes the response format |
| 9 | YARP | Attaches the user's identity as headers and forwards the request |

### Rate limits

| Route | Limit per IP |
|---|---|
| `POST /api/v1/auth/login` | 10 / 60 s |
| `POST /api/v1/auth/register` | 5 / 300 s |
| `POST /api/v1/auth/otp/verify` | 5 / 60 s |
| `POST /api/v1/auth/otp/resend` | 3 / 60 s |

Going over the limit returns `429` with `Retry-After`.

## 2. Run it

Start the other services first. The Gateway needs the shared network and Redis (see the [root README](../README.md#32-run-locally-with-docker)).

```powershell
cd Gateway
copy .env.example .env      # then fill in the values (section 3)
docker compose up -d --build
```

Check it: `curl http://localhost:8080/health`. Swagger for the whole system: `http://localhost:8080/swagger`; each service's document is proxied at `/swagger/downstream/{service}/swagger.json`.

Without Docker: `dotnet run --project Gateway`.

## 3. Configuration

Templates in this folder: `.env.example`, `.env.local.example`, `.env.server.example`. Docker Compose reads `.env` and maps each variable to the .NET setting on the left.

| .NET setting (container) | `.env` variable | Default |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Development` |
| `ASPNETCORE_URLS` | — | `http://+:8080` |
| `Jwt__Issuer` | `JWT_ISSUER` | `http://localhost:8001` |
| `Jwt__Audience` | `JWT_AUDIENCE` | `shoppingcart-api` |
| `Jwt__Signature` | `JWT_SIGNATURE` | **required** |
| `Redis__ConnectionString` | `REDIS_CONNECTION_STRING` | `redis:6379` |
| `InternalSecurity__ServiceKey` | `INTERNAL_SERVICE_SECRET` | dev value in compose; set your own |
| `ReverseProxy__Clusters__user-cluster__Destinations__user-service__Address` | `USERS_SERVICE_URL` | `http://user-service:8001` |
| `ReverseProxy__Clusters__catalog-cluster__Destinations__catalog-service__Address` | `CATALOG_SERVICE_URL` | `http://catalog-service:8002` |
| `ReverseProxy__Clusters__commerce-cluster__Destinations__commerce-service__Address` | `COMMERCE_SERVICE_URL` | `http://commerce-service:8003` |
| `ReverseProxy__Clusters__log-cluster__Destinations__log-service__Address` | `LOG_SERVICE_URL` | `http://log-service:8004` |
| `ReverseProxy__Clusters__auction-cluster__Destinations__auction-service__Address` | `AUCTION_SERVICE_URL` | `http://auction-service:8005` |
| `ReverseProxy__Clusters__fulfillment-cluster__Destinations__fulfillment-service__Address` | `FULFILLMENT_SERVICE_URL` | `http://fulfillment-service:8006` |
| `ReverseProxy__Clusters__notification-cluster__Destinations__notification-service__Address` | `NOTIFICATION_SERVICE_URL` | `http://notification-service:8007` |
| `ReverseProxy__Clusters__wallet-cluster__Destinations__wallet-service__Address` | `WALLET_SERVICE_URL` | `http://wallet-service:8008` |
| `ReverseProxy__Clusters__checkheal-cluster__Destinations__checkheal-service__Address` | `CHECKHEAL_SERVICE_URL` | `http://checkheal-service:8009` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `OTEL_EXPORTER_OTLP_ENDPOINT` | (empty) |

`JWT_SIGNATURE`, `JWT_ISSUER`, `JWT_AUDIENCE` and `REDIS_CONNECTION_STRING` are also read directly from the environment, so they work under those names on any host.

### Where the route table comes from

- Routes live under `ReverseProxy:Routes`.
- When `Gateway/appsettings.json` is absent (a fresh clone, or a Docker build from Git as on Render), the Gateway loads `appsettings.example.json`, the committed copy.
- A local `appsettings.json` takes precedence. After pulling new code, copy the `Routes` section from the example file, or delete the local file; otherwise new routes return 404.
- Cluster addresses in the file are `localhost` values; they are overridden by the `ReverseProxy__Clusters__...__Address` settings in the table above.

## 4. Routes

86 routes across 9 clusters, from `appsettings.example.json`. `/api/v1/internal/*` is deliberately not routed.

| Cluster | Destination | Address in the file |
|---|---|---|
| `user-cluster` | `user-service` | `http://localhost:8001` |
| `catalog-cluster` | `catalog-service` | `http://localhost:8002` |
| `commerce-cluster` | `commerce-service` | `http://localhost:8003` |
| `log-cluster` | `log-service` | `http://localhost:8004` |
| `auction-cluster` | `auction-service` | `http://localhost:8005` |
| `fulfillment-cluster` | `fulfillment-service` | `http://localhost:8006` |
| `notification-cluster` | `notification-service` | `http://localhost:8007` |
| `wallet-cluster` | `wallet-service` | `http://localhost:8008` |
| `checkheal-cluster` | `checkheal-service` | `http://localhost:8009` |

### user-cluster

| Route | Path | Methods |
|---|---|---|
| `auth-route` | `/api/v1/auth/{**catch-all}` | any |
| `user-me-route` | `/api/v1/me/{**catch-all}` | any |
| `users-route` | `/api/v1/users/{**catch-all}` | any |
| `sellers-route` | `/api/v1/sellers/{**catch-all}` | any |
| `admin-users-route` | `/api/v1/admin/users/{**catch-all}` | any |
| `admin-roles-route` | `/api/v1/admin/roles/{**catch-all}` | any |
| `admin-seller-registrations-route` | `/api/v1/admin/seller-registrations/{**catch-all}` | any |
| `admin-sellers-route` | `/api/v1/admin/sellers/{**catch-all}` | any |
| `admin-penalties-route` | `/api/v1/admin/penalties/{**catch-all}` | any |
| `admin-reports-route` | `/api/v1/admin/reports/{**catch-all}` | any |
| `reports-route` | `/api/v1/reports/{**catch-all}` | any |
| `admin-reviews-route` | `/api/v1/admin/reviews/{**catch-all}` | any |
| `admin-configs-route` | `/api/v1/admin/configs/{**catch-all}` | any |
| `reputation-route` | `/api/v1/reputation/{**catch-all}` | any |
| `reviews-route` | `/api/v1/reviews/{**catch-all}` | any |

### catalog-cluster

| Route | Path | Methods |
|---|---|---|
| `admin-product-reports-route` | `/api/v1/admin/reports/products/{**catch-all}` | any |
| `catalog-review-by-id-route` | `/api/v1/reviews/{id:guid}` | PUT, DELETE |
| `admin-product-reviews-moderate-route` | `/api/v1/admin/reviews/{id}/moderate` | any |
| `admin-product-reviews-list-route` | `/api/v1/admin/reviews` | GET |
| `categories-route` | `/api/v1/categories/{**catch-all}` | any |
| `products-route` | `/api/v1/products/{**catch-all}` | any |
| `variants-route` | `/api/v1/variants/{**catch-all}` | any |
| `images-route` | `/api/v1/images/{**catch-all}` | any |
| `seller-products-route` | `/api/v1/seller/products/{**catch-all}` | any |
| `admin-products-route` | `/api/v1/admin/products/{**catch-all}` | any |

### commerce-cluster

| Route | Path | Methods |
|---|---|---|
| `carts-route` | `/api/v1/carts/{**catch-all}` | any |
| `orders-route` | `/api/v1/orders/{**catch-all}` | any |
| `checkouts-route` | `/api/v1/checkouts/{**catch-all}` | any |
| `sub-orders-route` | `/api/v1/sub-orders/{**catch-all}` | any |
| `commerce-shipments-order-route` | `/api/v1/shipments/order/{**catch-all}` | any |
| `auction-orders-me-route` | `/api/v1/auction-orders/me` | GET |
| `auction-orders-seller-route` | `/api/v1/auction-orders/seller` | any |
| `auction-orders-route` | `/api/v1/auction-orders/{auctionOrderId:guid}/{**catch-all}` | any |
| `discounts-route` | `/api/v1/discounts/{**catch-all}` | any |
| `refunds-route` | `/api/v1/refunds/{**catch-all}` | any |
| `admin-platform-fee-route` | `/api/v1/admin/platform-fee/{**catch-all}` | any |
| `admin-commerce-orders-route` | `/api/v1/admin/orders/{**catch-all}` | any |
| `admin-commerce-suborders-route` | `/api/v1/admin/sub-orders/{**catch-all}` | any |
| `admin-buyer-refusal-penalties-route` | `/api/v1/admin/buyer-refusal-penalties/{**catch-all}` | any |
| `admin-refund-fund-cases-route` | `/api/v1/admin/refund-fund/{**catch-all}` | any |

### log-cluster

| Route | Path | Methods |
|---|---|---|
| `admin-audit-logs-route` | `/api/v1/admin/audit-logs/{**catch-all}` | any |
| `admin-audit-logs-root-route` | `/api/v1/admin/audit-logs` | any |
| `admin-security-alerts-route` | `/api/v1/admin/security-alerts/{**catch-all}` | any |
| `admin-security-alerts-root-route` | `/api/v1/admin/security-alerts` | any |
| `admin-system-health-route` | `/api/v1/admin/system-health` | any |
| `logs-route` | `/api/v1/logs/{**catch-all}` | any |

### auction-cluster

| Route | Path | Methods |
|---|---|---|
| `seller-auction-statistics-route` | `/api/v1/sellers/{sellerId}/auction-statistics` | any |
| `auction-me-bids-route` | `/api/v1/me/bids/{**catch-all}` | any |
| `auction-me-deposits-route` | `/api/v1/me/deposits/{**catch-all}` | any |
| `auction-me-auctions-route` | `/api/v1/me/auctions/{**catch-all}` | any |
| `auction-me-watchlist-route` | `/api/v1/me/watchlist/{**catch-all}` | any |
| `auction-seller-reserve-status-route` | `/api/v1/seller/reserve-status/{**catch-all}` | any |
| `auction-me-offers-route` | `/api/v1/me/auction-offers/{**catch-all}` | any |
| `auction-me-reports-route` | `/api/v1/me/auction-reports/{**catch-all}` | any |
| `auctions-route` | `/api/v1/auctions/{**catch-all}` | any |
| `admin-auction-configs-route` | `/api/v1/admin/auction-configs/{**catch-all}` | any |
| `seller-auctions-route` | `/api/v1/seller/auctions/{**catch-all}` | any |
| `auction-settlements-route` | `/api/v1/auction-settlements/{**catch-all}` | any |
| `admin-auctions-route` | `/api/v1/admin/auctions/{**catch-all}` | any |
| `admin-auction-reports-route` | `/api/v1/admin/auction-reports/{**catch-all}` | any |
| `auction-hub-route` | `/hubs/auctions/{**catch-all}` | any |

### notification-cluster

| Route | Path | Methods |
|---|---|---|
| `notification-hub-route` | `/hubs/notifications/{**catch-all}` | any |
| `auction-notification-auction-failed-route` | `/api/v1/notifications/auction-failed` | POST |
| `auction-notification-auction-cancelled-route` | `/api/v1/notifications/auction-cancelled` | POST |
| `auction-notification-auction-winner-offers-route` | `/api/v1/notifications/auction-winner-offers` | POST |
| `auction-notification-auction-outbids-route` | `/api/v1/notifications/auction-outbids` | POST |
| `auction-notification-auction-winners-route` | `/api/v1/notifications/auction-winners` | POST |
| `auction-notification-auction-order-payments-route` | `/api/v1/notifications/auction-order-payments` | POST |
| `notifications-route` | `/api/v1/notifications/{**catch-all}` | any |
| `admin-notifications-route` | `/api/v1/admin/notifications/{**catch-all}` | any |
| `admin-notifications-health-route` | `/api/v1/admin/health/{**catch-all}` | any |

### fulfillment-cluster

| Route | Path | Methods |
|---|---|---|
| `warehouses-route` | `/api/v1/warehouses/{**catch-all}` | any |
| `inventories-route` | `/api/v1/inventories/{**catch-all}` | any |
| `shipments-route` | `/api/v1/shipments/{**catch-all}` | any |
| `shipping-locations-route` | `/api/v1/shipping/locations/{**catch-all}` | any |
| `shipping-route` | `/api/v1/shipping/{**catch-all}` | any |
| `admin-fulfillment-route` | `/api/v1/admin/fulfillment/{**catch-all}` | any |
| `webhooks-ghn-route` | `/api/v1/webhooks/ghn/{**catch-all}` | any |
| `ghn-webhooks-direct-route` | `/webhooks/ghn/{**catch-all}` | any |
| `fulfillment-webhook-ghn-route` | `/api/v1/fulfillment/webhook/ghn/{**catch-all}` | any |
| `fulfillment-webhooks-ghn-route` | `/api/v1/fulfillment/webhooks/ghn/{**catch-all}` | any |
| `seller-orders-route` | `/api/v1/seller/orders/{**catch-all}` | any |

### wallet-cluster

| Route | Path | Methods |
|---|---|---|
| `wallets-route` | `/api/v1/wallets/{**catch-all}` | any |
| `admin-wallets-route` | `/api/v1/admin/wallets/{**catch-all}` | any |

### checkheal-cluster

| Route | Path | Methods |
|---|---|---|
| `healthcheck-route` | `/api/v1/healthcheck/{**catch-all}` | any |
| `health-route` | `/health/{**catch-all}` | any |

## 5. Testing

```powershell
dotnet test Gateway.sln
```

Test project: `Gateway.Tests`, with 65 test methods (`[Fact]`/`[Theory]`) in the source.

## 6. Project layout

| Path | Contents |
|---|---|
| `Gateway/Program.cs` | Pipeline setup |
| `Gateway/Authentication/` | JWT, and the dedicated scheme for AuctionService notifications |
| `Gateway/Middlewares/Global/` | Error handling, anti-spoofing, response envelope |
| `Gateway/Middlewares/Features/` | Rate limiting, admin guard, idempotency guard |
| `Gateway/Transforms/` | Identity propagation to forwarded requests |
| `Gateway/Extensions/` | Combined Swagger, OpenTelemetry |
| `Gateway/appsettings.example.json` | Committed route table and defaults |
| `Gateway.Tests/` | Automated tests (xUnit) |
| `Dockerfile` | Multi-stage build: `dotnet/sdk:8.0` → `aspnet:8.0` |
| `docker-compose.yml` | Runs the Gateway on the shared `nexus-network` |
| `docs/`, `specs/` | Design notes (some pages predate the current code) |
| `scripts/` | Helper scripts |
| `AGENTS.md`, `CLAUDE.md` | Instructions for AI coding agents |

