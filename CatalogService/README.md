# CatalogService

Part of the [FPT Software Nexus e-commerce backend](../README.md). Port **8002**.

Owns what is for sale: categories, products, variants (SKUs), images, product reviews and product reports.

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

- Category tree managed by Admins.
- Products with variants, images and a default variant; seller-side listing and SKU code suggestions.
- Auction products and batch category matching (up to 100 products per call) for AuctionService.
- Product reviews with rating summaries, and product reports with Admin moderation.
- Internal routes for Commerce and Auction: batch SKU lookup, sellability checks, variant-switch validation, marking items as ordered, locking products during auctions.

## 2. Run it

### With Docker

The shared network must exist first (`docker network create nexus-network`). The full walkthrough is in the [root README](../README.md#32-run-locally-with-docker).

```powershell
cd CatalogService
copy .env.example .env      # then fill in the values (section 3)
docker compose up -d --build
```

Check it: `curl http://localhost:8002/health`.

### Local database (optional)

```powershell
docker compose -f docker-compose.db.yml up -d
```

This starts `nexus-postgres-catalog` with the database `category_db` (user `postgres`, password `postgres`), reachable on host port 5434 (`CATALOG_DB_PORT`). From the service container, use:

```
Host=nexus-postgres-catalog;Port=5432;Database=category_db;Username=postgres;Password=postgres
```

### Without Docker

```powershell
dotnet run --project Catalog.Api
```

Configuration then comes from `appsettings.json` and `appsettings.Development.json`. Neither file is committed; create them from `appsettings.example.json` and `appsettings.Development.example.json`.

### Database migrations

The service applies its EF Core migrations automatically on startup.

### Swagger

Available at `http://localhost:8002/swagger` when `ASPNETCORE_ENVIRONMENT=Development` or `Swagger__Enabled=true`. The Gateway also merges this document into its own Swagger UI.

## 3. Configuration

Templates in this folder: `.env.example`, `.env.local.example`, `.env.server.example`. Docker Compose reads `.env` and maps each variable to the .NET setting on the left. On hosts without Compose (such as Render), set the .NET setting names directly.

| .NET setting (container) | `.env` variable | Default |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Development` |
| `ConnectionStrings__DefaultConnection` | `CATALOG_DB_CONNECTION` | falls back to `NEON_CONNECTION_STRING`, then `CONNECTION_STRING` |
| `FULFILLMENT_SERVICE_URL` | `FULFILLMENT_SERVICE_URL` | `http://fulfillment-service:8006` |
| `USER_SERVICE_URL` | `USER_SERVICE_URL` | `http://user-service:8001` |
| `NOTIFICATION_SERVICE_URL` | `NOTIFICATION_SERVICE_URL` | `http://notification-service:8007` |
| `InternalSecurity__ServiceKey` | `INTERNAL_SERVICE_SECRET` | dev value in compose; set your own |
| `CLOUDINARY_CLOUD_NAME` | `CLOUDINARY_CLOUD_NAME` | (empty) |
| `CLOUDINARY_API_KEY` | `CLOUDINARY_API_KEY` | (empty) |
| `CLOUDINARY_API_SECRET` | `CLOUDINARY_API_SECRET` | (empty) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `OTEL_EXPORTER_OTLP_ENDPOINT` | (empty) |

`.env`, `appsettings.json` and `appsettings.Development.json` hold real secrets and are ignored by Git. Keep `JWT_*` and `INTERNAL_SERVICE_SECRET` identical across services.

## 4. API

75 endpoints in 15 controllers, 19 of them internal (`/internal/`). Public routes are reached through the Gateway at `http://localhost:8080`; internal routes are only for other services.

**Internal security.** The global `InternalServiceAuthMiddleware` is switched off (its registration in `Program.cs` is commented out). A few internal endpoints, such as the audit-log routes, still check `X-Internal-Service-Key` themselves; the rest accept calls without the key. The Gateway does not route `/api/v1/internal/*`, so these endpoints are only reachable from inside the network.

### InternalAuditLogs

`Catalog.Api/Controllers/Internal/InternalAuditLogsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/audit-logs/unsynced` |
| POST | `/api/v1/internal/audit-logs/mark-synced` |

### InternalProducts

`Catalog.Api/Controllers/Internal/InternalProductsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/products/{id:guid}` |
| GET | `/api/v1/internal/catalog/products/{id:guid}` |
| GET | `/api/v1/internal/products/{id:guid}/auction-eligibility` |
| POST | `/api/v1/internal/products/{id:guid}/lock-auction` |
| POST | `/api/v1/internal/products/{id:guid}/unlock-auction` |
| POST | `/api/v1/internal/products/{id:guid}/mark-auctioned` |
| POST | `/api/v1/internal/products/{id:guid}/revert-auctioned` |

### InternalPurchases

`Catalog.Api/Controllers/Internal/InternalPurchasesController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/internal/purchases` |

### InternalVariants

`Catalog.Api/Controllers/Internal/InternalVariantsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/variants/{id:guid}` |
| GET | `/api/v1/internal/catalog/skus/{id:guid}` |
| POST | `/api/v1/internal/variants` |
| POST | `/api/v1/internal/catalog/skus:batch-get` |
| POST | `/api/v1/internal/variants/check-status` |
| POST | `/api/v1/internal/variants/validate-switch` |
| POST | `/api/v1/internal/catalog/skus/validate-variant-switch` |
| POST | `/api/v1/internal/variants/mark-ordered` |
| POST | `/api/v1/internal/catalog/skus/mark-ordered` |

### AdminProductReports

`Catalog.Api/Controllers/Public/AdminProductReportsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/reports/products/{reportId:guid}` |
| GET | `/api/v1/admin/reports/products` |
| PUT | `/api/v1/admin/reports/products/{reportId:guid}/action` |

### AdminProducts

`Catalog.Api/Controllers/Public/AdminProductsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/products/{id:guid}` |
| GET | `/api/v1/admin/products` |
| PATCH | `/api/v1/admin/products/{id:guid}/moderate` |

### AdminReviews

`Catalog.Api/Controllers/Public/AdminReviewsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/reviews` |
| PATCH | `/api/v1/admin/reviews/{id:guid}/moderate` |

### Categories

`Catalog.Api/Controllers/Public/CategoriesController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/categories` |
| GET | `/api/v1/categories/admin` |
| GET | `/api/v1/categories/{id:guid}` |
| POST | `/api/v1/categories` |
| PUT | `/api/v1/categories/{id:guid}` |
| PATCH | `/api/v1/categories/{id:guid}` |
| DELETE | `/api/v1/categories/{id:guid}` |

### Images

`Catalog.Api/Controllers/Public/ImagesController.cs`

| Method | Path |
|---|---|
| PATCH | `/api/v1/images/{id:guid}` |
| DELETE | `/api/v1/images/{id:guid}` |

### ProductReports

`Catalog.Api/Controllers/Public/ProductReportsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/products/{id:guid}/reports` |
| GET | `/api/v1/products/reports/mine` |

### ProductReviews

`Catalog.Api/Controllers/Public/ProductReviewsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/products/{id:guid}/rating-summary` |
| GET | `/api/v1/products/{id:guid}/reviews` |
| GET | `/api/v1/products/{id:guid}/reviews/eligibility` |
| GET | `/api/v1/products/{id:guid}/reviews/mine` |
| POST | `/api/v1/products/{id:guid}/reviews` |

### Products

`Catalog.Api/Controllers/Public/ProductsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/products` |
| GET | `/api/v1/products/search` |
| POST | `/api/v1/products/auction-category-matches` |
| GET | `/api/v1/products/{id:guid}` |
| POST | `/api/v1/products` |
| GET | `/api/v1/products/auctions` |
| GET | `/api/v1/products/auctions/{id:guid}` |
| POST | `/api/v1/products/auction` |
| PATCH | `/api/v1/products/auctions/{id:guid}/status` |
| PUT | `/api/v1/products/{id:guid}` |
| PATCH | `/api/v1/products/{id:guid}` |
| PATCH | `/api/v1/products/{id:guid}/status` |
| DELETE | `/api/v1/products/{id:guid}` |
| GET | `/api/v1/products/{id:guid}/images` |
| POST | `/api/v1/products/{id:guid}/images` |
| DELETE | `/api/v1/products/{id:guid}/images/{imageId:guid}` |
| POST | `/api/v1/products/{id:guid}/variants` |
| PUT | `/api/v1/products/{id:guid}/default-variant` |

### Reviews

`Catalog.Api/Controllers/Public/ReviewsController.cs`

| Method | Path |
|---|---|
| PUT | `/api/v1/reviews/{id:guid}` |
| DELETE | `/api/v1/reviews/{id:guid}` |

### SellerProducts

`Catalog.Api/Controllers/Public/SellerProductsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/seller/products` |
| GET | `/api/v1/seller/products/{id:guid}` |
| GET | `/api/v1/seller/products/auctions` |
| GET | `/api/v1/seller/products/suggest-sku` |

### Variants

`Catalog.Api/Controllers/Public/VariantsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/variants/{id:guid}` |
| PUT | `/api/v1/variants/{id:guid}` |
| PATCH | `/api/v1/variants/{id:guid}` |
| PATCH | `/api/v1/variants/{id:guid}/status` |
| DELETE | `/api/v1/variants/{id:guid}` |
| GET | `/api/v1/variants/{id:guid}/images` |
| POST | `/api/v1/variants/{id:guid}/images` |
| DELETE | `/api/v1/variants/{id:guid}/images/{imageId:guid}` |

## 5. Background jobs

| Worker | What it does |
|---|---|
| `InventoryInitializationWorker` | Retries stock initialization for SKUs whose first call to FulfillmentService failed |

## 6. Dependencies

| Calls | For |
|---|---|
| FulfillmentService | Initialize stock for new SKUs |
| UserService | Seller information |
| NotificationService | Notifications |

Service addresses come from the `*_SERVICE_URL` variables in section 3. Inside Docker they default to container names, such as `http://user-service:8001`.

## 7. Testing

```powershell
dotnet test Catalog.sln
```

Test projects: `Catalog.Tests`. The source contains 77 test methods (`[Fact]`/`[Theory]`); a `[Theory]` can run several cases.

## 8. Project layout

| Path | Contents |
|---|---|
| `AGENTS.md` | Instructions for AI coding agents |
| `Catalog.Api/` | ASP.NET Core host: controllers, middleware, background workers, `Program.cs`, appsettings templates |
| `Catalog.Application/` | Use cases, DTOs and interfaces; no infrastructure dependencies |
| `Catalog.Domain/` | Entities, enums and pure business rules |
| `Catalog.Infrastructure/` | EF Core `DbContext`, migrations, typed HttpClients for other services |
| `Catalog.sln` | Solution file |
| `Catalog.Tests/` | Automated tests (xUnit) |
| `CLAUDE.md` | Instructions for AI coding agents |
| `Directory.Build.targets` | Shared MSBuild settings |
| `docker-compose.db.yml` | Optional local PostgreSQL |
| `docker-compose.yml` | Runs the service on the shared `nexus-network` |
| `Dockerfile` | Multi-stage build: `dotnet/sdk:8.0` → `aspnet:8.0` |
| `docs/` | Detailed API notes and plans (some pages predate the current code) |
| `specs/` | Design specifications (some pages predate the current code) |

Dependencies point one way: `Api → Application → Domain`. `Infrastructure` implements the interfaces declared in `Application`.

