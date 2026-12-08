# NotificationService

Part of the [FPT Software Nexus e-commerce backend](../README.md). Port **8007**.

Delivers notifications in the app, by email and by push, and keeps a log of every delivery.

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

- In-app notifications are stored and pushed live over SignalR at `/hubs/notifications` (login required).
- Email through Brevo, SMTP or Resend, selected by `EMAIL_PROVIDER`. Push through Firebase Cloud Messaging when `FCM_PROJECT_ID` and a credentials file are set (`docker-compose.fcm.yml`).
- About 30 event endpoints receive events from other services: orders, auctions, shipments, wallet, accounts and seller decisions.
- The Gateway blocks `/api/v1/notifications/email/*` from outside.
- Users choose which notification types they want; Admins manage templates, channels and deliveries, and can resend.

## 2. Run it

### With Docker

The shared network must exist first (`docker network create nexus-network`). The full walkthrough is in the [root README](../README.md#32-run-locally-with-docker).

```powershell
cd NotificationService
copy .env.example .env      # then fill in the values (section 3)
docker compose up -d --build
```

Check it: `curl http://localhost:8007/health`.

### Local database (optional)

```powershell
docker compose -f docker-compose.db.yml up -d
```

This starts `nexus-postgres-notification` with the database `notification_db` (user `postgres`, password `postgres`), reachable on host port 5439 (`NOTIFICATION_DB_PORT`). From the service container, use:

```
Host=nexus-postgres-notification;Port=5432;Database=notification_db;Username=postgres;Password=postgres
```

### Without Docker

```powershell
dotnet run --project Notification.Api
```

Configuration then comes from `appsettings.json` and `appsettings.Development.json`. Neither file is committed; create them from `appsettings.example.json` and `appsettings.Development.example.json`.

### Database migrations

Migrations run on startup only when `NOTIFICATION_APPLY_MIGRATIONS=true` (`DatabaseInitialization:ApplyMigrationsOnStartup`) **and** the environment is not `Production`. Turn it on for the first start against an empty database, or apply migrations by hand:

```powershell
dotnet ef database update --project Notification.Infrastructure --startup-project Notification.Api
```

### Swagger

Available at `http://localhost:8007/swagger` when `ASPNETCORE_ENVIRONMENT=Development` or `Swagger__Enabled=true`. The Gateway also merges this document into its own Swagger UI.

## 3. Configuration

Templates in this folder: `.env.example`, `.env.fcm.example`, `.env.local.example`, `.env.server.example`. Docker Compose reads `.env` and maps each variable to the .NET setting on the left. On hosts without Compose (such as Render), set the .NET setting names directly.

| .NET setting (container) | `.env` variable | Default |
|---|---|---|
| `WalletNotificationAuth__ServiceKey` | `WALLET_NOTIFICATION_SERVICE_KEY` | (empty) |
| `AuctionNotificationAuth__SigningKey` | `AUCTION_NOTIFICATION_SIGNING_KEY` | (empty) |
| `AuctionNotificationAuth__ServiceUserId` | `AUCTION_NOTIFICATION_SERVICE_USER_ID` | `00000000-0000-0000-0000-0000000000a1` |
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Development` |
| `DatabaseInitialization__ApplyMigrationsOnStartup` | `NOTIFICATION_APPLY_MIGRATIONS` | `false` |
| `ConnectionStrings__DefaultConnection` | `NOTIFICATION_DB_CONNECTION` | **required** |
| `Jwt__Issuer` | `JWT_ISSUER` | `http://localhost:8001` |
| `Jwt__Audience` | `JWT_AUDIENCE` | `shoppingcart-api` |
| `Jwt__Signature` | `JWT_SIGNATURE` | **required** |
| `EmailProvider` | `EMAIL_PROVIDER` | `Smtp` |
| `RESEND_API_KEY` | `RESEND_API_KEY` | (empty) |
| `RESEND_FROM_EMAIL` | `RESEND_FROM_EMAIL` | (empty) |
| `RESEND_FROM_NAME` | `RESEND_FROM_NAME` | `Nexus` |
| `Smtp__Host` | `SMTP_HOST` | `smtp.gmail.com` |
| `Smtp__Port` | `SMTP_PORT` | `587` |
| `Smtp__UseSsl` | `SMTP_USE_SSL` | `false` |
| `Smtp__SenderName` | `SMTP_SENDER_NAME` | `Nexus Ecosystem` |
| `Smtp__SenderEmail` | `SMTP_SENDER_EMAIL` | (empty) |
| `Smtp__Username` | `SMTP_USERNAME` | (empty) |
| `Smtp__Password` | `SMTP_PASSWORD` | (empty) |
| `Email__Provider` | `EMAIL_PROVIDER` | `Smtp` |
| `Brevo__BaseUrl` | `BREVO_BASE_URL` | `https://api.brevo.com/v3/` |
| `Brevo__ApiKey` | `BREVO_API_KEY` | (empty) |
| `Brevo__SenderName` | `BREVO_SENDER_NAME` | `Nexus` |
| `Brevo__SenderEmail` | `BREVO_SENDER_EMAIL` | (empty) |
| `Brevo__TimeoutSeconds` | `BREVO_TIMEOUT_SECONDS` | `30` |
| `InternalSecurity__ServiceKey` | `INTERNAL_SERVICE_SECRET` | (empty) |
| `USER_SERVICE_URL` | `USER_SERVICE_URL` | `http://user-service:8001` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `OTEL_EXPORTER_OTLP_ENDPOINT` | (empty) |
| `DeliveryWorker__Enabled` | `NOTIFICATION_DELIVERY_WORKER_ENABLED` | `true` |
| `NOTIFICATION_RETRY_LIMIT` | `NOTIFICATION_RETRY_LIMIT` | `3` |
| `DeliveryWorker__BaseDelaySeconds` | `NOTIFICATION_DELIVERY_BASE_DELAY_SECONDS` | `10` |
| `DeliveryWorker__PollIntervalSeconds` | `NOTIFICATION_DELIVERY_POLL_SECONDS` | `5` |
| `DeliveryWorker__AttemptTimeoutSeconds` | `NOTIFICATION_DELIVERY_TIMEOUT_SECONDS` | `30` |
| `DeliveryWorker__LeaseSeconds` | `NOTIFICATION_DELIVERY_LEASE_SECONDS` | `120` |
| `EventLogRetention__Enabled` | `NOTIFICATION_EVENT_LOG_RETENTION_ENABLED` | `false` |
| `EventLogRetention__BatchSize` | `NOTIFICATION_EVENT_LOG_RETENTION_BATCH_SIZE` | `500` |
| `EventLogRetention__MaxBatchesPerRun` | `NOTIFICATION_EVENT_LOG_RETENTION_MAX_BATCHES` | `20` |
| `EventLogRetention__IntervalSeconds` | `NOTIFICATION_EVENT_LOG_RETENTION_INTERVAL_SECONDS` | `3600` |
| `EventLogRetention__RunTimeoutSeconds` | `NOTIFICATION_EVENT_LOG_RETENTION_TIMEOUT_SECONDS` | `120` |
| `Health__DatabaseTimeoutSeconds` | `NOTIFICATION_HEALTH_DB_TIMEOUT_SECONDS` | `15` |
| `Health__WorkerGraceSeconds` | `NOTIFICATION_HEALTH_WORKER_GRACE_SECONDS` | `30` |
| `Health__OtpStallSeconds` | `NOTIFICATION_HEALTH_OTP_STALL_SECONDS` | `120` |
| `OtpWorker__Enabled` | `NOTIFICATION_OTP_WORKER_ENABLED` | `true` |
| `OtpWorker__PollIntervalSeconds` | `NOTIFICATION_OTP_POLL_SECONDS` | `1` |
| `OtpWorker__SendTimeoutSeconds` | `NOTIFICATION_OTP_TIMEOUT_SECONDS` | `30` |
| `OtpWorker__LeaseSeconds` | `NOTIFICATION_OTP_LEASE_SECONDS` | `120` |
| `OtpWorker__MaxAttempts` | `NOTIFICATION_OTP_MAX_ATTEMPTS` | `3` |
| `OtpWorker__BaseDelaySeconds` | `NOTIFICATION_OTP_BASE_DELAY_SECONDS` | `5` |
| `OtpProtection__KeyRingPath` | — | `/var/lib/notification/otp-keys` |
| `OtpProtection__SharedKeyRingBase64` | `OTP_SHARED_KEY_RING_BASE64` | (empty) |
| `OtpProtection__RequireSharedKeyRing` | `OTP_REQUIRE_SHARED_KEY_RING` | `false` |
| `FCM_PROJECT_ID` | `FCM_PROJECT_ID` | (empty) |
| `GOOGLE_APPLICATION_CREDENTIALS` | `FCM_CREDENTIALS_CONTAINER_PATH` | (empty) |

Required: `NOTIFICATION_DB_CONNECTION`, `JWT_SIGNATURE`. Compose refuses to start without them.

`.env`, `appsettings.json` and `appsettings.Development.json` hold real secrets and are ignored by Git. Keep `JWT_*` and `INTERNAL_SERVICE_SECRET` identical across services.

## 4. API

83 endpoints in 38 controllers, 4 of them internal (`/internal/`). Public routes are reached through the Gateway at `http://localhost:8080`; internal routes are only for other services.

**Internal security.** `InternalServiceAuthMiddleware` is enabled: calls to `/api/v1/internal/*` must carry `X-Internal-Service-Key` with the value of `INTERNAL_SERVICE_SECRET`.

### InternalAuditLogs

`Notification.Api/Controllers/Internal/InternalAuditLogsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/audit-logs/unsynced` |
| POST | `/api/v1/internal/audit-logs/mark-synced` |

### InternalHealth

`Notification.Api/Controllers/Internal/InternalHealthController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/internal/health/workers` |

### InternalNotifications

`Notification.Api/Controllers/Internal/InternalNotificationsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/internal/notifications/in-app` |

### AccountStatusChanges

`Notification.Api/Controllers/Public/AccountStatusChangesController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/account-status-changes` |

### AdminEventLogs

`Notification.Api/Controllers/Public/AdminEventLogsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/notifications/event-logs` |
| GET | `/api/v1/admin/notifications/event-logs/{id:guid}` |

### AdminHealth

`Notification.Api/Controllers/Public/AdminHealthController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/health/broker` |

### AdminNotifications

`Notification.Api/Controllers/Public/AdminNotificationsController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/notifications` |

### AuctionActivity

`Notification.Api/Controllers/Public/AuctionActivityController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/auction-reserve-approval-needed` |
| POST | `/api/v1/notifications/auction-reserve-restriction` |
| POST | `/api/v1/notifications/auction-watchlist-bids` |
| POST | `/api/v1/notifications/auction-report-resolved` |

### AuctionCancellations

`Notification.Api/Controllers/Public/AuctionCancellationsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/auction-cancellations` |
| GET | `/api/v1/notifications/auction-cancellations/{notificationId:guid}` |

### AuctionDeposits

`Notification.Api/Controllers/Public/AuctionDepositsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/auction-deposits` |

### AuctionLifecycle

`Notification.Api/Controllers/Public/AuctionLifecycleController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/auction-failed` |
| POST | `/api/v1/notifications/auction-cancelled` |
| POST | `/api/v1/notifications/auction-winner-offers` |

### AuctionOrderPayments

`Notification.Api/Controllers/Public/AuctionOrderPaymentsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/auction-order-payments` |
| GET | `/api/v1/notifications/auction-order-payments/{notificationId:guid}` |

### AuctionOutbids

`Notification.Api/Controllers/Public/AuctionOutbidsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/auction-outbids` |
| GET | `/api/v1/notifications/auction-outbids/{notificationId:guid}` |

### AuctionPaymentTimeouts

`Notification.Api/Controllers/Public/AuctionPaymentTimeoutsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/auction-payment-timeouts` |
| GET | `/api/v1/notifications/auction-payment-timeouts/{notificationId:guid}` |

### AuctionSellerPaymentTimeouts

`Notification.Api/Controllers/Public/AuctionSellerPaymentTimeoutsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/auction-seller-payment-timeouts` |
| GET | `/api/v1/notifications/auction-seller-payment-timeouts/{notificationId:guid}` |

### AuctionSellerResults

`Notification.Api/Controllers/Public/AuctionSellerResultsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/auction-seller-results` |
| GET | `/api/v1/notifications/auction-seller-results/{notificationId:guid}` |

### AuctionStarts

`Notification.Api/Controllers/Public/AuctionStartsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/auction-starts` |
| GET | `/api/v1/notifications/auction-starts/{notificationId:guid}` |

### AuctionWinners

`Notification.Api/Controllers/Public/AuctionWinnersController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/auction-winners` |
| GET | `/api/v1/notifications/auction-winners/{notificationId:guid}` |

### Dispatches

`Notification.Api/Controllers/Public/DispatchesController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/dispatches` |

### Email

`Notification.Api/Controllers/Public/EmailController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/email/otp` |
| POST | `/api/v1/notifications/email/user-banned` |
| POST | `/api/v1/notifications/email/user-unbanned` |
| POST | `/api/v1/notifications/email/send` |
| POST | `/api/v1/notifications/email/seller-rejection` |

### EventLogs

`Notification.Api/Controllers/Public/EventLogsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/event-logs` |

### Health

`Notification.Api/Controllers/Public/HealthController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/notifications/health-checks` |

### InAppNotifications

`Notification.Api/Controllers/Public/InAppNotificationsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/in-app` |

### NotificationManagement

`Notification.Api/Controllers/Public/NotificationManagementController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/notifications/templates` |
| GET | `/api/v1/admin/notifications/templates/{id:guid}` |
| POST | `/api/v1/admin/notifications/templates` |
| PUT | `/api/v1/admin/notifications/templates/{id:guid}` |
| GET | `/api/v1/admin/notifications/channels` |
| PUT | `/api/v1/admin/notifications/channels/{code}` |
| GET | `/api/v1/admin/notifications/deliveries` |
| GET | `/api/v1/admin/notifications/deliveries/{id:guid}` |
| GET | `/api/v1/admin/notifications/deliveries/{id:guid}/logs` |
| POST | `/api/v1/admin/notifications/deliveries/{id:guid}/retries` |

### Notifications

`Notification.Api/Controllers/Public/NotificationsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/devices` |
| DELETE | `/api/v1/notifications/devices/{token}` |
| GET | `/api/v1/notifications/preferences` |
| PUT | `/api/v1/notifications/preferences` |
| GET | `/api/v1/notifications/me` |
| GET | `/api/v1/notifications/me/unread-count` |
| GET | `/api/v1/notifications/{id:guid}` |
| PUT | `/api/v1/notifications/{id:guid}/read-states` |
| PATCH | `/api/v1/notifications/{id:guid}/read` |
| PATCH | `/api/v1/notifications/me/read` |

### OrderBuyerCancellations

`Notification.Api/Controllers/Public/OrderBuyerCancellationsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/order-buyer-cancellations` |
| GET | `/api/v1/notifications/order-buyer-cancellations/{notificationId:guid}` |

### OrderCompletions

`Notification.Api/Controllers/Public/OrderCompletionsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/order-completions` |
| GET | `/api/v1/notifications/order-completions/{notificationId:guid}` |

### OrderDecisions

`Notification.Api/Controllers/Public/OrderDecisionsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/order-decisions` |
| GET | `/api/v1/notifications/order-decisions/{notificationId:guid}` |

### OrderPaymentTimeouts

`Notification.Api/Controllers/Public/OrderPaymentTimeoutsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/order-payment-timeouts` |
| GET | `/api/v1/notifications/order-payment-timeouts/{notificationId:guid}` |

### OrderPayments

`Notification.Api/Controllers/Public/OrderPaymentsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/order-payments` |
| GET | `/api/v1/notifications/order-payments/{notificationId:guid}` |

### OrderRefunds

`Notification.Api/Controllers/Public/OrderRefundsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/order-refunds` |
| GET | `/api/v1/notifications/order-refunds/{notificationId:guid}` |

### OrderSettlements

`Notification.Api/Controllers/Public/OrderSettlementsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/order-settlements` |
| GET | `/api/v1/notifications/order-settlements/{notificationId:guid}` |

### OtpDispatches

`Notification.Api/Controllers/Public/OtpDispatchesController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/notifications/otp-dispatches/{id:guid}` |

### PasswordChanges

`Notification.Api/Controllers/Public/PasswordChangesController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/password-changes` |

### SellerDecisions

`Notification.Api/Controllers/Public/SellerDecisionsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/seller-decisions` |

### ShipmentEvents

`Notification.Api/Controllers/Public/ShipmentEventsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/shipment-events` |
| GET | `/api/v1/notifications/shipment-events/{notificationId:guid}` |

### WalletTopups

`Notification.Api/Controllers/Public/WalletTopupsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/wallet-topups` |

### WithdrawalEvents

`Notification.Api/Controllers/Public/WithdrawalEventsController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/notifications/withdrawal-events` |

## 5. Background jobs

| Worker | What it does |
|---|---|
| `DurableOtpWorker` | Sends OTPs with persisted state, up to 3 attempts |
| `DatabaseEmailWorker` | Sends queued emails with backoff retries |
| `EmailBackgroundWorker` | In-memory email queue |
| `EventLogRetentionWorker` | Prunes old event logs; off by default |

## 6. Dependencies

| Calls | For |
|---|---|
| Brevo / SMTP / Resend | Email |
| Firebase Cloud Messaging | Push |

Service addresses come from the `*_SERVICE_URL` variables in section 3. Inside Docker they default to container names, such as `http://user-service:8001`.

## 7. Testing

```powershell
dotnet test Notification.sln
```

Test projects: `Notification.Tests`. The source contains 143 test methods (`[Fact]`/`[Theory]`); a `[Theory]` can run several cases.

## 8. Project layout

| Path | Contents |
|---|---|
| `AGENTS.md` | Instructions for AI coding agents |
| `CLAUDE.md` | Instructions for AI coding agents |
| `docker-compose.db.yml` | Optional local PostgreSQL |
| `docker-compose.fcm.yml` | Mounts Firebase credentials for push notifications |
| `docker-compose.integration.yml` | Integration test setup |
| `docker-compose.yml` | Runs the service on the shared `nexus-network` |
| `Dockerfile` | Multi-stage build: `dotnet/sdk:8.0` → `aspnet:8.0` |
| `docs/` | Detailed API notes and plans (some pages predate the current code) |
| `integrations/` | Integration assets |
| `NOTIFICATION_SERVICE_API.md` | Extra API notes |
| `Notification.Api/` | ASP.NET Core host: controllers, middleware, background workers, `Program.cs`, appsettings templates |
| `Notification.Application/` | Use cases, DTOs and interfaces; no infrastructure dependencies |
| `Notification.Domain/` | Entities, enums and pure business rules |
| `Notification.Infrastructure/` | EF Core `DbContext`, migrations, typed HttpClients for other services |
| `Notification.sln` | Solution file |
| `Notification.Tests/` | Automated tests (xUnit) |
| `nuget.config` | NuGet sources |
| `specs/` | Design specifications (some pages predate the current code) |
| `tools/` | Developer tools |

Dependencies point one way: `Api → Application → Domain`. `Infrastructure` implements the interfaces declared in `Application`.

