# AuctionService

Part of the [FPT Software Nexus e-commerce backend](../README.md). Port **8005**.

Runs auctions end to end: approval, deposits, real-time bidding, buy-now, winners, second-chance offers and reserve prices.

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

- Auction states: `Draft`, `PendingApproval`, `Scheduled`, `Running`, `Ended`, `Settled`, `Failed`, `Cancelled`.
- Sellers need at least 60 reputation points to create an auction.
- Bidders place a deposit (held by WalletService) before bidding.
- When the winner backs out, the next-highest bidder gets a second-chance offer. When the final price is below the reserve, the seller decides whether to sell.
- Real time: SignalR hub at `/hubs/auctions`. `JoinAuction(auctionId)` joins the `auction:{id}` group; `LeaveAuction` leaves it.

## 2. Run it

### With Docker

The shared network must exist first (`docker network create nexus-network`). The full walkthrough is in the [root README](../README.md#32-run-locally-with-docker).

```powershell
cd AuctionService
copy .env.example .env      # then fill in the values (section 3)
docker compose up -d --build
```

Check it: `curl http://localhost:8005/health`.

### Local database (optional)

```powershell
docker compose -f docker-compose.db.yml up -d
```

This starts `nexus-postgres-auction` with the database `auction_db` (user `postgres`, password `postgres`), reachable on host port 5437 (`AUCTION_DB_PORT`). From the service container, use:

```
Host=nexus-postgres-auction;Port=5432;Database=auction_db;Username=postgres;Password=postgres
```

### Without Docker

```powershell
dotnet run --project Auction.Api
```

Configuration then comes from `appsettings.json` and `appsettings.Development.json`. Neither file is committed; create them from `appsettings.example.json` and `appsettings.Development.example.json`.

### Database migrations

The service applies its EF Core migrations automatically on startup.

### Swagger

Available at `http://localhost:8005/swagger` when `ASPNETCORE_ENVIRONMENT=Development` or `Swagger__Enabled=true`. The Gateway also merges this document into its own Swagger UI.

## 3. Configuration

Templates in this folder: `.env.example`, `.env.local.example`, `.env.server.example`. Docker Compose reads `.env` and maps each variable to the .NET setting on the left. On hosts without Compose (such as Render), set the .NET setting names directly.

| .NET setting (container) | `.env` variable | Default |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Development` |
| `ConnectionStrings__DefaultConnection` | `AUCTION_DB_CONNECTION` | **required** |
| `InternalSecurity__ServiceKey` | `INTERNAL_SERVICE_SECRET` | dev value in compose; set your own |
| `Catalog__BaseUrl` | `CATALOG_SERVICE_URL` | `http://catalog-service:8002` |
| `User__BaseUrl` | `USER_SERVICE_URL` | falls back to `USERS_SERVICE_URL`, then `http://user-service:8001` |
| `Wallet__BaseUrl` | `WALLET_SERVICE_URL` | `http://wallet-service:8008` |
| `Commerce__Enabled` | `COMMERCE_ENABLED` | `true` |
| `Commerce__BaseUrl` | `COMMERCE_SERVICE_URL` | `http://commerce-service:8003` |
| `Notification__Enabled` | `NOTIFICATION_ENABLED` | `true` |
| `Notification__BaseUrl` | `NOTIFICATION_BASE_URL` | falls back to `GATEWAY_URL`, then `http://notification-service:8007` |
| `Deposit__CallbackBaseUrl` | `DEPOSIT_CALLBACK_BASE_URL` | `http://auction-service:8005` |
| `Deposit__AllowedReturnUrlHosts__0` | `DEPOSIT_ALLOWED_RETURN_URL_HOST_0` | `localhost` |
| `AdminTimeControls__Enabled` | `ADMIN_TIME_CONTROLS_ENABLED` | `true` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `OTEL_EXPORTER_OTLP_ENDPOINT` | (empty) |

Required: `AUCTION_DB_CONNECTION`. Compose refuses to start without it.

`.env`, `appsettings.json` and `appsettings.Development.json` hold real secrets and are ignored by Git. Keep `JWT_*` and `INTERNAL_SERVICE_SECRET` identical across services.

## 4. API

75 endpoints in 8 controllers, 11 of them internal (`/internal/`). Public routes are reached through the Gateway at `http://localhost:8080`; internal routes are only for other services.

**Internal security.** The global `InternalServiceAuthMiddleware` is switched off, but every internal controller still requires `X-Internal-Service-Key`: `InternalAuctionsController` and `InternalDepositsController` through the `RequireInternalServiceKey` attribute, the audit-log and reconciliation controllers by checking the header in code. Outgoing calls send the key from `InternalSecurity:ServiceKey`.

### InternalAuctions

`Auction.Api/Controllers/Internal/InternalAuctionsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/auctions/status` |
| GET | `/internal/v1/auctions/status` |
| GET | `/api/v1/internal/auctions/{auctionId}/summary` |
| GET | `/internal/v1/auctions/{auctionId}/summary` |
| GET | `/api/v1/internal/auctions/{id:guid}/settlement` |
| GET | `/api/v1/internal/auction-settlements` |
| POST | `/api/v1/internal/auctions/{id:guid}/settlement/payment-status` |
| POST | `/api/v1/auctions/{id:guid}/settlement/payment-status` |

### InternalAuditLogs

`Auction.Api/Controllers/Internal/InternalAuditLogsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/audit-logs/unsynced` |
| POST | `/api/v1/internal/audit-logs/mark-synced` |

### InternalDeposits

`Auction.Api/Controllers/Internal/InternalDepositsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/internal/deposits/{depositId:guid}/authorization-result` |

### InternalReconciliation

`Auction.Api/Controllers/Internal/InternalReconciliationController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/reconciliation/deposits` |

### AuctionConfigs

`Auction.Api/Controllers/Public/AuctionConfigsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/auction-configs` |
| GET | `/api/v1/admin/auction-configs/{configKey}/history` |
| PUT | `/api/v1/admin/auction-configs` |
| GET | `/api/v1/admin/auction-configs/deposit-policy` |
| PUT | `/api/v1/admin/auction-configs/deposit-policy` |

### Auctions

`Auction.Api/Controllers/Public/AuctionsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/auctions` |
| GET | `/api/v1/me/auctions` |
| GET | `/api/v1/auctions/{id:guid}` |
| POST | `/api/v1/auctions` |
| PUT | `/api/v1/auctions/{id:guid}` |
| POST | `/api/v1/auctions/{id:guid}/cancel` |
| POST | `/api/v1/auctions/{id:guid}/recreate` |
| GET | `/api/v1/auctions/{id:guid}/status-history` |
| GET | `/api/v1/auctions/{id:guid}/result` |
| GET | `/api/v1/auctions/{id:guid}/second-chance/me` |
| GET | `/api/v1/seller/auctions` |
| GET | `/api/v1/seller/auctions/{id:guid}` |
| GET | `/api/v1/seller/auctions/{id:guid}/participants` |
| GET | `/api/v1/seller/auctions/{id:guid}/bids` |
| GET | `/api/v1/seller/auctions/{id:guid}/pricing` |
| GET | `/api/v1/sellers/{sellerId:guid}/auction-statistics` |
| GET | `/api/v1/sellers/{sellerId:guid}/auction-history` |
| POST | `/api/v1/auctions/{auctionId:guid}/winner-offers/{offerId:guid}/accept` |
| POST | `/api/v1/auctions/{auctionId:guid}/winner-offers/{offerId:guid}/decline` |
| POST | `/api/v1/auctions/{id:guid}/second-chance/accept` |
| POST | `/api/v1/auctions/{id:guid}/second-chance/decline` |
| GET | `/api/v1/me/auction-offers` |
| GET | `/api/v1/admin/auctions` |
| GET | `/api/v1/admin/auctions/attention-required` |
| GET | `/api/v1/auction-settlements` |
| POST | `/api/v1/admin/auctions/{id:guid}/sync/retry` |
| POST | `/api/v1/admin/auctions/{auctionId:guid}/bids/{bidId:guid}/invalidate` |
| POST | `/api/v1/admin/auctions/{id:guid}/approve` |
| POST | `/api/v1/admin/auctions/{id:guid}/reject` |
| POST | `/api/v1/admin/auctions/{id:guid}/force-cancel` |
| GET | `/api/v1/admin/auctions/{id:guid}/saga` |
| PATCH | `/api/v1/admin/auctions/{id:guid}/schedule` |
| PATCH | `/api/v1/admin/auctions/{id:guid}/settlement-deadlines` |
| POST | `/api/v1/auctions/{id:guid}/watch` |
| DELETE | `/api/v1/auctions/{id:guid}/watch` |
| GET | `/api/v1/me/watchlist` |
| POST | `/api/v1/auctions/{id:guid}/reports` |
| GET | `/api/v1/me/auction-reports` |
| GET | `/api/v1/admin/auction-reports` |
| POST | `/api/v1/admin/auctions/{id:guid}/reports/dismiss` |
| GET | `/api/v1/admin/bidders/{bidderId:guid}/auctions` |
| POST | `/api/v1/auctions/{id:guid}/buy-now` |
| POST | `/api/v1/auctions/{id:guid}/cancel-payment` |
| POST | `/api/v1/auctions/{id:guid}/reserve-approval/accept` |
| POST | `/api/v1/auctions/{id:guid}/reserve-approval/decline` |
| GET | `/api/v1/seller/reserve-status` |
| GET | `/api/v1/auctions/seller-preflight` |

### Bids

`Auction.Api/Controllers/Public/BidsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/auctions/{auctionId:guid}/bids` |
| GET | `/api/v1/admin/auctions/{auctionId:guid}/bidders/{bidderId:guid}/bids` |
| GET | `/api/v1/seller/auctions/{auctionId:guid}/bidders/{bidderId:guid}/bids` |
| GET | `/api/v1/me/bids` |
| POST | `/api/v1/auctions/{auctionId:guid}/bids` |

### Deposits

`Auction.Api/Controllers/Public/DepositsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/me/deposits` |
| GET | `/api/v1/auctions/{auctionId:guid}/deposit-requirement` |
| POST | `/api/v1/auctions/{auctionId:guid}/deposits` |
| GET | `/api/v1/auctions/{auctionId:guid}/deposits/me` |
| GET | `/api/v1/admin/auctions/{auctionId:guid}/deposits` |
| POST | `/api/v1/admin/auctions/{auctionId:guid}/deposits/reconcile` |

## 5. Background jobs

| Worker | What it does |
|---|---|
| `AuctionLifecycleWorker` | Every 5 seconds (`AuctionLifecycle:IntervalSeconds`, 1–300): moves auctions `Scheduled → Running` and `Running → Ended/Failed`, and closes expired winner offers. Each auction runs in its own scope |
| `CatalogSync` | Background sync with CatalogService |
| `CommerceSync` | Background sync with CommerceService |
| `NotificationDispatcher` | Sends queued notifications |

## 6. Dependencies

| Calls | For |
|---|---|
| CatalogService | Lock products, mark them as sold |
| UserService | Bid eligibility, reputation, violations |
| WalletService | Hold and release deposits |
| CommerceService | Create the winner's order |
| NotificationService | Notifications |

Service addresses come from the `*_SERVICE_URL` variables in section 3. Inside Docker they default to container names, such as `http://user-service:8001`.

## 7. Testing

```powershell
dotnet test Auction.sln
```

Test projects: `Auction.Tests`. The source contains 70 test methods (`[Fact]`/`[Theory]`); a `[Theory]` can run several cases.

## 8. Project layout

| Path | Contents |
|---|---|
| `AGENTS.md` | Instructions for AI coding agents |
| `Auction.Api/` | ASP.NET Core host: controllers, middleware, background workers, `Program.cs`, appsettings templates |
| `Auction.Application/` | Use cases, DTOs and interfaces; no infrastructure dependencies |
| `Auction.Domain/` | Entities, enums and pure business rules |
| `Auction.Infrastructure/` | EF Core `DbContext`, migrations, typed HttpClients for other services |
| `Auction.sln` | Solution file |
| `Auction.Tests/` | Automated tests (xUnit) |
| `CLAUDE.md` | Instructions for AI coding agents |
| `docker-compose.db.yml` | Optional local PostgreSQL |
| `docker-compose.yml` | Runs the service on the shared `nexus-network` |
| `Dockerfile` | Multi-stage build: `dotnet/sdk:8.0` → `aspnet:8.0` |
| `docs/` | Detailed API notes and plans (some pages predate the current code) |
| `PR_DESCRIPTION.md` | Description of an earlier pull request |
| `REALTIME_BIDDING.md` | Notes on real-time bidding |
| `specs/` | Design specifications (some pages predate the current code) |

Dependencies point one way: `Api → Application → Domain`. `Infrastructure` implements the interfaces declared in `Application`.

