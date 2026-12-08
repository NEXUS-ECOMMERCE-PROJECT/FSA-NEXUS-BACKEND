# LogService

Part of the [FPT Software Nexus e-commerce backend](../README.md). Port **8004**.

Collects audit logs from every service into one place and serves them to Admins, together with security alerts and a system health view.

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

- Each service writes audit records to its own database.
- `AuditSyncWorker` periodically calls `GET /api/v1/internal/audit-logs/unsynced` on each service (with the internal key), stores the records, then calls `mark-synced`. If a source service is down, the next run picks up where it left off.
- Services can also push logs directly through `POST /api/v1/logs/batch`.

## 2. Run it

### With Docker

The shared network must exist first (`docker network create nexus-network`). The full walkthrough is in the [root README](../README.md#32-run-locally-with-docker).

```powershell
cd LogService
copy .env.example .env      # then fill in the values (section 3)
docker compose up -d --build
```

Check it: `curl http://localhost:8004/health`.

### Local database (optional)

```powershell
docker compose -f docker-compose.db.yml up -d
```

This starts `nexus-postgres-log` with the database `log_db` (user `postgres`, password `postgres`), reachable on host port 5436 (`LOG_DB_PORT`). From the service container, use:

```
Host=nexus-postgres-log;Port=5432;Database=log_db;Username=postgres;Password=postgres
```

### Without Docker

```powershell
dotnet run --project Log.Api
```

Configuration then comes from `appsettings.json` and `appsettings.Development.json`. Neither file is committed; create them from `appsettings.example.json` and `appsettings.Development.example.json`.

### Database migrations

The service applies its EF Core migrations automatically on startup.

### Swagger

Available at `http://localhost:8004/swagger` when `ASPNETCORE_ENVIRONMENT=Development` or `Swagger__Enabled=true`. The Gateway also merges this document into its own Swagger UI.

## 3. Configuration

Templates in this folder: `.env.example`, `.env.local.example`, `.env.server.example`. Docker Compose reads `.env` and maps each variable to the .NET setting on the left. On hosts without Compose (such as Render), set the .NET setting names directly.

| .NET setting (container) | `.env` variable | Default |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | `Development` |
| `ConnectionStrings__DefaultConnection` | `LOG_DB_CONNECTION` | **required** |
| `InternalSecurity__ServiceKey` | `INTERNAL_SERVICE_SECRET` | dev value in compose; set your own |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `OTEL_EXPORTER_OTLP_ENDPOINT` | (empty) |

Required: `LOG_DB_CONNECTION`. Compose refuses to start without it.

`.env`, `appsettings.json` and `appsettings.Development.json` hold real secrets and are ignored by Git. Keep `JWT_*` and `INTERNAL_SERVICE_SECRET` identical across services.

## 4. API

11 endpoints in 3 controllers, 0 of them internal (`/internal/`). Public routes are reached through the Gateway at `http://localhost:8080`; internal routes are only for other services.

**Internal security.** `InternalServiceAuthMiddleware` is enabled: calls to `/api/v1/internal/*` must carry `X-Internal-Service-Key` with the value of `INTERNAL_SERVICE_SECRET`.

### AdminAudit

`Log.Api/Controllers/Public/AdminAuditController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/admin/audit-logs` |
| GET | `/api/v1/admin/audit-logs/sync-status` |
| GET | `/api/v1/admin/audit-logs/{id:guid}` |
| GET | `/api/v1/admin/security-alerts` |
| PATCH | `/api/v1/admin/security-alerts/{id:guid}` |
| GET | `/api/v1/admin/system-health` |

### LogBatch

`Log.Api/Controllers/Public/LogBatchController.cs`

| Method | Path |
|---|---|
| POST | `/api/v1/logs/batch` |

### Log

`Log.Api/Controllers/Public/LogController.cs`

| Method | Path |
|---|---|
| GET | `/api/v1/logs` |
| GET | `/api/v1/logs/{id:guid}` |
| GET | `/api/v1/logs/event-types` |
| PUT | `/api/v1/logs/event-types/{code}` |

## 5. Background jobs

| Worker | What it does |
|---|---|
| `AuditSyncWorker` | Pulls unsynced audit logs from each service on a fixed interval |

## 6. Dependencies

| Calls | For |
|---|---|
| All other services | Pull unsynced audit logs |

Service addresses come from the `*_SERVICE_URL` variables in section 3. Inside Docker they default to container names, such as `http://user-service:8001`.

## 7. Testing

```powershell
dotnet test Log.sln
```

Test projects: `Log.Tests`. The source contains 10 test methods (`[Fact]`/`[Theory]`); a `[Theory]` can run several cases.

## 8. Project layout

| Path | Contents |
|---|---|
| `AGENTS.md` | Instructions for AI coding agents |
| `CLAUDE.md` | Instructions for AI coding agents |
| `docker-compose.db.yml` | Optional local PostgreSQL |
| `docker-compose.yml` | Runs the service on the shared `nexus-network` |
| `Dockerfile` | Multi-stage build: `dotnet/sdk:8.0` → `aspnet:8.0` |
| `docs/` | Detailed API notes and plans (some pages predate the current code) |
| `Log.Api/` | ASP.NET Core host: controllers, middleware, background workers, `Program.cs`, appsettings templates |
| `Log.Application/` | Use cases, DTOs and interfaces; no infrastructure dependencies |
| `Log.Domain/` | Entities, enums and pure business rules |
| `Log.Infrastructure/` | EF Core `DbContext`, migrations, typed HttpClients for other services |
| `Log.sln` | Solution file |
| `Log.Tests/` | Automated tests (xUnit) |
| `specs/` | Design specifications (some pages predate the current code) |

Dependencies point one way: `Api → Application → Domain`. `Infrastructure` implements the interfaces declared in `Application`.

