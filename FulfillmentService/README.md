# FulfillmentService

Part of the [FPT Software Nexus e-commerce backend](../README.md). Port **8006**.

Owns physical goods: seller warehouses, stock, stock reservations, shipping quotes and GHN waybills.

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

- Stock is reserved at checkout, committed on confirmation, and released on cancellation or expiry.
- Stock tools for sellers: batch adjustments, file import with preview, alert thresholds, low and dead stock, analytics, an exportable stock ledger.
- GHN integration: provinces, districts and wards, services, pickup shifts, quotes, waybills, label printing and the `POST /webhooks/ghn` status webhook. Points at GHN staging by default.
- A shipper simulator (`simulate-shipper-status`) for demos without real GHN.
- Has the most internal routes of any service (reservations, auction holds, waybills, quotes, address validation).

## 2. Run it

### With Docker

The shared network must exist first (`docker network create nexus-network`). The full walkthrough is in the [root README](../README.md#32-run-locally-with-docker).

```powershell
cd FulfillmentService
copy .env.example .env      # then fill in the values (section 3)
docker compose up -d --build
```

Check it: `curl http://localhost:8006/health`.

### Local database (optional)

```powershell
docker compose -f docker-compose.db.yml up -d
```

This starts `nexus-postgres-fulfillment` with the database `fulfillment_db` (user `postgres`, password `postgres`), reachable on host port 5438 (`FULFILLMENT_DB_PORT`). From the service container, use:

```
Host=nexus-postgres-fulfillment;Port=5432;Database=fulfillment_db;Username=postgres;Password=postgres
```

### Without Docker

```powershell
dotnet run --project Fulfillment.Api
```

Configuration then comes from `appsettings.json` and `appsettings.Development.json`. Neither file is committed; create them from `appsettings.example.json` and `appsettings.Development.example.json`.

### Database migrations

The service applies its EF Core migrations automatically on startup.

### Swagger

Available at `http://localhost:8006/swagger` when `ASPNETCORE_ENVIRONMENT=Development` or `Swagger__Enabled=true`. The Gateway also merges this document into its own Swagger UI.

## 3. Configuration

Templates in this folder: `.env.example`, `.env.local.example`, `.env.server.example`. Docker Compose reads `.env` and maps each variable to the .NET setting on the left. On hosts without Compose (such as Render), set the .NET setting names directly.

| .NET setting (container) | `.env` variable | Default |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Development` |
| `ConnectionStrings__DefaultConnection` | `FULFILLMENT_DB_CONNECTION` | **required** |
| `InternalSecurity__ServiceKey` | `INTERNAL_SERVICE_SECRET` | dev value in compose; set your own |
| `Carriers__DefaultCarrierCode` | — | `GHN` |
| `Carriers__GHN__Environment` | `GHN_ENVIRONMENT` | `Staging` |
| `Carriers__GHN__BaseUrl` | `GHN_BASE_URL` | `https://dev-online-gateway.ghn.vn` |
| `Carriers__GHN__Token` | `GHN_TOKEN` | (empty) |
| `Carriers__GHN__ShopId` | `GHN_SHOP_ID` | (empty) |
| `Carriers__GHN__WebhookSecret` | `GHN_WEBHOOK_SECRET` | dev value in compose; set your own |
| `COMMERCE_SERVICE_URL` | `COMMERCE_SERVICE_URL` | `http://commerce-service:8003` |
| `NOTIFICATION_SERVICE_URL` | `NOTIFICATION_SERVICE_URL` | `http://notification-service:8007` |
| `Services__CommerceService__BaseUrl` | `DOCKER_COMMERCE_SERVICE_URL` | falls back to `COMMERCE_SERVICE_URL`, then `http://commerce-service:8003` |
| `Services__NotificationService__BaseUrl` | `DOCKER_NOTIFICATION_SERVICE_URL` | falls back to `NOTIFICATION_SERVICE_URL`, then `http://notification-service:8007` |
| `GEMINI_API_KEY` | `GEMINI_API_KEY` | (empty) |
| `GEMINI_MODEL` | `GEMINI_MODEL` | `gemma-4-31b-it` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `OTEL_EXPORTER_OTLP_ENDPOINT` | (empty) |

Required: `FULFILLMENT_DB_CONNECTION`. Compose refuses to start without it.

`.env`, `appsettings.json` and `appsettings.Development.json` hold real secrets and are ignored by Git. Keep `JWT_*` and `INTERNAL_SERVICE_SECRET` identical across services.

## 4. API

83 endpoints in 13 controllers, 38 of them internal (`/internal/`). Public routes are reached through the Gateway at `http://localhost:8080`; internal routes are only for other services.

**Internal security.** `InternalServiceAuthMiddleware` is enabled: calls to `/api/v1/internal/*` must carry `X-Internal-Service-Key` with the value of `INTERNAL_SERVICE_SECRET`.

### AdminFulfillment

`Fulfillment.Api/Controllers/Admin/AdminFulfillmentController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/fulfillment/dashboard` |
| GET | `/api/v1/admin/fulfillment/webhooks/audit` |

### InternalAuditLogs

`Fulfillment.Api/Controllers/Internal/InternalAuditLogsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/audit-logs/unsynced` |
| POST | `/api/v1/internal/audit-logs/mark-synced` |

### InternalInventories

`Fulfillment.Api/Controllers/Internal/InternalInventoriesController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/internal/inventories/initialize` |
| POST | `/api/v1/internal/inventories/declare` |
| POST | `/api/v1/internal/inventories/adjust` |
| GET | `/api/v1/internal/inventories/{skuId:guid}` |
| POST | `/api/v1/internal/inventories/batch-get` |
| GET | `/api/v1/internal/inventories/{skuId:guid}/ledgers` |

### InternalInventoryReservations

`Fulfillment.Api/Controllers/Internal/InternalInventoryReservationsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/internal/inventories/reservations` |
| POST | `/api/v1/internal/inventories/reservations/{referenceId}/commit` |
| POST | `/api/v1/internal/inventories/reservations/{referenceId}/release` |
| POST | `/api/v1/internal/inventories/reservations/{referenceId}/release-items` |
| POST | `/api/v1/internal/inventories/reservations/batch-release` |
| POST | `/api/v1/internal/inventories/reservations/auto-expire` |
| POST | `/api/v1/internal/fulfillment/auction-reserve` |
| POST | `/api/v1/internal/fulfillment/auction-release/{referenceId}` |
| POST | `/api/v1/internal/fulfillment/auction-release` |

### InternalShipments

`Fulfillment.Api/Controllers/Internal/InternalShipmentsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/internal/shipments` |
| POST | `/api/v1/internal/shipments/order/{orderId:guid}/cancel` |
| POST | `/api/v1/internal/shipments/{id:guid}/cancel` |
| GET | `/api/v1/internal/shipments/order/{orderId:guid}` |
| GET | `/api/v1/internal/shipments/{id:guid}` |
| PUT | `/api/v1/internal/shipments/order/{orderId:guid}/recipient` |
| POST | `/api/v1/internal/shipments/order/{orderId:guid}/sync-status` |
| POST | `/api/v1/internal/shipments/{id:guid}/sync-status` |

### InternalShipping

`Fulfillment.Api/Controllers/Internal/InternalShippingController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/internal/shipping/quote` |
| POST | `/api/v1/internal/shipping/locations/validate` |
| GET | `/api/v1/internal/shipping/locations/provinces` |
| GET | `/api/v1/internal/shipping/locations/districts` |
| GET | `/api/v1/internal/shipping/locations/wards` |
| GET | `/api/v1/internal/shipping/services` |
| POST | `/api/v1/internal/shipping/services` |

### InternalWarehouses

`Fulfillment.Api/Controllers/Internal/InternalWarehousesController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/internal/warehouses` |
| GET | `/api/v1/internal/warehouses/seller/{sellerId:guid}` |
| PUT | `/api/v1/internal/warehouses/seller/{sellerId:guid}` |
| DELETE | `/api/v1/internal/warehouses/seller/{sellerId:guid}` |

### Reconciliation

`Fulfillment.Api/Controllers/Internal/ReconciliationController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/reconciliation/orders/{orderId:guid}` |
| POST | `/api/v1/internal/reconciliation/shipments/audit` |

### GhnWebhook

`Fulfillment.Api/Controllers/Public/GhnWebhookController.cs`

| Method | Path |
|---|---|
| POST | `/webhooks/ghn` |

### Inventories

`Fulfillment.Api/Controllers/Public/InventoriesController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/inventories/initialize` |
| POST | `/api/v1/inventories/adjust` |
| POST | `/api/v1/inventories/batch-adjust` |
| GET | `/api/v1/inventories/{skuId:guid}` |
| POST | `/api/v1/inventories/by-skus` |
| GET | `/api/v1/inventories/ledgers` |
| GET | `/api/v1/inventories/ledgers/export` |
| GET | `/api/v1/inventories/ledgers/reference/{referenceType}/{referenceId}` |
| GET | `/api/v1/inventories/{skuId:guid}/ledgers` |
| POST | `/api/v1/inventories/import-preview` |
| POST | `/api/v1/inventories/batch-commit-import` |
| PUT | `/api/v1/inventories/{skuId:guid}/threshold` |
| GET | `/api/v1/inventories/alerts/low-stock` |
| GET | `/api/v1/inventories/alerts/dead-stock` |
| GET | `/api/v1/inventories/analytics` |

### Shipments

`Fulfillment.Api/Controllers/Public/ShipmentsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/shipments` |
| POST | `/api/v1/shipments/{id:guid}/cancel` |
| GET | `/api/v1/shipments/{id:guid}/print-label` |
| GET | `/api/v1/shipments/labels/simulator` |
| GET | `/api/v1/shipments/{id:guid}` |
| GET | `/api/v1/shipments/tracking/{trackingNumber}` |
| GET | `/api/v1/shipments/order/{orderId:guid}` |
| GET | `/api/v1/shipments/sub-orders/{subOrderId:guid}` |
| POST | `/api/v1/shipments/{id:guid}/sync-status` |
| POST | `/api/v1/shipments/orders/{orderId:guid}/confirm-return` |
| POST | `/api/v1/shipments/{trackingNumber}/simulate-shipper-status` |

### Shipping

`Fulfillment.Api/Controllers/Public/ShippingController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/shipping/locations/provinces` |
| GET | `/api/v1/shipping/locations/districts` |
| GET | `/api/v1/shipping/locations/wards` |
| GET | `/api/v1/shipping/services` |
| GET | `/api/v1/shipping/pick-shifts` |
| POST | `/api/v1/shipping/quote` |

### Warehouses

`Fulfillment.Api/Controllers/Public/WarehousesController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/warehouses` |
| GET | `/api/v1/warehouses/{id:guid}` |
| GET | `/api/v1/warehouses/seller/{sellerId:guid}` |
| GET | `/api/v1/warehouses/me` |
| POST | `/api/v1/warehouses/initialize` |
| PUT | `/api/v1/warehouses/seller/{sellerId:guid}` |
| DELETE | `/api/v1/warehouses/seller/{sellerId:guid}` |
| POST | `/api/v1/warehouses` |
| PUT | `/api/v1/warehouses/{id:guid}` |
| PATCH | `/api/v1/warehouses/{id:guid}/status` |

## 5. Background jobs

| Worker | What it does |
|---|---|
| `ReservationAutoExpireWorker` | Releases expired stock reservations |
| `CommerceDeliveryNotificationWorker` | Tells CommerceService when a waybill changes status |

## 6. Dependencies

| Calls | For |
|---|---|
| GHN | Quotes, waybills, status |
| CommerceService | Delivery status updates |
| NotificationService | Notifications |

Service addresses come from the `*_SERVICE_URL` variables in section 3. Inside Docker they default to container names, such as `http://user-service:8001`.

## 7. Testing

```powershell
dotnet test Fulfillment.sln
```

Test projects: `tests`. The source contains 231 test methods (`[Fact]`/`[Theory]`); a `[Theory]` can run several cases.

## 8. Project layout

| Path | Contents |
|---|---|
| `AGENTS.md` | Instructions for AI coding agents |
| `CLAUDE.md` | Instructions for AI coding agents |
| `docker-compose.db.yml` | Optional local PostgreSQL |
| `docker-compose.yml` | Runs the service on the shared `nexus-network` |
| `Dockerfile` | Multi-stage build: `dotnet/sdk:8.0` → `aspnet:8.0` |
| `docs/` | Detailed API notes and plans (some pages predate the current code) |
| `Fulfillment.Api/` | ASP.NET Core host: controllers, middleware, background workers, `Program.cs`, appsettings templates |
| `Fulfillment.Application/` | Use cases, DTOs and interfaces; no infrastructure dependencies |
| `Fulfillment.Domain/` | Entities, enums and pure business rules |
| `Fulfillment.Infrastructure/` | EF Core `DbContext`, migrations, typed HttpClients for other services |
| `Fulfillment.sln` | Solution file |
| `render.yaml` | Render blueprint for this service |
| `specs/` | Design specifications (some pages predate the current code) |
| `tests/` | Test projects: `Fulfillment.Api.Tests`, `Fulfillment.UnitTests` |

Dependencies point one way: `Api → Application → Domain`. `Infrastructure` implements the interfaces declared in `Application`.

