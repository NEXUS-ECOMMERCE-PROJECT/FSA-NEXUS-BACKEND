<div align="center">

[English](README.md) · [Tiếng Việt](README.vi.md) · **简体中文**

# FPT SOFTWARE NEXUS E-COMMERCE PROJECT BACKEND

**电商与在线拍卖平台，基于 .NET 8 微服务构建**

FSA 毕业项目

![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-Neon-4169E1?logo=postgresql&logoColor=white)
![Redis](https://img.shields.io/badge/Redis-cache%20%26%20rate%20limit-DC382D?logo=redis&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)
![SignalR](https://img.shields.io/badge/SignalR-realtime-0078D4)
![YARP](https://img.shields.io/badge/Gateway-YARP-6E4AFF)

[架构](#2-架构) · [本地运行](#32-使用-docker-本地运行) · [部署到 Render](#34-部署到-render) · [服务列表](#4-服务列表) · [常见问题](#14-常见问题)

</div>

---

买家可以一次付款同时购买多家店铺的商品，也可以参与实时更新的拍卖。资金通过平台内部钱包流转，在买家收货之前一直处于冻结状态。订单完成并扣除平台佣金后，卖家才会收到货款。

后端由 8 个 .NET 8 微服务和 1 个 API 网关组成，每个服务拥有独立的 PostgreSQL 数据库。Next.js 前端位于 [FSA-NEXUS-FRONTEND](https://github.com/Nexus-Fe/FSA-NEXUS-FRONTEND) 仓库。

## 目录
1. [系统功能](#1-系统功能)
2. [架构](#2-架构)
3. [安装与运行](#3-安装与运行)
   - [3.1 准备工作](#31-准备工作)
   - [3.2 使用 Docker 本地运行](#32-使用-docker-本地运行)
   - [3.3 不使用 Docker 运行单个服务](#33-不使用-docker-运行单个服务)
   - [3.4 部署到 Render](#34-部署到-render)
   - [3.5 环境变量](#35-环境变量)
4. [服务列表](#4-服务列表)
5. [网关](#5-网关)
6. [各服务详解](#6-各服务详解)
7. [主要业务流程](#7-主要业务流程)
8. [服务间通信](#8-服务间通信)
9. [安全 可靠性与错误处理](#9-安全-可靠性与错误处理)
10. [测试](#10-测试)
11. [CI/CD 与部署](#11-cicd-与部署)
12. [代码结构](#12-代码结构)
13. [当前局限](#13-当前局限)
14. [常见问题](#14-常见问题)

## 1. 系统功能

系统共有四种角色：
- **Buyer**（买家）：所有新注册账号默认为买家。
- **Seller**（卖家）：需提交申请并经 Admin 审核通过后才能开店。
- **Staff** 和 **Admin**：负责平台运营。

| 需求 | 系统的做法 |
|---|---|
| 一次购买多家店铺的商品 | 一个订单（`Order`）按店铺拆分为多个子订单（`SubOrder`），每家店铺独立接单、发货、退款 |
| 店铺不发货时买家不受损失 | 货款冻结在钱包中，子订单完成后才结算给卖家 |
| 公平的拍卖，出价实时可见 | 出价前须缴纳保证金；新出价通过 SignalR 推送给所有正在观看的用户 |
| 不超卖 | 下单时预占库存，确认后正式扣减，取消或超时则释放 |
| 真实物流 | 对接 GHN：运费报价、创建运单、接收状态回调；附带快递员模拟器用于演示 |
| 操作可追溯 | 每个服务都写审计日志，由 LogService 统一汇总供 Admin 查询 |

## 2. 架构

微服务采用四层 Clean Architecture。所有通信均为基于 HTTP 的 REST + JSON，不使用 gRPC，也不使用消息队列。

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
   └── SignalR: /hubs/auctions (AuctionService), /hubs/notifications (NotificationService)，均经过网关
```

- **唯一入口：** 前端只调用网关。网关校验 JWT，把用户身份写入请求头后再转发。
- **一服务一数据库：** 每个服务一个 PostgreSQL 数据库（默认使用 Neon），任何服务都不直接读取其他服务的数据库。
- **服务间用 REST 调用：** 需要其他服务的数据时，通过 typed HttpClient 调用对方的 `/api/v1/internal/...` 路由。
- **后台任务在各自服务内运行：** 支付超时、拍卖状态流转、通知重发、Stripe 对账等任务以 `BackgroundService` 形式运行在所属服务的进程中。
- **共享 Redis：** 网关用于限流，UserService 用于 OTP 和缓存。

## 3. 安装与运行

### 3.1. 准备工作

| 工具 | 用途 |
|---|---|
| Git | 克隆仓库 |
| Docker Desktop | 本地运行 |
| .NET 8 SDK | 仅在 Docker 之外运行或测试、或手动执行迁移时需要 |
| Neon 账号 | 可选：云数据库（也可以改用本地 PostgreSQL） |
| Render 账号 | 仅部署时需要 |
| Stripe、GHN、Brevo、Cloudinary 密钥 | 可选：充值、真实物流、邮件、图片上传。缺少密钥时系统仍可启动，只是这些功能会失败 |

### 3.2. 使用 Docker 本地运行

**第 1 步：克隆仓库**

```powershell
git clone https://github.com/quanvm737/FSA-NEXUS-BACKEND.git
cd FSA-NEXUS-BACKEND
```

**第 2 步：创建共享 Docker 网络。** 每台机器只需执行一次。

```powershell
docker network create nexus-network
```

**第 3 步：启动 Redis。** 容器必须命名为 `redis`，这是各服务默认连接的主机名。

```powershell
docker run -d --name redis --network nexus-network -p 6379:6379 redis:7-alpine
```

**第 4 步：准备数据库。** 二选一。

*方案 A：本地 PostgreSQL*（无需账号）。每个服务都自带 `docker-compose.db.yml`：

```powershell
foreach ($s in "UserService","CatalogService","CommerceService","NotificationService","FulfillmentService","WalletService","LogService","AuctionService") {
  Push-Location $s; docker compose -f docker-compose.db.yml up -d; Pop-Location
}
```

| 服务 | 数据库容器 | 数据库名 | 主机端口（供数据库工具连接） |
|---|---|---|---|
| User | `nexus-postgres-user` | `usermanagement_db` | 5433 |
| Catalog | `nexus-postgres-catalog` | `category_db` | 5434 |
| Commerce | `nexus-postgres-commerce` | `commerce_db` | 5435 |
| Log | `nexus-postgres-log` | `log_db` | 5436 |
| Auction | `nexus-postgres-auction` | `auction_db` | 5437 |
| Fulfillment | `nexus-postgres-fulfillment` | `fulfillment_db` | 5438 |
| Notification | `nexus-postgres-notification` | `notification_db` | 5439 |
| Wallet | `nexus-postgres-wallet` | `wallet_db` | 5440 |

服务容器使用的连接字符串（用户 `postgres`，密码 `postgres`，网络内端口 5432）：

```
Host=nexus-postgres-user;Port=5432;Database=usermanagement_db;Username=postgres;Password=postgres
```

*方案 B：Neon。* 为每个服务创建一个数据库，连接字符串格式如下：

```
Host=<ep-xxx>.neon.tech;Database=<db>;Username=<user>;Password=<password>;SSL Mode=Require
```

**第 5 步：在每个服务目录下创建 `.env`。** 在全部 9 个目录（包括 `Gateway`）中把 `.env.example` 复制为 `.env`，然后填写：

1. **数据库：** 把第 4 步的连接字符串填入对应变量：

   | 服务 | 变量 |
   |---|---|
   | User | `USER_DB_CONNECTION` |
   | Catalog | `CATALOG_DB_CONNECTION` |
   | Commerce | `COMMERCE_DB_CONNECTION` |
   | Log | `LOG_DB_CONNECTION` |
   | Auction | `AUCTION_DB_CONNECTION` |
   | Fulfillment | `FULFILLMENT_DB_CONNECTION` |
   | Notification | `NOTIFICATION_DB_CONNECTION` |
   | Wallet | `WALLET_CONNECTION_STRING` |

2. **共享密钥：** User、Gateway、Notification 三者的 `JWT_SIGNATURE`、`JWT_ISSUER`、`JWT_AUDIENCE` 必须相同；所有服务的 `INTERNAL_SERVICE_SECRET` 必须相同。可用 Git Bash 生成随机密钥：

   ```bash
   openssl rand -base64 48
   ```

3. **服务地址：** 所有 `*_SERVICE_URL` 都应为 `http://<名称>-service:<端口>`，例如 `http://user-service:8001`。部分模板里写的是 `localhost` 或 `example.test`，需要替换。
4. **Redis：** User 和 Gateway 中设置 `REDIS_CONNECTION_STRING=redis:6379`。
5. **首次启动 NotificationService：** 设置 `NOTIFICATION_APPLY_MIGRATIONS=true`，让它创建数据表。其他服务启动时会自动执行迁移。
6. **可选：** `EMAIL_PROVIDER` 及对应密钥（发送 OTP 邮件）、`STRIPE_*`、`GHN_*`、`CLOUDINARY_*`。

**第 6 步：构建并启动所有服务。** 顺序很重要，网关最后启动。

```powershell
foreach ($s in "UserService","CatalogService","CommerceService","NotificationService","FulfillmentService","WalletService","LogService","AuctionService","Gateway") {
  Push-Location $s; docker compose up -d --build; Pop-Location
}
```

首次构建需要几分钟，之后会使用缓存。

**第 7 步：检查运行状态**

```powershell
foreach ($p in 8001..8008 + 8080) { "{0} -> {1}" -f $p, (Invoke-WebRequest "http://localhost:$p/health" -UseBasicParsing).StatusCode }
```

每一行都应显示 `200`。整个系统的 Swagger 位于 http://localhost:8080/swagger。

**第 8 步：用种子账号登录。** UserService 预置了四个账号，密码均为 `Password123!`：

| 邮箱 | 角色 |
|---|---|
| `admin@nexus.com` | Admin |
| `staff@nexus.com` | Staff |
| `seller@nexus.com` | Seller |
| `buyer@nexus.com` | Buyer |

```powershell
Invoke-RestMethod -Method Post http://localhost:8080/api/v1/auth/login -ContentType "application/json" -Body '{"identifier":"admin@nexus.com","password":"Password123!"}'
```

**第 9 步：连接前端。** 在 [FSA-NEXUS-FRONTEND](https://github.com/Nexus-Fe/FSA-NEXUS-FRONTEND) 仓库中：

```powershell
copy .env.example .env.local     # 设置 API_GATEWAY_URL=http://localhost:8080
npm install
npm run dev                       # http://localhost:3000
```

**停止：** 在每个目录中执行 `docker compose down`。如果要同时删除本地数据库数据，在 `docker-compose.db.yml` 的命令后加 `-v`。

### 3.3. 不使用 Docker 运行单个服务

```powershell
cd CatalogService
dotnet run --project Catalog.Api
```

配置来自 `appsettings.json` 和 `appsettings.Development.json`。这两个文件不提交到 Git，请根据仓库中的 `appsettings.example.json` 和 `appsettings.Development.example.json` 创建。其他服务使用 `localhost` 地址，数据库使用主机端口。

### 3.4. 部署到 Render

需要创建 9 个 Web Service（每个目录一个）和 1 个 Key Value 实例。所有资源请使用同一区域，例如 Singapore。

**第 1 步：在 Neon 上创建数据库。** 按 3.2 节方案 B 为每个服务创建一个数据库，保存 8 条 `Host=...;SSL Mode=Require` 格式的连接字符串。

**第 2 步：创建 Redis。** 在 Render 中选择 **New → Key Value**，区域保持一致。创建完成后复制内部主机名（`red-xxxxxxxx`）。各服务使用的 Redis 连接字符串为：

```
red-xxxxxxxx:6379
```

**第 3 步：为每个后端服务创建 Web Service。** 在 Render 中选择 **New → Web Service**，连接 `FSA-NEXUS-BACKEND` 仓库，并填写：

| 字段 | 值 |
|---|---|
| Name | 例如 `nexus-user-service` |
| Region | 与 Redis 相同 |
| Branch | `main` |
| Language | Docker |
| Root Directory | 服务所在目录，例如 `UserService` |
| Dockerfile Path | `./Dockerfile` |
| Instance Type | 演示可用 Free；见下方说明 |
| Health Check Path（Advanced） | `/health` |

`PORT` 的取值（第 4 步使用）：

| 服务 | `PORT` |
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

**第 4 步：添加环境变量。** Render 不使用 Docker Compose，所以 `.env` 中的变量名不会被自动转换。
- **变量名：** 使用该服务 `docker-compose.yml` 中 `environment:` 区块左侧的名称，值需要自己填写。
- **共享值：** 建议把 `JWT_*`、`INTERNAL_SERVICE_SECRET` 等放进一个 **Environment Group**，并关联到所有服务，以后只需修改一处。

所有服务：

| 变量 | 值 |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Development`（与当前线上部署一致；见下方说明） |
| `PORT` | 上表中的端口 |
| `ConnectionStrings__DefaultConnection` | 第 1 步中该服务的连接字符串 |
| `InternalSecurity__ServiceKey`、`INTERNAL_SERVICE_SECRET` | 所有服务使用同一个密钥 |
| `*_SERVICE_URL`（名称与 compose 中一致） | 目标服务的公网地址，例如 `NOTIFICATION_SERVICE_URL=https://nexus-notification-service.onrender.com` |

各服务的额外变量：

| 服务 | 额外变量 |
|---|---|
| User | `Jwt__Issuer`、`Jwt__Audience`、`Jwt__Signature`、`Redis__ConnectionString`、`CLOUDINARY_*` |
| Catalog | `CLOUDINARY_*` |
| Notification | `Jwt__Issuer`、`Jwt__Audience`、`Jwt__Signature`、`EmailProvider`、`Email__Provider`、`Brevo__*` 或 `Smtp__*`、`DatabaseInitialization__ApplyMigrationsOnStartup=true` |
| Wallet | `InternalSecurity__AuctionServiceKey`、`Stripe__SecretKey`、`Stripe__WebhookSecret`、`Stripe__SuccessUrl`、`Stripe__CancelUrl` |
| Fulfillment | `GHN_TOKEN`、`GHN_SHOP_ID`、`GHN_BASE_URL`、`GHN_ENVIRONMENT` |
| Gateway | 见下表 |

网关直接读取 JWT 和 Redis 配置，并需要知道每个服务的地址：

| 变量 | 值 |
|---|---|
| `JWT_SIGNATURE`、`JWT_ISSUER`、`JWT_AUDIENCE` | 与 UserService 相同 |
| `REDIS_CONNECTION_STRING` | `red-xxxxxxxx:6379` |
| `ReverseProxy__Clusters__user-cluster__Destinations__user-service__Address` | `https://nexus-user-service.onrender.com` |
| `ReverseProxy__Clusters__catalog-cluster__Destinations__catalog-service__Address` | `https://nexus-catalog-service.onrender.com` |
| `ReverseProxy__Clusters__commerce-cluster__Destinations__commerce-service__Address` | `https://nexus-commerce-service.onrender.com` |
| `ReverseProxy__Clusters__log-cluster__Destinations__log-service__Address` | `https://nexus-log-service.onrender.com` |
| `ReverseProxy__Clusters__auction-cluster__Destinations__auction-service__Address` | `https://nexus-auction-service.onrender.com` |
| `ReverseProxy__Clusters__fulfillment-cluster__Destinations__fulfillment-service__Address` | `https://nexus-fulfillment-service.onrender.com` |
| `ReverseProxy__Clusters__notification-cluster__Destinations__notification-service__Address` | `https://nexus-notification-service.onrender.com` |
| `ReverseProxy__Clusters__wallet-cluster__Destinations__wallet-service__Address` | `https://nexus-wallet-service.onrender.com` |
| `Cors__AllowedOrigins__0` | 前端地址，例如 `https://nexus-fe.onrender.com` |

在 Render 上，网关是从 Git 构建的，没有 `appsettings.json`，因此会自动从 `appsettings.example.json` 读取路由表。上面的集群地址变量会覆盖该文件中的 `localhost`。

**第 5 步：按顺序部署各服务：** User → Catalog → Commerce → Notification → Fulfillment → Wallet → Log → Auction。
- 等每个服务显示 **Live**。
- 然后打开 `https://<服务>.onrender.com/health` 检查。

**第 6 步：最后部署网关**，然后检查 `https://<网关>.onrender.com/health` 和 `/swagger`。

**第 7 步：注册 Webhook**

| 提供方 | Webhook 地址 | 之后 |
|---|---|---|
| Stripe | `https://<网关>.onrender.com/api/v1/wallets/stripe/webhooks` | 把签名密钥填入 WalletService 的 `Stripe__WebhookSecret` |
| GHN | `https://<网关>.onrender.com/webhooks/ghn` | |

**第 8 步：让前端指向网关。** 在前端的部署中：
- 把 `API_GATEWAY_URL` 和 `REALTIME_URL` 设为网关地址；
- 把前端地址加入网关的 `Cors__AllowedOrigins__0`。

**第 9 步：首次部署成功后：**
- 如果希望自行控制迁移，可以把 NotificationService 的 `DatabaseInitialization__ApplyMigrationsOnStartup` 改回 `false`；
- **修改种子账号的密码。**

推送到 `main` 后 Render 会自动重新部署。由于每个 Web Service 都有独立的 Root Directory，只有文件发生变化的服务才会重新构建。

**说明**
- **Free 实例会休眠：** 约 15 分钟无请求后进入休眠。之后的第一个请求最长需要约一分钟，休眠期间后台任务（支付超时、拍卖生命周期、重试）也会暂停。需要稳定演示时请使用付费实例。
- **`ASPNETCORE_ENVIRONMENT=Production` 会禁用 NotificationService 的启动迁移。** 这种情况下，请在本机针对 Neon 数据库执行迁移：

  ```powershell
  dotnet ef database update --project Notification.Infrastructure --startup-project Notification.Api
  ```

### 3.5. 环境变量

各服务目录中的模板：
- `.env.example`：完整列表（所有服务）。
- `.env.local.example`：使用本地数据库（Wallet 除外）。
- `.env.server.example`：服务器部署（Wallet 除外）。

| 变量 | 使用方 | 含义 |
|---|---|---|
| `<SERVICE>_DB_CONNECTION` | 各服务 | 该服务的 PostgreSQL 连接字符串（见第 5 步的表）。Commerce、Notification、Fulfillment、Log、Auction **必须**提供，否则 compose 拒绝启动 |
| `JWT_SIGNATURE` | User、Gateway、Notification | JWT 签名密钥，三者必须一致 |
| `JWT_ISSUER`、`JWT_AUDIENCE` | User、Gateway、Notification | 各服务之间必须一致 |
| `INTERNAL_SERVICE_SECRET` | 全部 | 服务间调用时放在 `X-Internal-Service-Key` 请求头中的密钥。Wallet 必须提供 |
| `REDIS_CONNECTION_STRING` | User、Gateway | 默认 `redis:6379` |
| `*_SERVICE_URL` | 网关及发起调用的服务 | 目标服务地址。Docker 中使用容器名，例如 `http://user-service:8001` |
| `GHN_TOKEN`、`GHN_SHOP_ID`、`GHN_BASE_URL` | Fulfillment | GHN 账号，默认指向测试环境 |
| `STRIPE_SECRET_KEY`、`STRIPE_WEBHOOK_SECRET` | Wallet | 通过 Stripe 充值 |
| `EMAIL_PROVIDER` | Notification | `Brevo`、`Smtp` 或 `Resend`，并配合对应服务商的密钥 |
| `CLOUDINARY_*` | User、Catalog | 存储头像、商品图片和卖家资料 |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | 全部 | 把链路追踪发送到 Tempo；留空则关闭 |

`.env`、`appsettings.json` 和 `appsettings.Development.json` 含有真实密钥，从不提交到 Git。

## 4. 服务列表

| 服务 | 端口 | 职责 | 接口数（internal / admin） |
|---|---|---|---|
| **Gateway** | 8080 | 唯一入口、JWT 校验、限流、转发 | 86 条路由 |
| **UserService** | 8001 | 账号、登录、会话、卖家、信誉、违规举报 | 105 (19 / 34) |
| **CatalogService** | 8002 | 类目、商品、规格（SKU）、图片、商品评价 | 75 (19 / 8) |
| **CommerceService** | 8003 | 购物车、结算报价、订单、优惠码、退款、拍卖订单 | 88 (8 / 13) |
| **LogService** | 8004 | 审计日志汇总、安全告警、系统健康 | 11 (0 / 6) |
| **AuctionService** | 8005 | 拍卖、保证金、实时出价、中标处理 | 75 (11 / 21) |
| **FulfillmentService** | 8006 | 仓库、库存、库存预占、GHN 运单、运费报价 | 83 (38 / 2) |
| **NotificationService** | 8007 | 站内通知、邮件、OTP、推送、通知模板 | 83 (4 / 15) |
| **WalletService** | 8008 | 钱包、资金冻结、Stripe 充值、提现、复式记账、对账 | 90 (23 / 34) |

接口数根据控制器上的 `[HttpGet]`、`[HttpPost]` 等特性统计，共约 610 个。

## 5. 网关

网关基于 YARP 构建，没有数据库，也不包含业务逻辑。

### 请求处理顺序

| 步骤 | 中间件 | 作用 |
|---|---|---|
| 1 | `GlobalExceptionMiddleware` | 捕获所有异常，以 `application/problem+json` 格式返回并附带 `traceId` |
| 2 | `ClientContextMiddleware` | **防伪造身份：** 外部请求若自行携带 `x-user-id`、`x-user-roles`、`x-user-permissions` 或 `x-internal-service-key`，直接返回 403。同时禁止外部访问 `/api/v1/notifications/email/*` |
| 3 | CORS | `AllowFrontend` 策略，为 SignalR 支持凭据；配置了 `Cors:AllowedOrigins` 时只放行列表中的来源 |
| 4 | Authentication / Authorization | 校验 JWT Bearer（issuer、audience、签名） |
| 5 | `SensitiveRateLimitMiddleware` | 对敏感路由按 IP 限流（见下表）。用 Redis 计数，Redis 不可用时退回内存计数 |
| 6 | `AdminAuthorizationGuardMiddleware` | `/api/v1/admin/*` 和 `/api/v1/auction-settlements` 需要 `admin`、`staff` 或 `administrator` 角色。未登录返回 401，角色不符返回 403 |
| 7 | `IdempotencyGuardMiddleware` | 对带 `Idempotency-Key` 请求头的 POST/PUT/PATCH：键为空或超过 128 个字符时返回 400 |
| 8 | `ResponseEnvelopeMiddleware` | 统一响应格式 |
| 9 | YARP | 把用户身份写入请求头并转发到目标服务 |

### 限流

| 路由 | 每个 IP 的上限 |
|---|---|
| `POST /api/v1/auth/login` | 60 秒内 10 次 |
| `POST /api/v1/auth/register` | 300 秒内 5 次 |
| `POST /api/v1/auth/otp/verify` | 60 秒内 5 次 |
| `POST /api/v1/auth/otp/resend` | 60 秒内 3 次 |

超过上限返回 `429`，并带有 `Retry-After` 响应头。

### 路由表

路由定义在 `ReverseProxy:Routes` 下。
- **没有 `appsettings.json` 时**（刚克隆下来，或像 Render 那样从 Git 构建 Docker 镜像）：网关自动加载 `appsettings.example.json`，这是提交到 Git 的标准版本。
- **本地存在 `appsettings.json` 时：** 以该文件为准。拉取新代码后需要从 example 文件复制 `Routes` 部分，否则新路由会返回 404。
- **服务地址**（`Clusters`）由环境变量覆盖：使用 Docker Compose 时为 `*_SERVICE_URL`，在 Render 上为 `ReverseProxy__Clusters__...`。
- **内部路由：** `/api/v1/internal/*` 没有声明，因此从外部访问会返回 404。

## 6. 各服务详解

每个服务都提供：
- `GET /health`；
- `GET /api/v1/internal/audit-logs/unsynced` 和 `POST /api/v1/internal/audit-logs/mark-synced`，供 LogService 拉取审计日志（见 6.8 节）。

### 6.1. UserService (8001)

负责身份以及与"人"相关的一切：账号、登录会话、卖家资料和信誉分。

| 模块 | 路径 | 作用 |
|---|---|---|
| 认证 | `/api/v1/auth/*` | 邮箱 OTP 注册、邮箱或用户名登录、Google 登录、刷新令牌、退出单个或全部设备、忘记密码和修改密码 |
| 我的 | `/api/v1/me/*` | 个人资料、头像、地址簿（含默认地址）、当前会话、信誉分、处罚记录、已提交的举报 |
| 卖家 | `/api/v1/sellers/*` | 开店申请（OTP 和资料）、申请状态、店铺资料、展示页（showcase）、公开店铺列表 |
| 公开用户信息 | `/api/v1/users/*` | 个人资料、信誉历史、收到的评价、附带文件的违规举报 |
| 卖家评价 | `/api/v1/reviews/*` | 评价资格、提交评价、上传文件 |
| 信誉 | `/api/v1/reputation/policy` | 评分规则 |
| 管理 | `/api/v1/admin/*` | 用户管理（创建、编辑、封禁、解封、分配角色、调整分数）、审核开店申请、暂停卖家、处理举报和处罚、隐藏评价、拍卖违规、带变更历史的系统配置 |

内置角色：`Buyer`、`Seller`、`Staff`、`Support`、`Admin`/`Administrator`。JWT 60 分钟后过期，通过刷新令牌续期。

成为卖家所需的信誉门槛以及新卖家的初始分数都是可配置项（`SystemConfigs`），Admin 可以通过 `/api/v1/admin/configs` 修改。

**调用：** Notification（OTP、账号邮件）、Fulfillment（为新审核通过的卖家创建仓库）、Commerce（评价资格）。

**后台任务：**
- `SellerWarehouseRetryWorker`：审核时创建仓库失败，则重新创建。
- `NotificationRetryWorker`：重发失败的通知。

### 6.2. CatalogService (8002)

| 模块 | 路径 | 作用 |
|---|---|---|
| 类目 | `/api/v1/categories/*` | 类目树；Admin 可增删改 |
| 商品 | `/api/v1/products/*` | 列表、搜索、详情、创建、编辑、修改状态、图片、添加规格、设置默认规格 |
| 拍卖商品 | `/api/v1/products/auction*` | 创建用于拍卖的商品；为 AuctionService 批量匹配类目（每批最多 100 个商品） |
| 规格（SKU） | `/api/v1/variants/*` | 修改每个规格的价格、属性、状态和图片 |
| 图片 | `/api/v1/images/*` | 调整顺序、删除 |
| 卖家自己的 | `/api/v1/seller/products/*` | 我的商品、我的拍卖商品、SKU 编码建议 |
| 商品评价 | `/api/v1/products/{id}/reviews`、`/api/v1/reviews/*` | 评分汇总、列表、评价资格、提交、编辑、删除 |
| 商品举报 | `/api/v1/products/{id}/reports` | 用户举报违规商品 |
| 管理 | `/api/v1/admin/products`、`/admin/reviews`、`/admin/reports/products` | 审核商品、评价和举报 |

供 Commerce 和 Auction 使用的内部路由：
- 批量查询 SKU，检查 SKU 是否仍可售卖。
- 买家在购物车中切换规格时的校验。
- 标记为已下单。
- 锁定和解锁正在拍卖的商品。

**调用：** Fulfillment（为新 SKU 初始化库存）、User（卖家信息）、Notification。

**后台任务：** `InventoryInitializationWorker` 为首次调用 Fulfillment 失败的 SKU 重新初始化库存。

### 6.3. CommerceService (8003)

购买流程的核心。负责购物车、计算价格、创建订单，并与其他服务协调支付、发货和退款。

| 模块 | 路径 | 作用 |
|---|---|---|
| 购物车 | `/api/v1/carts/me/*` | 添加、修改数量、切换规格、删除、按店铺分组、计算价格、结算前校验、合并游客购物车 |
| 报价 | `/api/v1/checkouts/quote` | 有时效的报价（商品金额、各店铺运费、优惠）；修改地址或物流方式时重新计算 |
| 订单 | `/api/v1/orders/*` | 创建、支付、查看、修改地址、查看运单和退款 |
| 子订单 | `/api/v1/sub-orders/*` | 卖家接单或拒单；买家确认收货、取消、申请退款、发起纠纷；物流轨迹、资金明细、重新创建运单 |
| 优惠码 | `/api/v1/discounts/*` | 卖家创建优惠码；买家查看可用优惠码、校验优惠码、获取最优推荐 |
| 退款 | `/api/v1/refunds/*` | 列表、同意、拒绝 |
| 拍卖订单 | `/api/v1/auction-orders/*` | 由拍卖产生的订单：选择地址、支付、卖家接单或拒单、确认收货、取消 |
| 管理 | `/api/v1/admin/*` | 全部订单和子订单、营收、运费成本、平台佣金、退款基金、撤销买家拒收处罚 |

子订单状态：`PendingPayment → Paid → SellerAccepted → Shipping → Shipped → Delivered → Completed`，另有 `Cancelled`、`Expired`、`Refunded`、`Returning` 分支。

平台佣金默认 5%（`PlatformFee:DefaultPercent`），Admin 可以修改。买家拒收时，若 GHN 原因码在配置列表中，买家扣 5 分信誉分。

**调用：** Wallet（支付、冻结和结算）、Catalog（价格、SKU 状态）、Fulfillment（库存预占、运费、运单）、User（地址、信誉）、Auction（拍卖结果）、Notification。

**后台任务：**

| 任务 | 作用 |
|---|---|
| `PaymentTimeoutWorker` | 取消超过付款期限的订单，释放库存，重试失败的退款 |
| `DeliveredAutoCompleteWorker` | 已送达的子订单若买家 3 天内未确认，自动完成 |
| `SettlementRetryWorker` | 重试给卖家的结算，并退回已取消子订单的优惠券补贴 |
| `AuctionFinancialRetryWorker`、`AuctionCallbackRetryWorker` | 重试拍卖相关的资金步骤，并把结果回报给 AuctionService |
| `NotificationOutboxWorker` | 把排队中的通知发送给 NotificationService |

### 6.4. AuctionService (8005)

| 模块 | 路径 | 作用 |
|---|---|---|
| 拍卖 | `/api/v1/auctions/*` | 列表、详情、创建、编辑、取消、重新发起、状态历史、结果 |
| 出价 | `/api/v1/auctions/{id}/bids`、`/api/v1/me/bids` | 出价、出价历史 |
| 保证金 | `/api/v1/auctions/{id}/deposits`、`/api/v1/me/deposits` | 所需保证金、缴纳保证金、我的保证金 |
| 一口价 | `/api/v1/auctions/{id}/buy-now` | 按一口价直接购买 |
| 中标 | `.../winner-offers/*`、`.../second-chance/*` | 接受或拒绝购买邀请；中标者放弃时，向次高出价者发出补位邀请（second chance） |
| 保留价 | `.../reserve-approval/*` | 成交价低于保留价时，由卖家决定是否出售 |
| 关注 | `/api/v1/auctions/{id}/watch`、`/api/v1/me/watchlist` | 关注列表 |
| 卖家自己的 | `/api/v1/seller/auctions/*` | 我的拍卖、参与者、出价历史、价格；某个卖家的统计和历史 |
| 举报 | `/api/v1/auctions/{id}/reports` | 举报违规拍卖 |
| 管理 | `/api/v1/admin/auctions/*`、`/admin/auction-configs/*` | 审核通过、驳回、强制取消、调整时间、作废某次出价、核对保证金、配置（包括保证金规则） |

拍卖状态：`Draft`、`PendingApproval`、`Scheduled`、`Running`、`Ended`、`Settled`、`Failed`、`Cancelled`。

卖家需要**至少 60 分信誉分**才能发起拍卖。

**实时：** SignalR hub 位于 `/hubs/auctions`。
- `JoinAuction(auctionId)`：加入 `auction:{id}` 组并开始接收新出价。
- `LeaveAuction`：离开该组。

**调用：** Catalog（锁定商品、标记已售）、User（出价资格、信誉、违规）、Wallet（冻结和释放保证金）、Commerce（为中标者创建订单）、Notification。

**后台任务：**
- `AuctionLifecycleWorker` 每 5 秒扫描一次（`AuctionLifecycle:IntervalSeconds`，范围 1 到 300）：
  - 到开始时间把拍卖从 `Scheduled` 转为 `Running`，到结束时间从 `Running` 转为 `Ended/Failed`；
  - 关闭已过期的购买邀请；
  - 每场拍卖在独立的作用域中处理，一场出错不会影响其他拍卖。
- 与 Catalog、Commerce 的同步任务，以及通知派发任务。

### 6.5. FulfillmentService (8006)

| 模块 | 路径 | 作用 |
|---|---|---|
| 仓库 | `/api/v1/warehouses/*` | 卖家仓库：创建、编辑、启用或停用 |
| 库存 | `/api/v1/inventories/*` | 查看、调整、批量调整、从文件导入（先预览再确认）、预警阈值、低库存、滞销品、统计、库存变动台账（可导出） |
| 物流 | `/api/v1/shipping/*` | 省、区、街道；GHN 服务；取件时段；运费报价 |
| 运单 | `/api/v1/shipments/*` | 列表、详情、按运单号查询、取消、打印面单、同步状态、确认退货 |
| Webhook | `POST /webhooks/ghn` | GHN 推送运单状态 |
| 模拟器 | `/api/v1/shipments/{tracking}/simulate-shipper-status` | 模拟快递员更新状态，用于没有真实 GHN 时的演示 |
| 管理 | `/api/v1/admin/fulfillment/*` | 控制台、Webhook 历史 |

该服务的内部路由最多（38 条），用于：
- 库存预占：预占、确认、释放、批量释放、自动过期；
- 为拍卖锁定库存；
- 创建和取消运单；
- 运费报价和地址校验。

**调用：** GHN、Commerce（送达状态）、Notification。

**后台任务：**
- `ReservationAutoExpireWorker`：释放已过期的库存预占。
- `CommerceDeliveryNotificationWorker`：运单状态变化时通知 Commerce。

### 6.6. NotificationService (8007)

| 模块 | 路径 | 作用 |
|---|---|---|
| 我的通知 | `/api/v1/notifications/me`、`/{id}` | 列表、未读数、标记单条或全部已读 |
| 偏好设置 | `/api/v1/notifications/preferences` | 按类型开启或关闭通知 |
| 设备 | `/api/v1/notifications/devices` | 注册和移除推送（FCM）令牌 |
| 接收事件 | `/api/v1/notifications/<事件类型>` | 约 30 种由其他服务发来的事件，分类见下方 |
| 邮件 | `/api/v1/notifications/email/*` | OTP、账号封禁和解封邮件。网关禁止外部访问这一组 |
| 管理 | `/api/v1/admin/notifications/*` | 模板、发送渠道、发送记录及每次尝试的日志、重发、事件日志、任务健康状态 |

接收的事件类型：
- **订单：** 支付、卖家决定、完成、退款、结算。
- **拍卖：** 开始、被超价、中标、流拍、取消、保证金、付款超时。
- **运单。**
- **钱包：** 充值、提现。
- **账号：** 修改密码、封禁。
- **开店审核通过。**

**发送渠道：**
- **站内：** 存入数据库，并通过 SignalR `/hubs/notifications` 实时推送（需要登录）。
- **邮件：** 通过 Brevo、SMTP 或 Resend 发送，由 `EMAIL_PROVIDER` 选择。
- **推送：** 通过 Firebase Cloud Messaging，需要 `FCM_PROJECT_ID` 和凭据文件（`docker-compose.fcm.yml`）。

**后台任务：**
- `DurableOtpWorker`：带持久化状态的 OTP 发送，最多重试 3 次。
- `DatabaseEmailWorker`、`EmailBackgroundWorker`：邮件队列，失败后退避重试。
- `EventLogRetentionWorker`：清理旧的事件日志，默认关闭。

### 6.7. WalletService (8008)

| 模块 | 路径 | 作用 |
|---|---|---|
| 我的钱包 | `/api/v1/wallets/me`、`/transactions` | 余额、交易记录 |
| 充值 | `/api/v1/wallets/topups/*` | 创建 Stripe 支付会话、继续未完成的会话、查看状态 |
| Webhook | `POST /api/v1/wallets/stripe/webhooks` | Stripe 回传支付结果 |
| 提现 | `/api/v1/wallets/withdrawals/*`、`/bank-accounts/*` | 银行账户、提现申请、取消 |
| 转账 | `/api/v1/wallets/transfers` | 两个钱包之间转账 |
| 资金冻结 | `/api/v1/wallets/holds/*` | 冻结、释放、扣款（capture）、退还已扣款项；用于拍卖保证金和订单支付 |
| 订单支付 | `/api/v1/wallets/checkout/direct/*` | 订单扣款、继续、取消 |
| 管理 | `/api/v1/admin/wallets/*` | 钱包列表、冻结和解冻、余额调整、提现审核、退款基金、优惠券补贴预算、平台收入、账簿（日记账、试算平衡表、现金流）、对账（执行记录、差异项）、Stripe 差异处理 |

资金采用**复式记账**：每笔交易都生成借贷平衡的分录。Admin 可以查看试算平衡表，确认借方合计等于贷方合计。

23 条内部路由供 Commerce 和 Auction 使用：支付、卖家结算、退款、补贴冻结、付款过期。Wallet 通过挂在每个 action 上的 `RequireInternalServiceKey` 和 `RequireAuctionServiceKey` 特性校验内部密钥。

**后台任务：**
- `JournalPostingWorker`：把分录过账到账簿。
- `StripeTopupReconciliationWorker`：核对仍处于挂起状态的 Stripe 充值。
- `WithdrawalNotificationRetryWorker`：重发提现通知。

### 6.8. LogService (8004)

| 模块 | 路径 | 作用 |
|---|---|---|
| 日志 | `/api/v1/logs/*` | 查询日志、事件类型 |
| 批量接收 | `POST /api/v1/logs/batch` | 其他服务批量推送日志 |
| 管理 | `/api/v1/admin/audit-logs/*`、`/security-alerts/*`、`/system-health` | 审计日志、同步状态、安全告警、系统健康 |

**审计日志的汇总方式：**
1. 每个服务把审计记录写入自己的数据库。
2. LogService 的 `AuditSyncWorker` 定期调用各服务的 `GET /api/v1/internal/audit-logs/unsynced`（携带内部密钥）。
3. 保存完成后调用 `mark-synced` 进行标记。
4. 某个来源服务暂时不可用时，下一轮会接着拉取，记录不会丢失。

## 7. 主要业务流程

### 购买
1. 买家把商品加入购物车，Commerce 向 Catalog 核对价格和 SKU 状态。
2. `POST /checkouts/quote`：Commerce 从 Fulfillment 获取各店铺运费，套用优惠，返回有时效的报价。
3. `POST /orders`：创建订单及其子订单，Fulfillment 预占库存。
4. `POST /orders/{id}/pay`：Wallet 从钱包扣款并冻结。若一直未付款，`PaymentTimeoutWorker` 会取消订单并释放库存。
5. 卖家接受子订单，Fulfillment 创建 GHN 运单。
6. GHN 发送 Webhook，Fulfillment 更新状态并通知 Commerce。
7. 买家确认收货，或 3 天后系统自动完成子订单。
8. Wallet 扣除平台佣金后向卖家结算；失败时由 `SettlementRetryWorker` 重试。

### 拍卖
1. 信誉分不低于 60 的卖家创建拍卖商品和拍卖场次，等待 Admin 审核。
2. 审核通过后状态为 `Scheduled`。到开始时间，`AuctionLifecycleWorker` 将其转为 `Running`。
3. 参与者先缴纳保证金（由 Wallet 冻结），然后出价。新出价通过 `/hubs/auctions` 推送。
4. 到结束时间，拍卖转为 `Ended`。
   - 成交价低于保留价：由卖家决定是否出售。
   - 中标者放弃购买：次高出价者获得补位机会（second chance）。
5. Commerce 创建拍卖订单。中标者付款，发货流程与普通订单相同。
6. 未中标者的保证金被释放。拍卖最终状态为 `Settled` 或 `Failed`。

### 钱包充值
1. `POST /wallets/topups/stripe`：Wallet 创建 Stripe 支付会话，并把链接返回给前端。
2. 用户在 Stripe 页面完成支付。
3. Stripe 调用 Webhook，Wallet 增加余额并记账。
4. 如果 Webhook 没有到达，`StripeTopupReconciliationWorker` 会主动向 Stripe 查询。

### 申请成为卖家
1. 买家发送 `POST /sellers/registration`，完成邮箱 OTP 验证并上传资料。
2. Admin 在 `/admin/seller-registrations` 中审核。
3. 审核通过后，UserService 授予 Seller 角色并请求 Fulfillment 创建仓库；失败时由 `SellerWarehouseRetryWorker` 重试。

## 8. 服务间通信

| 调用方 | 被调用方 | 目的 |
|---|---|---|
| User | Notification | OTP、账号邮件 |
| User | Fulfillment | 为新卖家创建仓库 |
| Catalog | Fulfillment | 为新 SKU 初始化库存 |
| Commerce | Catalog、Fulfillment、Wallet、User | 价格、库存、运费、运单、支付、地址 |
| Auction | Catalog、User、Wallet、Commerce | 锁定商品、出价资格、保证金、中标订单 |
| Fulfillment | Commerce | 送达状态 |
| Log | 全部 | 拉取未同步的审计日志 |
| 所有服务 | Notification | 发送通知 |

- 服务间路由统一位于 `/api/v1/internal/...` 下，所有服务使用相同前缀。
- 调用方在 `X-Internal-Service-Key` 请求头中携带 `INTERNAL_SERVICE_SECRET` 的值。
- 目前各服务对该密钥的校验程度不一致，见第 13 节。

通用响应格式：
- 成功：`200`（有响应体）、`201`（已创建）、`204`（无响应体）。
- 错误遵循 RFC 9110，格式为 `application/problem+json`，包含 `errorCode`、`detail`、`traceId` 和 `timestamp`。

## 9. 安全 可靠性与错误处理

- **认证：**
  - 使用 HMAC 签名的 JWT，60 分钟后过期，支持刷新令牌。
  - 用户可以查看并撤销单个登录会话。
  - 支持 Google 登录。
- **防伪造身份：** 只有网关可以设置 `x-user-*` 请求头，外部请求自行携带会被拦截。
- **授权：**
  - 网关先拦截管理路由，服务内部再校验一次。
  - 服务会校验资源归属，例如卖家只能修改自己的商品。
- **防暴力破解和 OTP 滥发：** 网关按 IP 限流（见第 5 节）。
- **防止重复扣款：** 创建交易的接口支持 `Idempotency-Key` 请求头。
- **资金：**
  - 复式记账，定期对账，并与 Stripe 对账。
  - Admin 可以冻结可疑钱包。
- **其他服务出错时：**
  - 核心步骤（支付、扣减库存）失败时，用户会收到明确的错误。
  - 次要步骤（通知、创建仓库、结算）会进入队列由后台任务重试，不会破坏主交易。
- **请求追踪：** 每个响应都带有 `X-Trace-Id` 响应头。设置 `OTEL_EXPORTER_OTLP_ENDPOINT` 后，可以在 Grafana Tempo 中查看请求的完整链路。

## 10. 测试

每个服务都有独立的 xUnit 测试项目。在服务目录中运行：

```powershell
cd CommerceService
dotnet test
```

| 服务 | 测试项目 | 测试方法数（`[Fact]`/`[Theory]`） |
|---|---|---|
| UserService | `User.Tests` | 541 |
| CatalogService | `Catalog.Tests` | 77 |
| CommerceService | `tests/Commerce.UnitTests` | 653 |
| NotificationService | `Notification.Tests` | 143 |
| FulfillmentService | `tests/Fulfillment.UnitTests`、`tests/Fulfillment.Api.Tests` | 231 |
| WalletService | `Wallet.Tests` | 526 |
| LogService | `Log.Tests` | 10 |
| AuctionService | `Auction.Tests` | 70 |
| Gateway | `Gateway.Tests` | 65 |

共约 2,300 个测试方法。一个 `[Theory]` 可以运行多个用例，因此实际执行的用例数更多。

以上数字来自源代码统计，而不是某次测试运行的结果。

相对于其复杂度，LogService 和 AuctionService 的测试偏少。

## 11. CI/CD 与部署

**部署：** 推送到 `main` 后，Render 会重新部署相应服务。由于每个 Web Service 都有独立的 Root Directory，只有文件发生变化的服务才会重新构建。配置方法见 3.4 节。

**CI 工作流：**
- 每个服务目录中仍保留着原仓库的 `.github/workflows/ci-cd.yml`。该工作流在 pull request 时构建镜像；推送到 `dev` 时把镜像推送到 Docker Hub，并调用 Render 部署钩子。
- **GitHub 只运行仓库根目录 `.github/workflows/` 下的工作流**，因此这些文件在本仓库中不会运行，仅作参考保留。
- 如需在本仓库启用 CI，请在根目录添加一个工作流，对每个服务目录运行 `dotnet test`。

镜像基于 `mcr.microsoft.com/dotnet/sdk:8.0` 构建，运行在 `aspnet:8.0` 上。

## 12. 代码结构

所有服务遵循同一模板（以 CatalogService 为例）：

```
CatalogService/
  Catalog.Api/              控制器、中间件、后台任务、Program.cs、appsettings
  Catalog.Application/      用例、DTO、接口（不依赖基础设施）
  Catalog.Domain/           实体、枚举、纯业务规则
  Catalog.Infrastructure/   EF Core DbContext、迁移、调用其他服务的 HttpClient
  Catalog.Tests/            自动化测试
  Dockerfile
  docker-compose.yml        运行服务，并接入 nexus-network 网络
  docker-compose.db.yml     本地 PostgreSQL（可选）
  .env.example              环境变量模板
  docs/, specs/             API 文档和规格说明
```

依赖单向流动：`Api → Application → Domain`。`Infrastructure` 实现 `Application` 中声明的接口。

网关没有业务逻辑，因此不遵循该模板：

```
Gateway/
  Gateway/
    Authentication/   JWT，以及供 AuctionService 发送通知的专用认证方案
    Middlewares/      Global/（错误、防伪造身份、响应格式）、Features/（限流、管理权限、幂等）
    Transforms/       把用户身份写入转发请求头
    Extensions/       聚合 Swagger、OpenTelemetry
  Gateway.Tests/
```

| 目录 | 内容 |
|---|---|
| `UserService/` | 账号、卖家、信誉 |
| `CatalogService/` | 商品、类目 |
| `CommerceService/` | 购物车、订单 |
| `LogService/` | 审计日志 |
| `AuctionService/` | 拍卖 |
| `FulfillmentService/` | 仓库、物流 |
| `NotificationService/` | 通知 |
| `WalletService/` | 钱包、支付 |
| `Gateway/` | API 网关 |

## 13. 当前局限

- **内部密钥校验不统一：**
  - Notification、Fulfillment、Log 启用了 `X-Internal-Service-Key` 校验中间件。
  - Wallet 和 Auction 通过挂在内部 action 和控制器上的特性校验密钥。
  - User、Catalog、Commerce 关闭了该中间件（注册代码被注释）。这三个服务中只有少数内部接口（例如审计日志路由）会自行校验密钥，其余接口接受内网中任何人的调用。
  - 网关不对外暴露内部路由，但正式上线前应在所有服务中统一重新启用校验。
- **同步调用链：** 所有通信都是同步 REST，一个服务变慢会拖慢整条调用链。目前依靠后台任务重试来补偿，还没有完整的熔断机制。
- **本地网关路由可能过时：** 本地 `appsettings.json` 优先于 example 文件，新增路由时需要手动更新。
- **跨环境调用：** `.env` 可能把 `*_SERVICE_URL` 指向 Render 上的部署。此时本地网关调用的是云端服务，而不是刚构建的容器。
- **部分文档已过时：** `docs/`、`specs/` 以及各服务自己的 README 中仍有提到 gRPC、RabbitMQ 的内容。文档与代码不一致时，以代码为准。
- **仓库根目录尚无 CI**（见第 11 节）。
- **推送和 Resend 未预先配置：** 需要自行填写 `FCM_*`、`RESEND_*`。
- **GHN 使用测试环境；** 快递员模拟器仅用于演示。
- **测试覆盖偏少：** LogService 和 AuctionService 的测试比其他服务少。

## 14. 常见问题

| 现象 | 解决办法 |
|---|---|
| `network nexus-network declared as external, but could not be found` | 执行 `docker network create nexus-network` |
| `COMMERCE_DB_CONNECTION is required`（或其他 `*_DB_CONNECTION`） | 缺少 `.env`，或 `.env` 中没有连接字符串。从 `.env.example` 复制后填写 |
| 启动 Wallet 时提示 `INTERNAL_SERVICE_SECRET must be set` | 在 `WalletService/.env` 中添加该变量 |
| NotificationService 报 "relation ... does not exist" | 数据表从未创建。设置 `NOTIFICATION_APPLY_MIGRATIONS=true`（Render 上为 `DatabaseInitialization__ApplyMigrationsOnStartup=true`）后重启 |
| 经网关访问返回 404，直接访问服务正常 | 本地 `Gateway/appsettings.json` 中缺少该路由。从 `appsettings.example.json` 复制 `ReverseProxy:Routes`，或删除本地文件，然后重新构建网关 |
| Render 上的网关返回 502 | `ReverseProxy__Clusters__...__Address` 变量缺失或错误，或目标服务正在休眠。直接打开该服务的 `/health` 检查 |
| 所有带令牌的请求都返回 401 | User、Gateway、Notification 之间的 `JWT_SIGNATURE`、`JWT_ISSUER` 或 `JWT_AUDIENCE` 不一致 |
| 403 "forbidden identity header" | 客户端自行发送了 `x-user-*` 请求头。删除即可，网关会自动添加 |
| 浏览器报 CORS 错误 | 把前端地址加入网关的 `Cors__AllowedOrigins__0` |
| 登录或发送 OTP 时返回 429 | 触发了限流。等待 `Retry-After` 中给出的时间 |
| 修改代码后没有效果 | 网关指向的是 Render 上的服务。把 `Gateway/.env` 中的 `*_SERVICE_URL` 改为 `http://<名称>-service:<端口>`，然后重启网关 |
| 收不到 OTP 邮件 | 检查 `NotificationService/.env` 中的 `EMAIL_PROVIDER` 及对应密钥；查看 `nexus-notification-service` 的日志 |
| Render 上第一个请求要等一分钟 | Free 实例正在休眠。稍等，或改用付费实例 |
| 端口被占用 | 修改该服务 `.env` 中的 `<SERVICE>_PORT` |
| 修改 `.env` 后没有效果 | 再次执行 `docker compose up -d` 以重新创建容器 |
