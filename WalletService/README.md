# WalletService

Part of the [FPT Software Nexus e-commerce backend](../README.md). Port **8008**.

Holds and moves money: wallets, holds, Stripe top-ups, withdrawals, transfers, order payments and seller payouts, all recorded in a double-entry ledger.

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

- Every transaction produces balanced debit and credit entries; Admins can view the journal, trial balance and cash flow.
- Holds back auction deposits and order payments until they are captured, released or refunded.
- Top-ups through Stripe Checkout, confirmed by `POST /api/v1/wallets/stripe/webhooks` and reconciled in the background.
- Withdrawals to bank accounts with Admin approval.
- Admin tools: freeze and unfreeze wallets, balance adjustments, refund fund, voucher subsidy budgets, platform revenue, reconciliation runs and findings.

## 2. Run it

### With Docker

The shared network must exist first (`docker network create nexus-network`). The full walkthrough is in the [root README](../README.md#32-run-locally-with-docker).

```powershell
cd WalletService
copy .env.example .env      # then fill in the values (section 3)
docker compose up -d --build
```

Check it: `curl http://localhost:8008/health`.

### Local database (optional)

```powershell
docker compose -f docker-compose.db.yml up -d
```

This starts `nexus-postgres-wallet` with the database `wallet_db` (user `postgres`, password `postgres`), reachable on host port 5440 (`WALLET_DB_PORT`). From the service container, use:

```
Host=nexus-postgres-wallet;Port=5432;Database=wallet_db;Username=postgres;Password=postgres
```

### Without Docker

```powershell
dotnet run --project Wallet.Api
```

Configuration then comes from `appsettings.json` and `appsettings.Development.json`. Neither file is committed; create them from `appsettings.example.json` and `appsettings.Development.example.json`.

### Database migrations

The service applies its EF Core migrations automatically on startup.

### Swagger

Available at `http://localhost:8008/swagger` when `ASPNETCORE_ENVIRONMENT=Development` or `Swagger__Enabled=true`. The Gateway also merges this document into its own Swagger UI.

## 3. Configuration

Templates in this folder: `.env.example`. Docker Compose reads `.env` and maps each variable to the .NET setting on the left. On hosts without Compose (such as Render), set the .NET setting names directly.

| .NET setting (container) | `.env` variable | Default |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Development` |
| `ConnectionStrings__DefaultConnection` | `WALLET_CONNECTION_STRING` | falls back to `WALLET_DB_CONNECTION` |
| `VnPay__TmnCode` | `VNPAY_TMN_CODE` | (empty) |
| `VnPay__HashSecret` | `VNPAY_HASH_SECRET` | (empty) |
| `VnPay__PaymentUrl` | `VNPAY_PAYMENT_URL` | `https://sandbox.vnpayment.vn/paymentv2/vpcpay.html` |
| `VnPay__ReturnUrl` | `VNPAY_RETURN_URL` | `https://localhost:8080/api/v1/wallets/vnpay/return` |
| `VnPay__Version` | `VNPAY_VERSION` | `2.1.0` |
| `Stripe__SecretKey` | `STRIPE_SECRET_KEY` | (empty) |
| `Stripe__WebhookSecret` | `STRIPE_WEBHOOK_SECRET` | (empty) |
| `Stripe__SuccessUrl` | `STRIPE_SUCCESS_URL` | (empty) |
| `Stripe__CancelUrl` | `STRIPE_CANCEL_URL` | (empty) |
| `InternalSecurity__ServiceKey` | `INTERNAL_SERVICE_SECRET` | **required** |
| `InternalSecurity__AuctionServiceKey` | `INTERNAL_SERVICE_SECRET` | **required** |
| `NOTIFICATION_SERVICE_URL` | `NOTIFICATION_SERVICE_URL` | `http://notification-service:8007` |
| `Services__Notification__ServiceKey` | `NOTIFICATION_SERVICE_KEY` | (empty) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `OTEL_EXPORTER_OTLP_ENDPOINT` | (empty) |
| `ReleaseFeatures__OrderRefundEnabled` | `ORDER_REFUND_ENABLED` | `true` |
| `ReleaseFeatures__LegacyCommerceCreditsEnabled` | `LEGACY_COMMERCE_CREDITS_ENABLED` | `false` |
| `ReleaseFeatures__LegacyCommerceSettlementEnabled` | `LEGACY_COMMERCE_SETTLEMENT_ENABLED` | `true` |

Required: `INTERNAL_SERVICE_SECRET`. Compose refuses to start without them.

`.env`, `appsettings.json` and `appsettings.Development.json` hold real secrets and are ignored by Git. Keep `JWT_*` and `INTERNAL_SERVICE_SECRET` identical across services.

## 4. API

90 endpoints in 2 controllers, 23 of them internal (`/internal/`). Public routes are reached through the Gateway at `http://localhost:8080`; internal routes are only for other services.

**Internal security.** There is no global middleware. Internal actions are protected individually with the `RequireInternalServiceKey` and `RequireAuctionServiceKey` attributes. `INTERNAL_SERVICE_SECRET` is required; the container refuses to start without it.

### AdminWallets

`Wallet.Api/Controllers/Public/AdminWalletsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/wallets` |
| GET | `/api/v1/admin/wallets/withdrawals` |
| GET | `/api/v1/admin/wallets/withdrawals/{id:guid}/history` |
| PATCH | `/api/v1/admin/wallets/withdrawals/{id:guid}` |
| GET | `/api/v1/admin/wallets/ledger` |
| GET | `/api/v1/admin/wallets/reconciliation` |
| GET | `/api/v1/admin/wallets/ledger/status` |
| GET | `/api/v1/admin/wallets/ledger/journal` |
| GET | `/api/v1/admin/wallets/ledger/trial-balance` |
| GET | `/api/v1/admin/wallets/ledger/cash-flow` |
| GET | `/api/v1/admin/wallets/platform-revenue` |
| GET | `/api/v1/admin/wallets/refund-fund` |
| POST | `/api/v1/admin/wallets/refund-fund/deposits` |
| GET | `/api/v1/admin/wallets/subsidy-budgets` |
| POST | `/api/v1/admin/wallets/subsidy-budgets` |
| POST | `/api/v1/admin/wallets/subsidy-budgets/{budgetId:guid}/approve` |
| POST | `/api/v1/admin/wallets/subsidy-budgets/{budgetId:guid}/close` |
| PUT | `/api/v1/admin/wallets/ledger/shadow` |
| POST | `/api/v1/admin/wallets/ledger/backfill` |
| POST | `/api/v1/admin/wallets/reconciliation/runs` |
| GET | `/api/v1/admin/wallets/reconciliation/runs` |
| GET | `/api/v1/admin/wallets/reconciliation/runs/{id:guid}` |
| GET | `/api/v1/admin/wallets/reconciliation/findings` |
| GET | `/api/v1/admin/wallets/reconciliation/findings/{id:guid}` |
| PATCH | `/api/v1/admin/wallets/reconciliation/findings/{id:guid}` |
| POST | `/api/v1/admin/wallets/{userId:guid}/adjustments` |
| GET | `/api/v1/admin/wallets/{userId:guid}` |
| POST | `/api/v1/admin/wallets/{userId:guid}/freeze` |
| POST | `/api/v1/admin/wallets/{userId:guid}/unfreeze` |
| GET | `/api/v1/admin/wallets/holds` |
| GET | `/api/v1/admin/wallets/{userId:guid}/holds` |
| GET | `/api/v1/admin/wallets/stripe/reconciliation-required` |
| POST | `/api/v1/admin/wallets/stripe/attempts/{attemptId:guid}/resolve` |
| POST | `/api/v1/admin/wallets/stripe/reconcile-pending` |

### Wallets

`Wallet.Api/Controllers/Public/WalletsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/wallets/me` |
| POST | `/api/v1/wallets/holds` |
| POST | `/api/v1/wallets/holds/{holdId:guid}/release` |
| POST | `/api/v1/wallets/holds/{holdId:guid}/capture` |
| POST | `/api/v1/wallets/holds/{holdId:guid}/refund-captured` |
| GET | `/api/v1/wallets/holds/{holdId:guid}` |
| GET | `/api/v1/wallets/holds/by-reference/{referenceType}/{referenceId}` |
| GET | `/api/v1/wallets/me/holds` |
| POST | `/api/v1/wallets/topups/stripe` |
| POST | `/api/v1/wallets/withdrawals` |
| GET | `/api/v1/wallets/withdrawals` |
| GET | `/api/v1/wallets/withdrawals/{id:guid}` |
| POST | `/api/v1/wallets/withdrawals/{id:guid}/cancel` |
| GET | `/api/v1/wallets/bank-accounts` |
| POST | `/api/v1/wallets/bank-accounts` |
| PATCH | `/api/v1/wallets/bank-accounts/{id:guid}` |
| PATCH | `/api/v1/wallets/bank-accounts/{id:guid}/default` |
| DELETE | `/api/v1/wallets/bank-accounts/{id:guid}` |
| POST | `/api/v1/wallets/transfers` |
| GET | `/api/v1/wallets/transactions` |
| GET | `/api/v1/wallets/transactions/{id:guid}` |
| POST | `/api/v1/wallets/stripe/webhooks` |
| GET | `/api/v1/wallets/topups` |
| POST | `/api/v1/wallets/topups/{id:guid}/resume` |
| GET | `/api/v1/wallets/topups/{id:guid}` |
| POST | `/api/v1/wallets/checkout/direct` |
| POST | `/api/v1/wallets/checkout/direct/{orderId:guid}/resume` |
| POST | `/api/v1/wallets/checkout/direct/{orderId:guid}/cancel` |
| GET | `/api/v1/wallets/checkout/direct/{orderId}` |
| POST | `/api/v1/wallets/orders/{orderId:guid}/payment` |
| POST | `/api/v1/internal/wallets/refund-fund/sub-orders/{subOrderId:guid}/payout` |
| POST | `/api/v1/wallets/sub-orders/{subOrderId:guid}/settle` |
| POST | `/api/v1/wallets/orders/{orderId:guid}/refund` |
| POST | `/api/v1/wallets/sub-orders/{subOrderId:guid}/refund` |
| GET | `/api/v1/internal/audit-logs/unsynced` |
| POST | `/api/v1/internal/audit-logs/mark-synced` |
| GET | `/api/v1/internal/wallets/{userId:guid}` |
| POST | `/api/v1/internal/wallets/freeze-purchase` |
| POST | `/api/v1/internal/wallets/unfreeze-purchase` |
| POST | `/api/v1/internal/wallets/orders/{orderId:guid}/payment` |
| POST | `/api/v1/internal/wallets/sub-orders/{subOrderId:guid}/settle` |
| POST | `/api/v1/internal/wallets/order-settlements` |
| POST | `/api/v1/internal/wallets/sub-orders/{subOrderId:guid}/subsidy-hold` |
| POST | `/api/v1/internal/wallets/sub-orders/{subOrderId:guid}/subsidy-release` |
| GET | `/api/v1/internal/wallets/subsidy-holds/stale` |
| POST | `/api/v1/internal/wallets/orders/{orderId:guid}/refund` |
| POST | `/api/v1/internal/wallets/sub-orders/{subOrderId:guid}/refund` |
| POST | `/api/v1/internal/wallets/checkout/direct/{orderId:guid}/expire` |
| POST | `/api/v1/internal/wallets/orders/{orderId:guid}/adjust-payment` |
| POST | `/api/v1/internal/wallets/orders/{orderId:guid}/escrow/cancel` |
| POST | `/api/v1/internal/wallets/holds` |
| POST | `/api/v1/internal/wallets/holds/{holdId:guid}/release` |
| POST | `/api/v1/internal/wallets/holds/{holdId:guid}/capture` |
| POST | `/api/v1/internal/wallets/holds/{holdId:guid}/refund-captured` |
| GET | `/api/v1/internal/wallets/holds/{holdId:guid}` |
| GET | `/api/v1/internal/wallets/holds/by-reference/{referenceType}/{referenceId}` |

## 5. Background jobs

| Worker | What it does |
|---|---|
| `JournalPostingWorker` | Posts journal entries to the ledger |
| `StripeTopupReconciliationWorker` | Reconciles Stripe top-ups that are still pending |
| `WithdrawalNotificationRetryWorker` | Resends withdrawal notifications |

## 6. Dependencies

| Calls | For |
|---|---|
| Stripe | Top-ups |
| NotificationService | Wallet notifications |

Service addresses come from the `*_SERVICE_URL` variables in section 3. Inside Docker they default to container names, such as `http://user-service:8001`.

## 7. Testing

```powershell
dotnet test Wallet.sln
```

Test projects: `Wallet.Tests`. The source contains 526 test methods (`[Fact]`/`[Theory]`); a `[Theory]` can run several cases.

## 8. Project layout

| Path | Contents |
|---|---|
| `AGENTS.md` | Instructions for AI coding agents |
| `CLAUDE.md` | Instructions for AI coding agents |
| `docker-compose.db.yml` | Optional local PostgreSQL |
| `docker-compose.yml` | Runs the service on the shared `nexus-network` |
| `Dockerfile` | Multi-stage build: `dotnet/sdk:8.0` → `aspnet:8.0` |
| `docs/` | Detailed API notes and plans (some pages predate the current code) |
| `scripts/` | Helper scripts |
| `specs/` | Design specifications (some pages predate the current code) |
| `Wallet.Api/` | ASP.NET Core host: controllers, middleware, background workers, `Program.cs`, appsettings templates |
| `Wallet.Application/` | Use cases, DTOs and interfaces; no infrastructure dependencies |
| `Wallet.Domain/` | Entities, enums and pure business rules |
| `Wallet.Infrastructure/` | EF Core `DbContext`, migrations, typed HttpClients for other services |
| `Wallet.sln` | Solution file |
| `Wallet.Tests/` | Automated tests (xUnit) |

Dependencies point one way: `Api → Application → Domain`. `Infrastructure` implements the interfaces declared in `Application`.

