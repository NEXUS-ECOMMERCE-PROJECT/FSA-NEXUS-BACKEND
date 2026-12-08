<div align="center">

**English** · [Tiếng Việt](README.vi.md) · [简体中文](README.zh-CN.md)

# FPT SOFTWARE NEXUS E-COMMERCE PROJECT BACKEND

**Marketplace and live auction platform, built as .NET 8 microservices**

FSA capstone project

![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-Neon-4169E1?logo=postgresql&logoColor=white)
![Redis](https://img.shields.io/badge/Redis-cache%20%26%20rate%20limit-DC382D?logo=redis&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)
![SignalR](https://img.shields.io/badge/SignalR-realtime-0078D4)
![YARP](https://img.shields.io/badge/Gateway-YARP-6E4AFF)

[Architecture](#2-architecture) · [Run locally](#32-run-locally-with-docker) · [Deploy to Render](#34-deploy-to-render) · [Services](#4-services) · [Troubleshooting](#14-troubleshooting)

</div>

---

Buyers can check out from several shops in one payment, or join auctions that update in real time. Money moves through an internal wallet and is held until the buyer receives the goods. Sellers are paid only when an order completes, after the platform fee is deducted.

The backend is 8 .NET 8 microservices behind one API Gateway. Each service owns its own PostgreSQL database. The Next.js frontend lives in [FSA-NEXUS-FRONTEND](https://github.com/Nexus-Fe/FSA-NEXUS-FRONTEND).

## Contents
1. [What the system does](#1-what-the-system-does)
2. [Architecture](#2-architecture)
3. [Getting started](#3-getting-started)
   - [3.1 Prerequisites](#31-prerequisites)
   - [3.2 Run locally with Docker](#32-run-locally-with-docker)
   - [3.3 Run one service without Docker](#33-run-one-service-without-docker)
   - [3.4 Deploy to Render](#34-deploy-to-render)
   - [3.5 Environment variables](#35-environment-variables)
4. [Services](#4-services)
5. [Gateway](#5-gateway)
6. [Service reference](#6-service-reference)
7. [Business flows](#7-business-flows)
8. [Service-to-service communication](#8-service-to-service-communication)
9. [Security, reliability and error handling](#9-security-reliability-and-error-handling)
10. [Testing](#10-testing)
11. [CI/CD and deployment](#11-cicd-and-deployment)
12. [Code layout](#12-code-layout)
13. [Known limitations](#13-known-limitations)
14. [Troubleshooting](#14-troubleshooting)

## 1. What the system does

The system has four roles:
- **Buyer:** every new account starts here.
- **Seller:** must apply and be approved by an Admin before selling.
- **Staff** and **Admin:** run the platform.

| Need | How the system handles it |
|---|---|
| Buy from several shops at once | One `Order` splits into one `SubOrder` per shop. Each shop accepts, ships and refunds its sub-order independently |
| Don't lose money if a shop never ships | The payment is held in the wallet and only released to the seller when the sub-order completes |
| Fair auctions with instant price updates | Bidders place a deposit before bidding. New bids are pushed over SignalR to everyone watching the auction |
| Never oversell stock | Stock is reserved at checkout, committed on confirmation, and released on cancellation or expiry |
| Real shipping | GHN integration: shipping quotes, waybills, status webhooks. A shipper simulator is included for demos |
| Know who did what | Every service writes an audit log; LogService collects them in one place for Admins |

## 2. Architecture

Microservices following a 4-layer Clean Architecture. All communication is REST + JSON over HTTP: no gRPC, no message broker.

```
Frontend (Next.js) ──► Gateway :8080 ──┬──► UserService         :8001 ──► user DB
   │                    (YARP, JWT,    ├──► CatalogService      :8002 ──► catalog DB
   │                     rate limit)   ├──► CommerceService     :8003 ──► commerce DB
   │                         │         ├──► LogService          :8004 ──► log DB
   │                         ▼         ├──► AuctionService      :8005 ──► auction DB
   │                       Redis       ├──► FulfillmentService  :8006 ──► fulfillment DB ──► GHN
   │                                   ├──► NotificationService :8007 ──► notification DB ──► Brevo / SMTP / FCM
   │                                   └──► WalletService       :8008 ──► wallet DB ──► Stripe
   │
   └── SignalR: /hubs/auctions (AuctionService), /hubs/notifications (NotificationService), both through the Gateway
```

- **Single entry point:** the frontend only talks to the Gateway. The Gateway validates the JWT, attaches the user's identity as headers, and forwards the request.
- **Database per service:** one PostgreSQL database per service (Neon by default). No service reads another service's database.
- **Cross-service calls over REST:** when a service needs another service's data, it calls that service's `/api/v1/internal/...` routes through a typed HttpClient.
- **Background jobs inside each service:** payment timeouts, auction state changes, notification retries, Stripe reconciliation and similar jobs run as `BackgroundService`s inside the owning service's process.
- **Shared Redis:** the Gateway uses it for rate limiting, UserService for OTPs and caching.

## 3. Getting started

### 3.1. Prerequisites

| Tool | Needed for |
|---|---|
| Git | Cloning the repo |
| Docker Desktop | Running locally |
| .NET 8 SDK | Only for running or testing outside Docker, or applying migrations by hand |
| Neon account | Optional: cloud databases (you can use local PostgreSQL instead) |
| Render account | Only for hosting |
| Stripe, GHN, Brevo, Cloudinary keys | Optional: top-ups, real shipping, email, image upload. The system starts without them; only those features fail |

### 3.2. Run locally with Docker

**Step 1. Clone the repo**

```powershell
git clone https://github.com/quanvm737/FSA-NEXUS-BACKEND.git
cd FSA-NEXUS-BACKEND
```

**Step 2. Create the shared Docker network.** Do this once per machine.

```powershell
docker network create nexus-network
```

**Step 3. Start Redis.** The container must be named `redis`, which is the default host the services look for.

```powershell
docker run -d --name redis --network nexus-network -p 6379:6379 redis:7-alpine
```

**Step 4. Prepare the databases.** Pick one option.

*Option A: local PostgreSQL* (no account needed). Each service ships a `docker-compose.db.yml`:

```powershell
foreach ($s in "UserService","CatalogService","CommerceService","NotificationService","FulfillmentService","WalletService","LogService","AuctionService") {
  Push-Location $s; docker compose -f docker-compose.db.yml up -d; Pop-Location
}
```

| Service | DB container | Database | Host port (for DB tools) |
|---|---|---|---|
| User | `nexus-postgres-user` | `usermanagement_db` | 5433 |
| Catalog | `nexus-postgres-catalog` | `category_db` | 5434 |
| Commerce | `nexus-postgres-commerce` | `commerce_db` | 5435 |
| Log | `nexus-postgres-log` | `log_db` | 5436 |
| Auction | `nexus-postgres-auction` | `auction_db` | 5437 |
| Fulfillment | `nexus-postgres-fulfillment` | `fulfillment_db` | 5438 |
| Notification | `nexus-postgres-notification` | `notification_db` | 5439 |
| Wallet | `nexus-postgres-wallet` | `wallet_db` | 5440 |

Connection string used by a service container (user `postgres`, password `postgres`, port 5432 inside the network):

```
Host=nexus-postgres-user;Port=5432;Database=usermanagement_db;Username=postgres;Password=postgres
```

*Option B: Neon.* Create one database per service, then use a connection string in this form:

```
Host=<ep-xxx>.neon.tech;Database=<db>;Username=<user>;Password=<password>;SSL Mode=Require
```

**Step 5. Create a `.env` in each service folder.** Copy `.env.example` to `.env` in all 9 folders (including `Gateway`), then set:

1. **Database:** the connection string from step 4, in the service's variable:

   | Service | Variable |
   |---|---|
   | User | `USER_DB_CONNECTION` |
   | Catalog | `CATALOG_DB_CONNECTION` |
   | Commerce | `COMMERCE_DB_CONNECTION` |
   | Log | `LOG_DB_CONNECTION` |
   | Auction | `AUCTION_DB_CONNECTION` |
   | Fulfillment | `FULFILLMENT_DB_CONNECTION` |
   | Notification | `NOTIFICATION_DB_CONNECTION` |
   | Wallet | `WALLET_CONNECTION_STRING` |

2. **Shared secrets:** the same `JWT_SIGNATURE`, `JWT_ISSUER` and `JWT_AUDIENCE` in User, Gateway and Notification, and the same `INTERNAL_SERVICE_SECRET` in every service. To generate a random key (Git Bash):

   ```bash
   openssl rand -base64 48
   ```

3. **Service addresses:** every `*_SERVICE_URL` must be `http://<name>-service:<port>`, for example `http://user-service:8001`. Some templates contain `localhost` or `example.test`; replace them.
4. **Redis:** `REDIS_CONNECTION_STRING=redis:6379` in User and Gateway.
5. **First start of NotificationService:** set `NOTIFICATION_APPLY_MIGRATIONS=true` so it creates its tables. The other services apply their migrations automatically on startup.
6. **Optional:** `EMAIL_PROVIDER` and its key (OTP emails), `STRIPE_*`, `GHN_*`, `CLOUDINARY_*`.

**Step 6. Build and start the services.** The order matters: the Gateway goes last.

```powershell
foreach ($s in "UserService","CatalogService","CommerceService","NotificationService","FulfillmentService","WalletService","LogService","AuctionService","Gateway") {
  Push-Location $s; docker compose up -d --build; Pop-Location
}
```

The first build takes several minutes; later builds use the cache.

**Step 7. Check that everything is up**

```powershell
foreach ($p in 8001..8008 + 8080) { "{0} -> {1}" -f $p, (Invoke-WebRequest "http://localhost:$p/health" -UseBasicParsing).StatusCode }
```

All lines should show `200`. Swagger for the whole system is at http://localhost:8080/swagger.

**Step 8. Log in with a seed account.** UserService seeds four accounts, all with the password `Password123!`:

| Email | Role |
|---|---|
| `admin@nexus.com` | Admin |
| `staff@nexus.com` | Staff |
| `seller@nexus.com` | Seller |
| `buyer@nexus.com` | Buyer |

```powershell
Invoke-RestMethod -Method Post http://localhost:8080/api/v1/auth/login -ContentType "application/json" -Body '{"identifier":"admin@nexus.com","password":"Password123!"}'
```

**Step 9. Connect the frontend.** In the [FSA-NEXUS-FRONTEND](https://github.com/Nexus-Fe/FSA-NEXUS-FRONTEND) repo:

```powershell
copy .env.example .env.local     # set API_GATEWAY_URL=http://localhost:8080
npm install
npm run dev                       # http://localhost:3000
```

**Stopping:** run `docker compose down` in each folder. Add `-v` to the `docker-compose.db.yml` command if you also want to delete the local database data.

### 3.3. Run one service without Docker

```powershell
cd CatalogService
dotnet run --project Catalog.Api
```

Configuration comes from `appsettings.json` and `appsettings.Development.json`. Neither file is committed; create them from the `appsettings.example.json` and `appsettings.Development.example.json` files in the repo. Use `localhost` addresses for the other services and the host ports of the databases.

### 3.4. Deploy to Render

You will create 9 Web Services (one per folder) and 1 Key Value instance. Use the same region for everything, for example Singapore.

**Step 1. Create the databases on Neon.** Create one database per service, as in option B of section 3.2, and keep the 8 connection strings in the `Host=...;SSL Mode=Require` format.

**Step 2. Create Redis.** In Render, go to **New → Key Value** and pick the same region. After it's created, copy the internal host (`red-xxxxxxxx`). The Redis connection string for the services is:

```
red-xxxxxxxx:6379
```

**Step 3. Create one Web Service per backend service.** In Render, go to **New → Web Service**, connect the `FSA-NEXUS-BACKEND` repo, and fill in:

| Field | Value |
|---|---|
| Name | e.g. `nexus-user-service` |
| Region | Same as Redis |
| Branch | `main` |
| Language | Docker |
| Root Directory | The service folder, e.g. `UserService` |
| Dockerfile Path | `./Dockerfile` |
| Instance Type | Free for a demo; see the notes below |
| Health Check Path (Advanced) | `/health` |

Ports to set in `PORT` (step 4):

| Service | `PORT` |
|---|---|
| UserService | 8001 |
| CatalogService | 8002 |
| CommerceService | 8003 |
| LogService | 8004 |
| AuctionService | 8005 |
| FulfillmentService | 8006 |
| NotificationService | 8007 |
| WalletService | 8008 |
| Gateway | 8080 |

**Step 4. Add the environment variables.** Render doesn't use Docker Compose, so the `.env` names are not translated for you.
- **Variable names:** use the names on the left side of the `environment:` block in that service's `docker-compose.yml`, and fill in the values yourself.
- **Shared values:** put `JWT_*`, `INTERNAL_SERVICE_SECRET` and the like in an **Environment Group** and link it to every service, so you only change them in one place.

Every service:

| Variable | Value |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Development` (as in the current deployment; see the notes) |
| `PORT` | The port from the table above |
| `ConnectionStrings__DefaultConnection` | The service's connection string from step 1 |
| `InternalSecurity__ServiceKey`, `INTERNAL_SERVICE_SECRET` | The same secret in every service |
| `*_SERVICE_URL` (names as in compose) | Public URL of the target service, e.g. `NOTIFICATION_SERVICE_URL=https://nexus-notification-service.onrender.com` |

Extras per service:

| Service | Extra variables |
|---|---|
| User | `Jwt__Issuer`, `Jwt__Audience`, `Jwt__Signature`, `Redis__ConnectionString`, `CLOUDINARY_*` |
| Catalog | `CLOUDINARY_*` |
| Notification | `Jwt__Issuer`, `Jwt__Audience`, `Jwt__Signature`, `EmailProvider`, `Email__Provider`, `Brevo__*` or `Smtp__*`, `DatabaseInitialization__ApplyMigrationsOnStartup=true` |
| Wallet | `InternalSecurity__AuctionServiceKey`, `Stripe__SecretKey`, `Stripe__WebhookSecret`, `Stripe__SuccessUrl`, `Stripe__CancelUrl` |
| Fulfillment | `GHN_TOKEN`, `GHN_SHOP_ID`, `GHN_BASE_URL`, `GHN_ENVIRONMENT` |
| Gateway | See below |

The Gateway reads JWT and Redis settings directly, and needs the address of every service:

| Variable | Value |
|---|---|
| `JWT_SIGNATURE`, `JWT_ISSUER`, `JWT_AUDIENCE` | Same as UserService |
| `REDIS_CONNECTION_STRING` | `red-xxxxxxxx:6379` |
| `ReverseProxy__Clusters__user-cluster__Destinations__user-service__Address` | `https://nexus-user-service.onrender.com` |
| `ReverseProxy__Clusters__catalog-cluster__Destinations__catalog-service__Address` | `https://nexus-catalog-service.onrender.com` |
| `ReverseProxy__Clusters__commerce-cluster__Destinations__commerce-service__Address` | `https://nexus-commerce-service.onrender.com` |
| `ReverseProxy__Clusters__log-cluster__Destinations__log-service__Address` | `https://nexus-log-service.onrender.com` |
| `ReverseProxy__Clusters__auction-cluster__Destinations__auction-service__Address` | `https://nexus-auction-service.onrender.com` |
| `ReverseProxy__Clusters__fulfillment-cluster__Destinations__fulfillment-service__Address` | `https://nexus-fulfillment-service.onrender.com` |
| `ReverseProxy__Clusters__notification-cluster__Destinations__notification-service__Address` | `https://nexus-notification-service.onrender.com` |
| `ReverseProxy__Clusters__wallet-cluster__Destinations__wallet-service__Address` | `https://nexus-wallet-service.onrender.com` |
| `Cors__AllowedOrigins__0` | Your frontend URL, e.g. `https://nexus-fe.onrender.com` |

On Render the Gateway is built from Git without `appsettings.json`, so it loads the route table from `appsettings.example.json` automatically. The cluster addresses above override the `localhost` values in that file.

**Step 5. Deploy the services in order:** User → Catalog → Commerce → Notification → Fulfillment → Wallet → Log → Auction.
- Wait for each to show **Live**.
- Then open `https://<service>.onrender.com/health`.

**Step 6. Deploy the Gateway last**, then check `https://<gateway>.onrender.com/health` and `/swagger`.

**Step 7. Register the webhooks**

| Provider | Webhook URL | Then |
|---|---|---|
| Stripe | `https://<gateway>.onrender.com/api/v1/wallets/stripe/webhooks` | Copy the signing secret into `Stripe__WebhookSecret` on WalletService |
| GHN | `https://<gateway>.onrender.com/webhooks/ghn` | |

**Step 8. Point the frontend at the Gateway.** On the frontend deployment:
- set `API_GATEWAY_URL` and `REALTIME_URL` to the Gateway URL;
- add the frontend URL to `Cors__AllowedOrigins__0` on the Gateway.

**Step 9. After the first successful deploy:**
- set `DatabaseInitialization__ApplyMigrationsOnStartup=false` on NotificationService if you prefer to control migrations;
- **change the passwords of the seed accounts.**

Render redeploys a service automatically when you push to `main`. Because each service has its own Root Directory, only services with changed files are rebuilt.

**Notes**
- **Free instances sleep** after about 15 minutes without traffic. The first request then takes up to a minute, and background workers (payment timeouts, auction lifecycle, retries) pause while asleep. Use a paid instance for a reliable demo.
- **`ASPNETCORE_ENVIRONMENT=Production` disables NotificationService's startup migrations.** In that case, apply them from your machine against the Neon database:

  ```powershell
  dotnet ef database update --project Notification.Infrastructure --startup-project Notification.Api
  ```

### 3.5. Environment variables

Templates in each service folder:
- `.env.example`: the full list (every service).
- `.env.local.example`: for a local database (all except Wallet).
- `.env.server.example`: for a server deployment (all except Wallet).

| Variable | Used by | Meaning |
|---|---|---|
| `<SERVICE>_DB_CONNECTION` | Each service | PostgreSQL connection string for that service (table in step 5). **Required** for Commerce, Notification, Fulfillment, Log and Auction; compose refuses to start without it |
| `JWT_SIGNATURE` | User, Gateway, Notification | JWT signing key. Must be identical across all three |
| `JWT_ISSUER`, `JWT_AUDIENCE` | User, Gateway, Notification | Must match across services |
| `INTERNAL_SERVICE_SECRET` | All | Key sent in the `X-Internal-Service-Key` header on service-to-service calls. Required by Wallet |
| `REDIS_CONNECTION_STRING` | User, Gateway | Defaults to `redis:6379` |
| `*_SERVICE_URL` | Gateway and calling services | Address of the target service. Inside Docker, use the container name, e.g. `http://user-service:8001` |
| `GHN_TOKEN`, `GHN_SHOP_ID`, `GHN_BASE_URL` | Fulfillment | GHN account; points at the staging environment by default |
| `STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET` | Wallet | Wallet top-ups through Stripe |
| `EMAIL_PROVIDER` | Notification | `Brevo`, `Smtp` or `Resend`, plus the matching provider key |
| `CLOUDINARY_*` | User, Catalog | Storage for avatars, product images and seller documents |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | All | Sends traces to Tempo; leave empty to disable |

`.env`, `appsettings.json` and `appsettings.Development.json` hold real secrets and are never committed.

## 4. Services

| Service | Port | Responsibility | Endpoints (internal / admin) |
|---|---|---|---|
| **Gateway** | 8080 | Single entry point, JWT validation, rate limiting, forwarding | 86 routes |
| **UserService** | 8001 | Accounts, login, sessions, sellers, reputation, abuse reports | 105 (19 / 34) |
| **CatalogService** | 8002 | Categories, products, variants (SKUs), images, product reviews | 75 (19 / 8) |
| **CommerceService** | 8003 | Cart, checkout quotes, orders, discounts, refunds, auction orders | 88 (8 / 13) |
| **LogService** | 8004 | Audit log collection, security alerts, system health | 11 (0 / 6) |
| **AuctionService** | 8005 | Auctions, deposits, real-time bidding, winners | 75 (11 / 21) |
| **FulfillmentService** | 8006 | Warehouses, stock, reservations, GHN waybills, shipping quotes | 83 (38 / 2) |
| **NotificationService** | 8007 | In-app notifications, email, OTP, push, templates | 83 (4 / 15) |
| **WalletService** | 8008 | Wallets, holds, Stripe top-ups, withdrawals, double-entry ledger, reconciliation | 90 (23 / 34) |

Endpoint counts come from the `[HttpGet]`, `[HttpPost]`, ... attributes on controllers. About 610 in total.

## 5. Gateway

The Gateway is built on YARP. It has no database and no business logic.

### Request pipeline

| Step | Middleware | What it does |
|---|---|---|
| 1 | `GlobalExceptionMiddleware` | Catches every error and returns `application/problem+json` with a `traceId` |
| 2 | `ClientContextMiddleware` | **Anti-spoofing:** external requests that set `x-user-id`, `x-user-roles`, `x-user-permissions` or `x-internal-service-key` themselves get a 403. Also blocks `/api/v1/notifications/email/*` from outside |
| 3 | CORS | `AllowFrontend` policy with credentials for SignalR; restricted to `Cors:AllowedOrigins` when configured |
| 4 | Authentication / Authorization | Validates the JWT Bearer token (issuer, audience, signature) |
| 5 | `SensitiveRateLimitMiddleware` | Per-IP limits on sensitive routes (table below). Counts in Redis, falls back to memory if Redis fails |
| 6 | `AdminAuthorizationGuardMiddleware` | `/api/v1/admin/*` and `/api/v1/auction-settlements` require the `admin`, `staff` or `administrator` role. Returns 401 when not logged in, 403 for the wrong role |
| 7 | `IdempotencyGuardMiddleware` | For POST/PUT/PATCH with an `Idempotency-Key` header: an empty key or one longer than 128 characters returns 400 |
| 8 | `ResponseEnvelopeMiddleware` | Normalizes the response format |
| 9 | YARP | Attaches the user's identity as headers and forwards to the target service |

### Rate limits

| Route | Limit per IP |
|---|---|
| `POST /api/v1/auth/login` | 10 requests / 60 s |
| `POST /api/v1/auth/register` | 5 requests / 300 s |
| `POST /api/v1/auth/otp/verify` | 5 requests / 60 s |
| `POST /api/v1/auth/otp/resend` | 3 requests / 60 s |

Going over the limit returns `429` with a `Retry-After` header.

### Route table

Routes are declared under `ReverseProxy:Routes`.
- **Without `appsettings.json`** (a fresh clone, or a Docker build from Git as on Render): the Gateway loads `appsettings.example.json`, which is the canonical, committed copy.
- **With a local `appsettings.json`:** that file wins. After pulling new code, copy the `Routes` section over from the example file, or new routes return 404.
- **Service addresses** (`Clusters`) are overridden by environment variables: `*_SERVICE_URL` through Docker Compose, or `ReverseProxy__Clusters__...` on Render.
- **Internal routes:** `/api/v1/internal/*` is not declared, so calling it from outside returns 404.

## 6. Service reference

Every service exposes:
- `GET /health`;
- `GET /api/v1/internal/audit-logs/unsynced` and `POST /api/v1/internal/audit-logs/mark-synced`, which LogService uses to pull audit logs (section 6.8).

### 6.1. UserService (8001)

Owns identity and everything tied to a person: accounts, login sessions, seller profiles and reputation.

| Area | Path | What it does |
|---|---|---|
| Authentication | `/api/v1/auth/*` | Sign-up with email OTP, login by email or username, Google sign-in, refresh token, log out of one or all devices, forgot and change password |
| Me | `/api/v1/me/*` | Profile, avatar, address book (with a default address), active sessions, reputation, penalties, submitted reports |
| Sellers | `/api/v1/sellers/*` | Seller application (OTP and documents), application status, shop profile, showcase page, public shop list |
| Public users | `/api/v1/users/*` | Profile, reputation history, reviews received, abuse reports with attachments |
| Seller reviews | `/api/v1/reviews/*` | Review eligibility, submit a review, upload files |
| Reputation | `/api/v1/reputation/policy` | Scoring policy |
| Admin | `/api/v1/admin/*` | Users (create, edit, ban, unban, assign roles, adjust score), approve or reject seller applications, suspend sellers, handle reports and penalties, hide reviews, auction violations, system configs with change history |

Built-in roles: `Buyer`, `Seller`, `Staff`, `Support`, `Admin`/`Administrator`. JWTs expire after 60 minutes and are renewed with a refresh token.

The reputation threshold for becoming a seller and a new seller's starting score are configurable (`SystemConfigs`); Admins change them through `/api/v1/admin/configs`.

**Calls:** Notification (OTP, account emails), Fulfillment (create a warehouse for a newly approved seller), Commerce (review eligibility).

**Background jobs:**
- `SellerWarehouseRetryWorker`: recreates a seller's warehouse if creation failed at approval time.
- `NotificationRetryWorker`: resends failed notifications.

### 6.2. CatalogService (8002)

| Area | Path | What it does |
|---|---|---|
| Categories | `/api/v1/categories/*` | Category tree; Admins create, edit, delete |
| Products | `/api/v1/products/*` | List, search, detail, create, edit, change status, images, add variants, set default variant |
| Auction products | `/api/v1/products/auction*` | Create products for auctions; batch category matching (up to 100 products) for AuctionService |
| Variants (SKUs) | `/api/v1/variants/*` | Edit price, attributes, status and images per variant |
| Images | `/api/v1/images/*` | Reorder, delete |
| Seller's own | `/api/v1/seller/products/*` | My products, my auction products, SKU code suggestions |
| Product reviews | `/api/v1/products/{id}/reviews`, `/api/v1/reviews/*` | Rating summary, list, eligibility, submit, edit, delete |
| Product reports | `/api/v1/products/{id}/reports` | Users report a product |
| Admin | `/api/v1/admin/products`, `/admin/reviews`, `/admin/reports/products` | Moderate products, reviews and reports |

Internal routes for Commerce and Auction:
- Batch SKU lookup and checks that a SKU is still sellable.
- Validation when a buyer switches variants in the cart.
- Marking items as ordered.
- Locking and unlocking products that are up for auction.

**Calls:** Fulfillment (initialize stock for new SKUs), User (seller info), Notification.

**Background jobs:** `InventoryInitializationWorker` retries stock initialization for SKUs whose first call to Fulfillment failed.

### 6.3. CommerceService (8003)

The heart of the purchase flow. It holds carts, prices orders, creates orders, and coordinates payment, shipping and refunds with the other services.

| Area | Path | What it does |
|---|---|---|
| Cart | `/api/v1/carts/me/*` | Add, change quantity, switch variant, remove, group by shop, price, pre-checkout validation, merge a guest cart |
| Quotes | `/api/v1/checkouts/quote` | Time-limited quote (items, shipping per shop, discounts); recalculated when the address or carrier changes |
| Orders | `/api/v1/orders/*` | Create, pay, view, change address, view shipments and refunds |
| Sub-orders | `/api/v1/sub-orders/*` | Seller accepts or rejects; buyer confirms receipt, cancels, requests a refund, opens a dispute; shipment timeline, financial breakdown, recreate waybill |
| Discounts | `/api/v1/discounts/*` | Sellers create codes; buyers see usable codes, validate a code, get the best-code recommendation |
| Refunds | `/api/v1/refunds/*` | List, approve, reject |
| Auction orders | `/api/v1/auction-orders/*` | Orders created from auctions: choose address, pay, seller accepts or rejects, confirm receipt, cancel |
| Admin | `/api/v1/admin/*` | All orders and sub-orders, revenue, shipping costs, platform fee, refund fund, revoke buyer-refusal penalties |

Sub-order states: `PendingPayment → Paid → SellerAccepted → Shipping → Shipped → Delivered → Completed`, with side branches `Cancelled`, `Expired`, `Refunded` and `Returning`.

The platform fee defaults to 5% (`PlatformFee:DefaultPercent`) and Admins can change it. A buyer who refuses delivery with a GHN reason code from the configured list loses 5 reputation points.

**Calls:** Wallet (payment, holds and payouts), Catalog (prices, SKU status), Fulfillment (stock reservations, shipping quotes, waybills), User (addresses, reputation), Auction (auction results), Notification.

**Background jobs:**

| Worker | What it does |
|---|---|
| `PaymentTimeoutWorker` | Cancels orders past their payment deadline, releases stock, retries failed refunds |
| `DeliveredAutoCompleteWorker` | Completes delivered sub-orders after 3 days if the buyer hasn't confirmed |
| `SettlementRetryWorker` | Retries seller payouts and returns voucher subsidies for cancelled sub-orders |
| `AuctionFinancialRetryWorker`, `AuctionCallbackRetryWorker` | Retry auction payment steps and report results back to AuctionService |
| `NotificationOutboxWorker` | Sends queued notifications to NotificationService |

### 6.4. AuctionService (8005)

| Area | Path | What it does |
|---|---|---|
| Auctions | `/api/v1/auctions/*` | List, detail, create, edit, cancel, recreate, status history, result |
| Bids | `/api/v1/auctions/{id}/bids`, `/api/v1/me/bids` | Place a bid, bid history |
| Deposits | `/api/v1/auctions/{id}/deposits`, `/api/v1/me/deposits` | Required deposit, place a deposit, my deposits |
| Buy now | `/api/v1/auctions/{id}/buy-now` | Buy immediately at the buy-now price |
| Winners | `.../winner-offers/*`, `.../second-chance/*` | Accept or decline the offer to buy; offer the next-highest bidder a second chance when the winner backs out |
| Reserve price | `.../reserve-approval/*` | Seller decides whether to sell when the final price is below the reserve |
| Watchlist | `/api/v1/auctions/{id}/watch`, `/api/v1/me/watchlist` | Follow auctions |
| Seller's own | `/api/v1/seller/auctions/*` | My auctions, participants, bid history, pricing; statistics and history for a seller |
| Reports | `/api/v1/auctions/{id}/reports` | Report an auction |
| Admin | `/api/v1/admin/auctions/*`, `/admin/auction-configs/*` | Approve, reject, force-cancel, reschedule, invalidate a bid, reconcile deposits, configs (including the deposit policy) |

Auction states: `Draft`, `PendingApproval`, `Scheduled`, `Running`, `Ended`, `Settled`, `Failed`, `Cancelled`.

Sellers need **at least 60 reputation points** to create an auction.

**Real time:** SignalR hub at `/hubs/auctions`.
- `JoinAuction(auctionId)` joins the `auction:{id}` group and starts receiving new bids.
- `LeaveAuction` leaves the group.

**Calls:** Catalog (lock products, mark as sold), User (bid eligibility, reputation, violations), Wallet (hold and release deposits), Commerce (create the winner's order), Notification.

**Background jobs:**
- `AuctionLifecycleWorker` scans every 5 seconds (`AuctionLifecycle:IntervalSeconds`, 1 to 300):
  - moves auctions `Scheduled → Running` at the start time, and `Running → Ended/Failed` at the end time;
  - closes expired winner offers;
  - processes each auction in its own scope, so a failure in one auction never affects another.
- Sync jobs with Catalog and Commerce, and a notification dispatcher.

### 6.5. FulfillmentService (8006)

| Area | Path | What it does |
|---|---|---|
| Warehouses | `/api/v1/warehouses/*` | Seller warehouses: create, edit, enable or disable |
| Stock | `/api/v1/inventories/*` | View, adjust, batch adjust, import from a file (preview, then commit), alert thresholds, low stock, dead stock, analytics, stock movement ledger (exportable) |
| Shipping | `/api/v1/shipping/*` | Provinces, districts, wards; GHN services; pickup shifts; quotes |
| Shipments | `/api/v1/shipments/*` | List, detail, track by waybill number, cancel, print label, sync status, confirm returns |
| Webhook | `POST /webhooks/ghn` | GHN pushes waybill status updates |
| Simulator | `/api/v1/shipments/{tracking}/simulate-shipper-status` | Simulates a shipper changing status, for demos without real GHN |
| Admin | `/api/v1/admin/fulfillment/*` | Dashboard, webhook history |

This service has the most internal routes (38), used for:
- stock reservations: reserve, commit, release, batch release, auto-expire;
- holding stock for auctions;
- creating and cancelling waybills;
- shipping quotes and address validation.

**Calls:** GHN, Commerce (delivery updates), Notification.

**Background jobs:**
- `ReservationAutoExpireWorker`: releases expired reservations.
- `CommerceDeliveryNotificationWorker`: tells Commerce when a waybill changes status.

### 6.6. NotificationService (8007)

| Area | Path | What it does |
|---|---|---|
| Mine | `/api/v1/notifications/me`, `/{id}` | List, unread count, mark one or all as read |
| Preferences | `/api/v1/notifications/preferences` | Turn each notification type on or off |
| Devices | `/api/v1/notifications/devices` | Register and remove push (FCM) tokens |
| Incoming events | `/api/v1/notifications/<event-type>` | About 30 event types sent by other services, grouped below |
| Email | `/api/v1/notifications/email/*` | OTP, account banned and unbanned emails. The Gateway blocks this group from outside |
| Admin | `/api/v1/admin/notifications/*` | Templates, channels, delivery history and per-attempt logs, resend, event log, worker health |

Incoming event types:
- **Orders:** payment, seller decision, completion, refund, settlement.
- **Auctions:** start, outbid, win, failure, cancellation, deposit, payment timeout.
- **Shipments.**
- **Wallet:** top-up, withdrawal.
- **Accounts:** password change, ban.
- **Seller approval.**

**Channels:**
- **In-app:** stored in the database and pushed live over SignalR at `/hubs/notifications` (login required).
- **Email:** through Brevo, SMTP or Resend, selected by `EMAIL_PROVIDER`.
- **Push:** through Firebase Cloud Messaging; needs `FCM_PROJECT_ID` and a credentials file (`docker-compose.fcm.yml`).

**Background jobs:**
- `DurableOtpWorker`: sends OTPs with persisted state, up to 3 attempts.
- `DatabaseEmailWorker`, `EmailBackgroundWorker`: email queue with backoff retries.
- `EventLogRetentionWorker`: prunes old event logs; off by default.

### 6.7. WalletService (8008)

| Area | Path | What it does |
|---|---|---|
| My wallet | `/api/v1/wallets/me`, `/transactions` | Balance, transaction history |
| Top-ups | `/api/v1/wallets/topups/*` | Create a Stripe checkout session, resume an unfinished one, check status |
| Webhook | `POST /api/v1/wallets/stripe/webhooks` | Stripe reports payment results |
| Withdrawals | `/api/v1/wallets/withdrawals/*`, `/bank-accounts/*` | Bank accounts, withdrawal requests, cancellation |
| Transfers | `/api/v1/wallets/transfers` | Move money between two wallets |
| Holds | `/api/v1/wallets/holds/*` | Hold, release, capture, refund a captured hold; used for auction deposits and order payments |
| Order payment | `/api/v1/wallets/checkout/direct/*` | Charge an order, resume, cancel |
| Admin | `/api/v1/admin/wallets/*` | Wallet list, freeze and unfreeze, balance adjustments, withdrawal approval, refund fund, voucher subsidy budgets, platform revenue, ledger (journal, trial balance, cash flow), reconciliation (runs, findings), Stripe mismatch handling |

Money is recorded in a **double-entry ledger**: every transaction produces balanced debit and credit entries. Admins can open the trial balance to check that total debits equal total credits.

The 23 internal routes serve Commerce and Auction: payment, seller payouts, refunds, subsidy holds and payment expiry. Wallet checks the internal key with the `RequireInternalServiceKey` and `RequireAuctionServiceKey` attributes on each action.

**Background jobs:**
- `JournalPostingWorker`: posts journal entries to the ledger.
- `StripeTopupReconciliationWorker`: reconciles Stripe top-ups that are still pending.
- `WithdrawalNotificationRetryWorker`: resends withdrawal notifications.

### 6.8. LogService (8004)

| Area | Path | What it does |
|---|---|---|
| Logs | `/api/v1/logs/*` | Search logs, event types |
| Batch ingest | `POST /api/v1/logs/batch` | Other services push logs in batches |
| Admin | `/api/v1/admin/audit-logs/*`, `/security-alerts/*`, `/system-health` | Audit logs, sync status, security alerts, system health |

**How audit logs are collected:**
1. Each service writes audit records to its own database.
2. LogService's `AuditSyncWorker` periodically calls each service's `GET /api/v1/internal/audit-logs/unsynced` (with the internal key).
3. After saving the records, it calls `mark-synced`.
4. If a source service is down, the next run picks up where it left off, so no records are lost.

## 7. Business flows

### Purchase
1. The buyer adds products to the cart. Commerce checks price and SKU status with Catalog.
2. `POST /checkouts/quote`: Commerce gets per-shop shipping costs from Fulfillment, applies discounts, and returns a time-limited quote.
3. `POST /orders`: creates the order and its sub-orders. Fulfillment reserves the stock.
4. `POST /orders/{id}/pay`: Wallet charges the wallet and holds the money. If payment never arrives, `PaymentTimeoutWorker` cancels the order and releases the stock.
5. The seller accepts the sub-order. Fulfillment creates a GHN waybill.
6. GHN sends webhooks. Fulfillment updates the status and notifies Commerce.
7. The buyer confirms receipt, or the system completes the sub-order automatically after 3 days.
8. Wallet pays the seller minus the platform fee. On failure, `SettlementRetryWorker` retries.

### Auction
1. A seller with at least 60 reputation points creates an auction product and an auction. The auction waits for Admin approval.
2. After approval the auction is `Scheduled`. At the start time, `AuctionLifecycleWorker` moves it to `Running`.
3. Bidders place a deposit (held by Wallet), then bid. New bids are pushed over `/hubs/auctions`.
4. At the end time the auction moves to `Ended`.
   - Final price below the reserve: the seller decides whether to sell.
   - The winner doesn't buy: the next-highest bidder gets a second chance.
5. Commerce creates an auction order. The winner pays, and shipping works like a normal order.
6. Losing bidders' deposits are released. The auction ends as `Settled` or `Failed`.

### Wallet top-up
1. `POST /wallets/topups/stripe`: Wallet creates a Stripe checkout session and returns the link to the frontend.
2. The user pays on Stripe.
3. Stripe calls the webhook. Wallet credits the balance and posts to the ledger.
4. If the webhook never arrives, `StripeTopupReconciliationWorker` asks Stripe directly.

### Becoming a seller
1. The buyer sends `POST /sellers/registration`, verifies the email OTP, and uploads documents.
2. An Admin reviews the application under `/admin/seller-registrations`.
3. On approval, UserService grants the Seller role and asks Fulfillment to create a warehouse. If that fails, `SellerWarehouseRetryWorker` retries.

## 8. Service-to-service communication

| Caller | Callee | Purpose |
|---|---|---|
| User | Notification | OTP, account emails |
| User | Fulfillment | Create warehouses for new sellers |
| Catalog | Fulfillment | Initialize stock for new SKUs |
| Commerce | Catalog, Fulfillment, Wallet, User | Prices, stock, shipping, waybills, payment, addresses |
| Auction | Catalog, User, Wallet, Commerce | Product locks, bid eligibility, deposits, winner orders |
| Fulfillment | Commerce | Delivery status |
| Log | All | Pull unsynced audit logs |
| Every service | Notification | Send notifications |

- Cross-service routes live under `/api/v1/internal/...`, with the same prefix in every service.
- The caller sends an `X-Internal-Service-Key` header with the value of `INTERNAL_SERVICE_SECRET`.
- How strictly this key is enforced currently varies by service; see section 13.

Common response format:
- Success: `200` (with a body), `201` (created), `204` (no body).
- Errors follow RFC 9110 as `application/problem+json`, with `errorCode`, `detail`, `traceId` and `timestamp`.

## 9. Security, reliability and error handling

- **Authentication:**
  - HMAC-signed JWTs that expire after 60 minutes, with refresh tokens.
  - Users can view and revoke individual sessions.
  - Google sign-in is supported.
- **Anti-spoofing:** only the Gateway may set `x-user-*` headers. External requests that set them are blocked.
- **Authorization:**
  - The Gateway blocks admin routes up front, and services check again.
  - Services enforce resource ownership; for example, a seller can only edit their own products.
- **Brute-force and OTP spam protection:** per-IP rate limits at the Gateway (section 5).
- **No double charges:** transaction-creating APIs accept an `Idempotency-Key` header.
- **Money:**
  - Double-entry ledger with periodic reconciliation and reconciliation against Stripe.
  - Admins can freeze a suspicious wallet.
- **Failures in other services:**
  - When a core step fails (payment, stock deduction), the user gets a clear error.
  - Side steps (notifications, warehouse creation, payouts) are queued and retried by workers, so they never break the main transaction.
- **Request tracing:** every response carries an `X-Trace-Id` header. Set `OTEL_EXPORTER_OTLP_ENDPOINT` to follow a request's full path in Grafana Tempo.

## 10. Testing

Each service has its own xUnit test project. Run from the service folder:

```powershell
cd CommerceService
dotnet test
```

| Service | Test project | Test methods (`[Fact]`/`[Theory]`) |
|---|---|---|
| UserService | `User.Tests` | 541 |
| CatalogService | `Catalog.Tests` | 77 |
| CommerceService | `tests/Commerce.UnitTests` | 653 |
| NotificationService | `Notification.Tests` | 143 |
| FulfillmentService | `tests/Fulfillment.UnitTests`, `tests/Fulfillment.Api.Tests` | 231 |
| WalletService | `Wallet.Tests` | 526 |
| LogService | `Log.Tests` | 10 |
| AuctionService | `Auction.Tests` | 70 |
| Gateway | `Gateway.Tests` | 65 |

About 2,300 test methods in total. A `[Theory]` can run several cases, so the number of executed cases is higher.

These counts come from the source code, not from a test run.

LogService and AuctionService have few tests relative to their complexity.

## 11. CI/CD and deployment

**Deployment:** Render redeploys a service when you push to `main`. Because each Web Service has its own Root Directory, only services with changed files are rebuilt. Setup is in section 3.4.

**CI workflows:**
- Each service folder still contains the `.github/workflows/ci-cd.yml` from its original repo. That workflow builds the image on pull requests, and on pushes to `dev` it pushes to Docker Hub and calls a Render deploy hook.
- **GitHub only runs workflows from the repository's root `.github/workflows/`**, so these files do not run in this repo. They are kept for reference.
- To get CI here, add a root workflow that runs `dotnet test` for each service folder.

Images build on `mcr.microsoft.com/dotnet/sdk:8.0` and run on `aspnet:8.0`.

## 12. Code layout

Every service follows the same template (CatalogService as an example):

```
CatalogService/
  Catalog.Api/              Controllers, middleware, background workers, Program.cs, appsettings
  Catalog.Application/      Use cases, DTOs, interfaces (no infrastructure dependencies)
  Catalog.Domain/           Entities, enums, pure business rules
  Catalog.Infrastructure/   EF Core DbContext, migrations, HttpClients for other services
  Catalog.Tests/            Automated tests
  Dockerfile
  docker-compose.yml        Runs the service on the nexus-network network
  docker-compose.db.yml     Local PostgreSQL (optional)
  .env.example              Environment variable template
  docs/, specs/             API docs and specifications
```

Dependencies point one way: `Api → Application → Domain`. `Infrastructure` implements the interfaces that `Application` declares.

The Gateway breaks the template because it has no business logic:

```
Gateway/
  Gateway/
    Authentication/   JWT, plus a dedicated scheme for AuctionService notifications
    Middlewares/      Global/ (errors, anti-spoofing, response format), Features/ (rate limit, admin, idempotency)
    Transforms/       Attaches the user's identity to forwarded headers
    Extensions/       Combined Swagger, OpenTelemetry
  Gateway.Tests/
```

| Folder | Contents |
|---|---|
| `UserService/` | Accounts, sellers, reputation |
| `CatalogService/` | Products, categories |
| `CommerceService/` | Cart, orders |
| `LogService/` | Audit logs |
| `AuctionService/` | Auctions |
| `FulfillmentService/` | Warehouses, shipping |
| `NotificationService/` | Notifications |
| `WalletService/` | Wallets, payments |
| `Gateway/` | API Gateway |

## 13. Known limitations

- **Internal key enforcement is inconsistent:**
  - Notification, Fulfillment and Log enable the `X-Internal-Service-Key` middleware.
  - Wallet and Auction check the key with attributes on their internal actions and controllers.
  - User, Catalog and Commerce have the middleware switched off (its registration is commented out). Only a few of their internal endpoints, such as the audit-log routes, check the key themselves; the rest accept calls from anyone on the internal network.
  - The Gateway does not expose internal routes, but enforcement should be turned back on everywhere before a real deployment.
- **Synchronous call chains:** all communication is synchronous REST. One slow service slows the whole chain. Recovery relies on retry workers; there is no full circuit breaker yet.
- **Local Gateway routes can go stale:** a local `appsettings.json` overrides the example file, so it must be updated by hand when routes are added.
- **Cross-environment calls:** `.env` can point `*_SERVICE_URL` at the Render deployment. The local Gateway then calls the cloud services instead of the containers you just built.
- **Some docs are out of date:** parts of `docs/`, `specs/` and the per-service READMEs still mention gRPC and RabbitMQ. When docs and code disagree, the code is right.
- **No CI at the repo root yet** (section 11).
- **Push notifications and Resend are not preconfigured:** fill in `FCM_*` and `RESEND_*` yourself.
- **GHN uses the staging environment;** the shipper simulator is for demos only.
- **Thin test coverage:** LogService and AuctionService have few tests compared with the rest.

## 14. Troubleshooting

| Symptom | Fix |
|---|---|
| `network nexus-network declared as external, but could not be found` | Run `docker network create nexus-network` |
| `COMMERCE_DB_CONNECTION is required` (or another `*_DB_CONNECTION`) | `.env` is missing or has no connection string. Copy it from `.env.example` and fill it in |
| `INTERNAL_SERVICE_SECRET must be set` when starting Wallet | Add the variable to `WalletService/.env` |
| NotificationService fails with "relation ... does not exist" | Its tables were never created. Set `NOTIFICATION_APPLY_MIGRATIONS=true` (Render: `DatabaseInitialization__ApplyMigrationsOnStartup=true`) and restart |
| 404 through the Gateway, but the service works when called directly | The route is missing from your local `Gateway/appsettings.json`. Copy `ReverseProxy:Routes` from `appsettings.example.json`, or delete the local file, then rebuild the Gateway |
| 502 from the Gateway on Render | A `ReverseProxy__Clusters__...__Address` variable is missing or wrong, or the target service is asleep. Open the service's `/health` directly |
| Every authenticated request returns 401 | `JWT_SIGNATURE`, `JWT_ISSUER` or `JWT_AUDIENCE` differ between User, Gateway and Notification |
| 403 "forbidden identity header" | The client is sending `x-user-*` headers. Remove them; the Gateway adds them itself |
| CORS error in the browser | Add the frontend URL to `Cors__AllowedOrigins__0` on the Gateway |
| 429 on login or OTP | You hit the rate limit. Wait for the time given in `Retry-After` |
| Code changes have no effect | The Gateway points at the Render services. Change `*_SERVICE_URL` in `Gateway/.env` to `http://<name>-service:<port>` and restart the Gateway |
| OTP emails never arrive | Check `EMAIL_PROVIDER` and the matching key in `NotificationService/.env`; read the `nexus-notification-service` logs |
| First request on Render takes a minute | The free instance was asleep. Wait, or use a paid instance |
| Port already in use | Change `<SERVICE>_PORT` in that service's `.env` |
| `.env` changes have no effect | Run `docker compose up -d` again to recreate the container |
