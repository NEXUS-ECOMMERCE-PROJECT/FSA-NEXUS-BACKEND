# UserService

Part of the [FPT Software Nexus e-commerce backend](../README.md). Port **8001**.

Owns identity and everything tied to a person: accounts, login sessions, seller profiles, reputation, and abuse reports.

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

- Sign-up with email OTP, login by email or username, Google sign-in, refresh tokens, per-device sessions, password reset.
- Profile, avatar and address book for every user.
- Seller onboarding: application with OTP and documents, Admin approval, shop profile and showcase page.
- Reputation scores with history, penalties, reports and seller reviews.
- Admin tools for users, roles, seller applications, reports, penalties and system configs (with change history).
- Built-in roles: `Buyer`, `Seller`, `Staff`, `Support`, `Admin`/`Administrator`. JWTs expire after 60 minutes.
- Seeds four accounts, all with the password `Password123!`: `admin@nexus.com`, `staff@nexus.com`, `seller@nexus.com`, `buyer@nexus.com`. Change them on any shared deployment.

## 2. Run it

### With Docker

The shared network must exist first (`docker network create nexus-network`), and a Redis container named `redis` must be running on it. The full walkthrough is in the [root README](../README.md#32-run-locally-with-docker).

```powershell
cd UserService
copy .env.example .env      # then fill in the values (section 3)
docker compose up -d --build
```

Check it: `curl http://localhost:8001/health`.

### Local database (optional)

```powershell
docker compose -f docker-compose.db.yml up -d
```

This starts `nexus-postgres-user` with the database `usermanagement_db` (user `postgres`, password `postgres`), reachable on host port 5433 (`USER_DB_PORT`). From the service container, use:

```
Host=nexus-postgres-user;Port=5432;Database=usermanagement_db;Username=postgres;Password=postgres
```

### Without Docker

```powershell
dotnet run --project User.Api
```

Configuration then comes from `appsettings.json` and `appsettings.Development.json`. Neither file is committed; create them from `appsettings.example.json` and `appsettings.Development.example.json`.

### Database migrations

The service applies its EF Core migrations automatically on startup.

### Swagger

Available at `http://localhost:8001/swagger` when `ASPNETCORE_ENVIRONMENT=Development` or `Swagger__Enabled=true`. The Gateway also merges this document into its own Swagger UI.

## 3. Configuration

Templates in this folder: `.env.example`, `.env.local.example`, `.env.server.example`. Docker Compose reads `.env` and maps each variable to the .NET setting on the left. On hosts without Compose (such as Render), set the .NET setting names directly.

| .NET setting (container) | `.env` variable | Default |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Development` |
| `ConnectionStrings__DefaultConnection` | `USER_DB_CONNECTION` | falls back to `USER_CONNECTION_STRING`, then `CONNECTION_STRING` |
| `Redis__ConnectionString` | `REDIS_CONNECTION_STRING` | `redis:6379` |
| `Jwt__Issuer` | `JWT_ISSUER` | `http://localhost:8001` |
| `Jwt__Audience` | `JWT_AUDIENCE` | `shoppingcart-api` |
| `Jwt__Signature` | `JWT_SIGNATURE` | dev value in compose; set your own |
| `NOTIFICATION_SERVICE_URL` | `NOTIFICATION_SERVICE_URL` | `http://notification-service:8007` |
| `FULFILLMENT_SERVICE_URL` | `FULFILLMENT_SERVICE_URL` | `http://fulfillment-service:8006` |
| `COMMERCE_SERVICE_URL` | `COMMERCE_SERVICE_URL` | `http://commerce-service:8003` |
| `InternalSecurity__ServiceKey` | `INTERNAL_SERVICE_SECRET` | dev value in compose; set your own |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `OTEL_EXPORTER_OTLP_ENDPOINT` | (empty) |
| `CLOUDINARY_CLOUD_NAME` | `CLOUDINARY_CLOUD_NAME` | (empty) |
| `CLOUDINARY_API_KEY` | `CLOUDINARY_API_KEY` | (empty) |
| `CLOUDINARY_API_SECRET` | `CLOUDINARY_API_SECRET` | (empty) |
| `IMAGE_MODERATION_PROVIDER` | `IMAGE_MODERATION_PROVIDER` | (empty) |
| `IMAGE_MODERATION_API_KEY` | `IMAGE_MODERATION_API_KEY` | (empty) |
| `IMAGE_MODERATION_API_SECRET` | `IMAGE_MODERATION_API_SECRET` | (empty) |

`.env`, `appsettings.json` and `appsettings.Development.json` hold real secrets and are ignored by Git. Keep `JWT_*` and `INTERNAL_SERVICE_SECRET` identical across services.

## 4. API

105 endpoints in 17 controllers, 19 of them internal (`/internal/`). Public routes are reached through the Gateway at `http://localhost:8080`; internal routes are only for other services.

**Internal security.** The global `InternalServiceAuthMiddleware` is switched off (its registration in `Program.cs` is commented out). A few internal endpoints, such as the audit-log routes, still check `X-Internal-Service-Key` themselves; the rest accept calls without the key. The Gateway does not route `/api/v1/internal/*`, so these endpoints are only reachable from inside the network.

### InternalAuditLogs

`User.Api/Controllers/Internal/InternalAuditLogsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/audit-logs/unsynced` |
| POST | `/api/v1/internal/audit-logs/mark-synced` |

### InternalUsers

`User.Api/Controllers/Internal/InternalUsersController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/internal/users/{userId:guid}/auction-payments` |
| GET | `/api/v1/internal/users/{userId:guid}/shop` |
| POST | `/api/v1/internal/users/contact-info` |
| GET | `/api/v1/internal/users/{userId:guid}/addresses/default` |
| GET | `/api/v1/internal/users/{userId:guid}/addresses/{addressId:guid}` |
| GET | `/api/v1/internal/users/{userId:guid}` |
| POST | `/api/v1/internal/sellers/batch-info` |
| GET | `/api/v1/internal/users/{userId:guid}/permission-check` |
| POST | `/api/v1/internal/users/check-reputation` |
| POST | `/api/v1/internal/users/verify-bid-eligibility` |
| POST | `/api/v1/internal/users/batch-public-info` |
| POST | `/api/v1/internal/users/penalties` |
| POST | `/api/v1/internal/users/reputation-adjust` |
| POST | `/api/v1/internal/users/product-review-reputation` |
| POST | `/api/v1/internal/users/reputation-penalty-revoke` |
| GET | `/api/v1/internal/users/{userId:guid}/auction-deposit-profile` |
| POST | `/api/v1/internal/users/{userId:guid}/auction-violations` |

### AdminAuctionViolations

`User.Api/Controllers/Public/AdminAuctionViolationsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/users/{userId:guid}/auction-violations` |
| POST | `/api/v1/admin/users/{userId:guid}/auction-violations/adjust` |

### AdminConfigs

`User.Api/Controllers/Public/AdminConfigsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/configs` |
| GET | `/api/v1/admin/configs/{key}/history` |
| PUT | `/api/v1/admin/configs` |

### AdminPenalties

`User.Api/Controllers/Public/AdminPenaltiesController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/penalties` |
| GET | `/api/v1/admin/penalties/{penaltyId:guid}` |
| PUT | `/api/v1/admin/penalties/{penaltyId:guid}/revoke` |

### AdminReports

`User.Api/Controllers/Public/AdminReportsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/reports` |
| GET | `/api/v1/admin/reports/{reportId:guid}` |
| PUT | `/api/v1/admin/reports/{reportId:guid}/resolve` |
| POST | `/api/v1/admin/reports/{reportId:guid}/refund/retry` |
| PUT | `/api/v1/admin/reports/{reportId:guid}/dismiss` |

### AdminReviews

`User.Api/Controllers/Public/AdminReviewsController.cs`

| Method | Path |
|---|---|
| PUT | `/api/v1/admin/reviews/{reviewId:guid}/hide` |

### AdminRoles

`User.Api/Controllers/Public/AdminRolesController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/roles` |

### AdminSellerRegistrations

`User.Api/Controllers/Public/AdminSellerRegistrationsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/seller-registrations` |
| GET | `/api/v1/admin/seller-registrations/{registrationId:guid}` |
| PUT | `/api/v1/admin/seller-registrations/{id:guid}/approve` |
| PUT | `/api/v1/admin/seller-registrations/{id:guid}/reject` |

### AdminSellers

`User.Api/Controllers/Public/AdminSellersController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/sellers` |
| POST | `/api/v1/admin/sellers/{sellerId:guid}/warehouse/retry` |
| GET | `/api/v1/admin/sellers/{sellerId:guid}` |
| PUT | `/api/v1/admin/sellers/{sellerId:guid}/suspend` |
| PUT | `/api/v1/admin/sellers/{sellerId:guid}/reactivate` |

### AdminUsers

`User.Api/Controllers/Public/AdminUsersController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/admin/users` |
| GET | `/api/v1/admin/users` |
| GET | `/api/v1/admin/users/{userId:guid}` |
| PUT | `/api/v1/admin/users/{userId:guid}/roles` |
| PUT | `/api/v1/admin/users/{userId:guid}` |
| DELETE | `/api/v1/admin/users/{userId:guid}` |
| PATCH | `/api/v1/admin/users/{userId:guid}/ban` |
| PATCH | `/api/v1/admin/users/{userId:guid}/unban` |
| PATCH | `/api/v1/admin/users/{userId:guid}/reputation` |
| DELETE | `/api/v1/admin/users/{userId:guid}/avatar` |

### Auth

`User.Api/Controllers/Public/AuthController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/auth/register` |
| POST | `/api/v1/users/auth/test` |
| POST | `/api/v1/auth/otp/verify` |
| POST | `/api/v1/auth/otp/resend` |
| POST | `/api/v1/auth/login` |
| POST | `/api/v1/auth/google` |
| POST | `/api/v1/auth/refresh` |
| POST | `/api/v1/auth/logout` |
| POST | `/api/v1/auth/logout-all` |
| POST | `/api/v1/auth/password/forgot` |
| PUT | `/api/v1/auth/password/reset` |
| PATCH | `/api/v1/auth/password` |

### Me

`User.Api/Controllers/Public/MeController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/me` |
| PATCH | `/api/v1/me` |
| GET | `/api/v1/me/reputation` |
| GET | `/api/v1/me/penalties` |
| GET | `/api/v1/me/reports` |
| GET | `/api/v1/me/sessions` |
| DELETE | `/api/v1/me/sessions/{id:guid}` |
| POST | `/api/v1/me/avatar` |
| GET | `/api/v1/me/avatar` |
| DELETE | `/api/v1/me/avatar` |
| GET | `/api/v1/me/addresses` |
| GET | `/api/v1/me/addresses/default` |
| POST | `/api/v1/me/addresses` |
| PUT | `/api/v1/me/addresses/{addressId:guid}` |
| PATCH | `/api/v1/me/addresses/{addressId:guid}/default` |
| DELETE | `/api/v1/me/addresses/{addressId:guid}` |
| GET | `/api/v1/me/reports/{reportId:guid}` |

### Reputation

`User.Api/Controllers/Public/ReputationController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/reputation/policy` |

### Reviews

`User.Api/Controllers/Public/ReviewsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/reviews/eligibility` |
| POST | `/api/v1/reviews` |
| POST | `/api/v1/reviews/files/upload` |

### Seller

`User.Api/Controllers/Public/SellerController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/sellers/registration` |
| POST | `/api/v1/sellers/otp/verify` |
| POST | `/api/v1/sellers/otp/resend` |
| GET | `/api/v1/sellers/status` |
| GET | `/api/v1/sellers/profile` |
| PATCH | `/api/v1/sellers/profile` |
| GET | `/api/v1/sellers` |
| GET | `/api/v1/sellers/{id:guid}` |
| GET | `/api/v1/sellers/showcase` |
| PUT | `/api/v1/sellers/showcase` |
| GET | `/api/v1/sellers/{id:guid}/showcase` |
| POST | `/api/v1/sellers/registration/documents` |

### Users

`User.Api/Controllers/Public/UsersController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/users/{userId:guid}` |
| GET | `/api/v1/users/{userId:guid}/reputation` |
| GET | `/api/v1/users/{userId:guid}/reputation/history` |
| GET | `/api/v1/users/{userId:guid}/reviews` |
| POST | `/api/v1/users/reports` |
| GET | `/api/v1/users/{userId:guid}/avatar` |
| POST | `/api/v1/reports/files/upload` |

## 5. Background jobs

| Worker | What it does |
|---|---|
| `SellerWarehouseRetryWorker` | Recreates a seller's warehouse when creation failed at approval time |
| `NotificationRetryWorker` | Resends notifications that failed |

## 6. Dependencies

| Calls | For |
|---|---|
| NotificationService | OTP and account emails |
| FulfillmentService | Create a warehouse for a newly approved seller |
| CommerceService | Review eligibility |

Service addresses come from the `*_SERVICE_URL` variables in section 3. Inside Docker they default to container names, such as `http://user-service:8001`.

## 7. Testing

```powershell
dotnet test User.sln
```

Test projects: `User.Tests`. The source contains 541 test methods (`[Fact]`/`[Theory]`); a `[Theory]` can run several cases.

## 8. Project layout

| Path | Contents |
|---|---|
| `AGENTS.md` | Instructions for AI coding agents |
| `CLAUDE.md` | Instructions for AI coding agents |
| `docker-compose.db.yml` | Optional local PostgreSQL |
| `docker-compose.yml` | Runs the service on the shared `nexus-network` |
| `Dockerfile` | Multi-stage build: `dotnet/sdk:8.0` → `aspnet:8.0` |
| `docs/` | Detailed API notes and plans (some pages predate the current code) |
| `global.json` | Pins the .NET SDK version |
| `nuget.config` | NuGet sources |
| `specs/` | Design specifications (some pages predate the current code) |
| `User.Api/` | ASP.NET Core host: controllers, middleware, background workers, `Program.cs`, appsettings templates |
| `User.Application/` | Use cases, DTOs and interfaces; no infrastructure dependencies |
| `User.Domain/` | Entities, enums and pure business rules |
| `User.Infrastructure/` | EF Core `DbContext`, migrations, typed HttpClients for other services |
| `User.sln` | Solution file |
| `User.Tests/` | Automated tests (xUnit) |

Dependencies point one way: `Api → Application → Domain`. `Infrastructure` implements the interfaces declared in `Application`.

