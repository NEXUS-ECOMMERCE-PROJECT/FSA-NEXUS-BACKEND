# CommerceService

Part of the [FPT Software Nexus e-commerce backend](../README.md). Port **8003**.

The heart of the purchase flow. Holds carts, prices orders, creates orders, and coordinates payment, shipping and refunds with the other services.

## Contents
1. [Responsibilities](#1-responsibilities)
2. [Run it](#2-run-it)
3. [Configuration](#3-configuration)
4. [API](#4-api)
5. [Background jobs](#5-background-jobs)
6. [Dependencies](#6-dependencies)
7. [Testing](#7-testing)
8. [Project layout](#8-project-layout)

## 1. Responsibilities

- Cart grouped by shop, with validation before checkout and guest-cart merging.
- Time-limited checkout quotes (items, shipping per shop, discounts).
- One `Order` splits into one `SubOrder` per shop. Sub-order states: `PendingPayment → Paid → SellerAccepted → Shipping → Shipped → Delivered → Completed`, plus `Cancelled`, `Expired`, `Refunded`, `Returning`.
- Seller discount codes with validation and best-code recommendation.
- Refunds, disputes, and orders created from auctions.
- Platform fee defaults to 5% (`PlatformFee:DefaultPercent`). A buyer who refuses delivery with a configured GHN reason code loses 5 reputation points.

## 2. Run it

### With Docker

The shared network must exist first (`docker network create nexus-network`). The full walkthrough is in the [root README](../README.md#32-run-locally-with-docker).

```powershell
cd CommerceService
copy .env.example .env      # then fill in the values (section 3)
docker compose up -d --build
```

Check it: `curl http://localhost:8003/health`.

### Local database (optional)

```powershell
docker compose -f docker-compose.db.yml up -d
```

This starts `nexus-postgres-commerce` with the database `commerce_db` (user `postgres`, password `postgres`), reachable on host port 5435 (`COMMERCE_DB_PORT`). From the service container, use:

```
Host=nexus-postgres-commerce;Port=5432;Database=commerce_db;Username=postgres;Password=postgres
```

### Without Docker

```powershell
dotnet run --project Commerce.Api
```

Configuration then comes from `appsettings.json` and `appsettings.Development.json`. Neither file is committed; create them from `appsettings.example.json` and `appsettings.Development.example.json`.

### Database migrations

The service applies its EF Core migrations automatically on startup.

### Swagger

Available at `http://localhost:8003/swagger` when `ASPNETCORE_ENVIRONMENT=Development` or `Swagger__Enabled=true`. The Gateway also merges this document into its own Swagger UI.

## 3. Configuration

Templates in this folder: `.env.example`, `.env.local.example`, `.env.server.example`. Docker Compose reads `.env` and maps each variable to the .NET setting on the left. On hosts without Compose (such as Render), set the .NET setting names directly.

| .NET setting (container) | `.env` variable | Default |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Development` |
| `ConnectionStrings__DefaultConnection` | `COMMERCE_DB_CONNECTION` | **required** |
| `WALLET_SERVICE_URL` | `WALLET_SERVICE_URL` | `http://wallet-service:8008` |
| `CATALOG_SERVICE_URL` | `CATALOG_SERVICE_URL` | `http://catalog-service:8002` |
| `FULFILLMENT_SERVICE_URL` | `FULFILLMENT_SERVICE_URL` | `http://fulfillment-service:8006` |
| `USER_SERVICE_URL` | `USER_SERVICE_URL` | `http://user-service:8001` |
| `AUCTION_SERVICE_URL` | `AUCTION_SERVICE_URL` | `http://auction-service:8005` |
| `NOTIFICATION_SERVICE_URL` | `NOTIFICATION_SERVICE_URL` | `http://notification-service:8007` |
| `Notification__Enabled` | `NOTIFICATION_ENABLED` | `true` |
| `DeliveryFailure__BuyerRefusedReasonCodes` | `DELIVERY_FAILURE_REFUSED_CODES` | `GHN-DCD0A8,GHN-DCD1A5` |
| `DeliveryFailure__BuyerRefusalScoreDelta` | `DELIVERY_FAILURE_SCORE_DELTA` | `-5` |
| `DeliveryFailure__TableVersion` | `DELIVERY_FAILURE_TABLE_VERSION` | `ghn-docs-2026-11-25` |
| `InternalSecurity__ServiceKey` | `INTERNAL_SERVICE_SECRET` | (empty) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `OTEL_EXPORTER_OTLP_ENDPOINT` | (empty) |

Required: `COMMERCE_DB_CONNECTION`. Compose refuses to start without it.

`.env`, `appsettings.json` and `appsettings.Development.json` hold real secrets and are ignored by Git. Keep `JWT_*` and `INTERNAL_SERVICE_SECRET` identical across services.

## 4. API

88 endpoints in 11 controllers, 8 of them internal (`/internal/`). Public routes are reached through the Gateway at `http://localhost:8080`; internal routes are only for other services.

**Internal security.** The global `InternalServiceAuthMiddleware` is switched off (its registration in `Program.cs` is commented out). A few internal endpoints, such as the audit-log routes, still check `X-Internal-Service-Key` themselves; the rest accept calls without the key. The Gateway does not route `/api/v1/internal/*`, so these endpoints are only reachable from inside the network.

### AdminBuyerRefusalPenalties

`Commerce.Api/Controllers/Admin/AdminBuyerRefusalPenaltiesController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/admin/buyer-refusal-penalties/{subOrderId:guid}/revoke` |

### AdminPlatformFee

`Commerce.Api/Controllers/Admin/AdminPlatformFeeController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/platform-fee` |
| PUT | `/api/v1/admin/platform-fee` |

### AdminRefundFundCases

`Commerce.Api/Controllers/Admin/AdminRefundFundCasesController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/refund-fund/cases` |
| POST | `/api/v1/admin/refund-fund/cases` |
| POST | `/api/v1/admin/refund-fund/cases/{subOrderId:guid}/approve` |
| POST | `/api/v1/admin/refund-fund/cases/{subOrderId:guid}/retry` |
| POST | `/api/v1/admin/refund-fund/cases/{subOrderId:guid}/resolve` |

### InternalAuditLogs

`Commerce.Api/Controllers/Internal/InternalAuditLogsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/audit-logs/unsynced` |
| POST | `/api/v1/internal/audit-logs/mark-synced` |

### InternalReconciliation

`Commerce.Api/Controllers/Internal/InternalReconciliationController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/reconciliation/orders` |
| GET | `/api/v1/internal/reconciliation/legacy-settlement-classes` |

### AuctionOrders

`Commerce.Api/Controllers/Public/AuctionOrdersController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/auction-orders/settlement` |
| PUT | `/api/v1/auction-orders/{auctionOrderId:guid}/shipping` |
| POST | `/api/v1/auction-orders/{auctionOrderId:guid}/pay` |
| POST | `/api/v1/auction-orders/{auctionOrderId:guid}/accept` |
| POST | `/api/v1/auction-orders/{auctionOrderId:guid}/reject` |
| POST | `/api/v1/auction-orders/{auctionOrderId:guid}/confirm-receipt` |
| GET | `/api/v1/auction-orders/me` |
| GET | `/api/v1/admin/sub-orders/auction-orders` |
| GET | `/api/v1/auction-orders/{auctionOrderId:guid}` |
| GET | `/api/v1/internal/auction-orders/{orderId:guid}/notification-snapshot` |
| GET | `/api/v1/auction-orders/seller` |
| PATCH | `/api/v1/auction-orders/{auctionOrderId:guid}/shipping-address` |
| GET | `/api/v1/auction-orders/{id:guid}/shipments/timeline` |
| POST | `/api/v1/auction-orders/{id:guid}/cancel` |
| POST | `/api/v1/auction-orders/{id:guid}/shipments/retry` |

### Carts

`Commerce.Api/Controllers/Public/CartsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/carts/me` |
| GET | `/api/v1/carts/me/summary` |
| GET | `/api/v1/carts/me/grouped` |
| POST | `/api/v1/carts/me/items` |
| PATCH | `/api/v1/carts/me/items/{cartItemId:guid}` |
| PATCH | `/api/v1/carts/me/items/{cartItemId:guid}/variant` |
| DELETE | `/api/v1/carts/me/items/{cartItemId:guid}` |
| POST | `/api/v1/carts/me/items:bulk-remove` |
| DELETE | `/api/v1/carts/me/clear` |
| POST | `/api/v1/carts/me/calculate` |
| POST | `/api/v1/carts/me/validate` |
| POST | `/api/v1/carts/me/merge` |
| POST | `/api/v1/carts/me/cleanup-checked-out` |
| GET | `/api/v1/carts/active` |

### Discounts

`Commerce.Api/Controllers/Public/DiscountsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/discounts/available` |
| POST | `/api/v1/discounts/validate` |
| POST | `/api/v1/discounts/recommend` |
| POST | `/api/v1/discounts` |
| GET | `/api/v1/discounts` |
| GET | `/api/v1/discounts/{discountId:guid}` |
| PUT | `/api/v1/discounts/{discountId:guid}` |
| PATCH | `/api/v1/discounts/{discountId:guid}/status` |
| DELETE | `/api/v1/discounts/{discountId:guid}` |

### OrderShippingExpenses

`Commerce.Api/Controllers/Public/OrderShippingExpensesController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/sub-orders/shipping-expenses` |

### Orders

`Commerce.Api/Controllers/Public/OrdersController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/checkouts/quote` |
| POST | `/api/v1/checkouts/quote/{quoteId:guid}/recalculate` |
| GET | `/api/v1/internal/orders/dispute-eligibility` |
| POST | `/api/v1/internal/sub-orders/{subOrderId:guid}/dispute-refund` |
| POST | `/api/v1/orders` |
| GET | `/api/v1/orders/{orderId:guid}` |
| GET | `/api/v1/orders` |
| GET | `/api/v1/sub-orders` |
| GET | `/api/v1/sub-orders/{subOrderId:guid}` |
| POST | `/api/v1/sub-orders/{subOrderId:guid}/accept` |
| POST | `/api/v1/sub-orders/{subOrderId:guid}/reject` |
| POST | `/api/v1/orders/{orderId:guid}/accept` |
| POST | `/api/v1/orders/{orderId:guid}/reject` |
| GET | `/api/v1/orders/{orderId:guid}/shipments` |
| GET | `/api/v1/shipments/order/{orderId:guid}` |
| POST | `/api/v1/orders/{orderId:guid}/complete` |
| POST | `/api/v1/sub-orders/{subOrderId:guid}/confirm-receipt` |
| POST | `/api/v1/sub-orders/{subOrderId:guid}/cancel` |
| POST | `/api/v1/sub-orders/{subOrderId:guid}/refund` |
| GET | `/api/v1/internal/review-eligibility` |
| POST | `/api/v1/sub-orders/{subOrderId:guid}/delivery-status` |
| POST | `/api/v1/sub-orders/{subOrderId:guid}/dispute-refund` |
| POST | `/api/v1/sub-orders/{subOrderId:guid}/shipments/retry` |
| GET | `/api/v1/sub-orders/{subOrderId:guid}/shipments/timeline` |
| POST | `/api/v1/orders/{orderId:guid}/pay` |
| GET | `/api/v1/orders/{orderId:guid}/refunds` |
| GET | `/api/v1/sub-orders/{subOrderId:guid}/financial-breakdown` |
| GET | `/api/v1/orders/buyer/{buyerId:guid}` |
| PATCH | `/api/v1/sub-orders/{subOrderId:guid}/shipping-address` |
| PATCH | `/api/v1/orders/{orderId:guid}/shipping-address` |
| GET | `/api/v1/admin/orders` |
| GET | `/api/v1/admin/sub-orders` |
| GET | `/api/v1/admin/sub-orders/revenue-summary` |

### Refunds

`Commerce.Api/Controllers/Public/RefundsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/refunds` |
| GET | `/api/v1/refunds/{id:guid}` |
| POST | `/api/v1/refunds/{id:guid}/approve` |
| POST | `/api/v1/refunds/{id:guid}/reject` |

## 5. Background jobs

| Worker | What it does |
|---|---|
| `PaymentTimeoutWorker` | Cancels orders past their payment deadline, releases stock, retries failed refunds |
| `DeliveredAutoCompleteWorker` | Completes delivered sub-orders after 3 days if the buyer has not confirmed |
| `SettlementRetryWorker` | Retries seller payouts and returns voucher subsidies for cancelled sub-orders |
| `AuctionFinancialRetryWorker` | Retries the payment steps of auction orders |
| `AuctionCallbackRetryWorker` | Retries reporting results back to AuctionService |
| `NotificationOutboxWorker` | Sends queued notifications to NotificationService |

## 6. Dependencies

| Calls | For |
|---|---|
| WalletService | Payment, holds, payouts, refunds |
| CatalogService | Prices and SKU status |
| FulfillmentService | Stock reservations, shipping quotes, waybills |
| UserService | Addresses and reputation |
| AuctionService | Auction results |
| NotificationService | Notifications |

Service addresses come from the `*_SERVICE_URL` variables in section 3. Inside Docker they default to container names, such as `http://user-service:8001`.

## 7. Testing

```powershell
dotnet test Commerce.sln
```

Test projects: `tests`. The source contains 653 test methods (`[Fact]`/`[Theory]`); a `[Theory]` can run several cases.

## 8. Project layout

| Path | Contents |
|---|---|
| `AGENTS.md` | Instructions for AI coding agents |
| `CLAUDE.md` | Instructions for AI coding agents |
| `Commerce.Api/` | ASP.NET Core host: controllers, middleware, background workers, `Program.cs`, appsettings templates |
| `Commerce.Application/` | Use cases, DTOs and interfaces; no infrastructure dependencies |
| `Commerce.Domain/` | Entities, enums and pure business rules |
| `Commerce.Infrastructure/` | EF Core `DbContext`, migrations, typed HttpClients for other services |
| `Commerce.sln` | Solution file |
| `Directory.Build.props` | Shared MSBuild settings |
| `docker-compose.db.yml` | Optional local PostgreSQL |
| `docker-compose.yml` | Runs the service on the shared `nexus-network` |
| `Dockerfile` | Multi-stage build: `dotnet/sdk:8.0` → `aspnet:8.0` |
| `docs/` | Detailed API notes and plans (some pages predate the current code) |
| `specs/` | Design specifications (some pages predate the current code) |
| `tests/` | Test projects: `Commerce.UnitTests` |

Dependencies point one way: `Api → Application → Domain`. `Infrastructure` implements the interfaces declared in `Application`.

