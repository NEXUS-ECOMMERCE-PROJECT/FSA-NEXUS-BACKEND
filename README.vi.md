<div align="center">

[English](README.md) · **Tiếng Việt** · [简体中文](README.zh-CN.md)

# FPT SOFTWARE NEXUS E-COMMERCE PROJECT BACKEND

**Sàn thương mại điện tử kết hợp đấu giá trực tuyến, xây dựng bằng microservice .NET 8**

Đồ án FSA

![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-Neon-4169E1?logo=postgresql&logoColor=white)
![Redis](https://img.shields.io/badge/Redis-cache%20%26%20rate%20limit-DC382D?logo=redis&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)
![SignalR](https://img.shields.io/badge/SignalR-realtime-0078D4)
![YARP](https://img.shields.io/badge/Gateway-YARP-6E4AFF)

[Kiến trúc](#2-kiến-trúc) · [Chạy local](#32-chạy-local-bằng-docker) · [Deploy lên Render](#34-deploy-lên-render) · [Các service](#4-danh-sách-service) · [Lỗi thường gặp](#14-lỗi-thường-gặp)

</div>

---

Người mua đặt hàng từ nhiều shop trong một lần thanh toán, hoặc tham gia đấu giá cập nhật theo thời gian thực. Tiền đi qua ví nội bộ và được giữ lại cho tới khi người mua nhận hàng. Người bán chỉ được trả tiền khi đơn hoàn tất, sau khi đã trừ phí sàn.

Backend gồm 8 microservice .NET 8 đứng sau một API Gateway. Mỗi service có cơ sở dữ liệu PostgreSQL riêng. Frontend Next.js nằm ở repo [FSA-NEXUS-FRONTEND](https://github.com/Nexus-Fe/FSA-NEXUS-FRONTEND).

## Mục lục
1. [Hệ thống làm gì](#1-hệ-thống-làm-gì)
2. [Kiến trúc](#2-kiến-trúc)
3. [Cài đặt và chạy](#3-cài-đặt-và-chạy)
   - [3.1 Chuẩn bị](#31-chuẩn-bị)
   - [3.2 Chạy local bằng Docker](#32-chạy-local-bằng-docker)
   - [3.3 Chạy một service ngoài Docker](#33-chạy-một-service-ngoài-docker)
   - [3.4 Deploy lên Render](#34-deploy-lên-render)
   - [3.5 Biến môi trường](#35-biến-môi-trường)
4. [Danh sách service](#4-danh-sách-service)
5. [Gateway](#5-gateway)
6. [Chi tiết từng service](#6-chi-tiết-từng-service)
7. [Các luồng nghiệp vụ chính](#7-các-luồng-nghiệp-vụ-chính)
8. [Giao tiếp giữa các service](#8-giao-tiếp-giữa-các-service)
9. [Bảo mật, độ tin cậy, xử lý lỗi](#9-bảo-mật-độ-tin-cậy-xử-lý-lỗi)
10. [Kiểm thử](#10-kiểm-thử)
11. [CI/CD và triển khai](#11-cicd-và-triển-khai)
12. [Cấu trúc mã nguồn](#12-cấu-trúc-mã-nguồn)
13. [Giới hạn hiện tại](#13-giới-hạn-hiện-tại)
14. [Lỗi thường gặp](#14-lỗi-thường-gặp)

## 1. Hệ thống làm gì

Hệ thống có bốn vai trò:
- **Buyer** (người mua): mọi tài khoản mới đều là Buyer.
- **Seller** (người bán): phải đăng ký và được Admin duyệt mới bán được hàng.
- **Staff** và **Admin**: vận hành sàn.

| Nhu cầu | Cách hệ thống xử lý |
|---|---|
| Mua hàng từ nhiều shop trong một lần | Một đơn (`Order`) tách thành nhiều đơn con (`SubOrder`), mỗi shop một đơn con; mỗi shop nhận, giao, hoàn tiền độc lập |
| Không mất tiền khi shop không giao | Tiền bị giữ (hold) trong ví, chỉ chuyển cho seller khi đơn con hoàn tất |
| Đấu giá công bằng, thấy giá mới ngay | Đặt cọc trước khi trả giá; giá mới đẩy qua SignalR tới mọi người đang xem phiên |
| Không bán quá số tồn kho | Tồn kho được giữ chỗ lúc đặt hàng, trừ thật lúc xác nhận, nhả ra khi hủy hoặc hết hạn |
| Giao hàng thật | Tích hợp GHN: tính phí, tạo vận đơn, nhận webhook trạng thái; có trình giả lập shipper để demo |
| Biết ai làm gì | Mỗi service ghi nhật ký kiểm toán; LogService gom về một chỗ cho Admin tra cứu |

## 2. Kiến trúc

Microservice theo Clean Architecture 4 tầng. Toàn bộ giao tiếp là REST JSON qua HTTP, không dùng gRPC hay message broker.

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
   └── SignalR: /hubs/auctions (AuctionService), /hubs/notifications (NotificationService), đều đi qua Gateway
```

- **Một cửa vào:** Frontend chỉ gọi Gateway. Gateway kiểm JWT, gắn danh tính người dùng vào header rồi chuyển tiếp.
- **Database riêng:** mỗi service một database PostgreSQL (mặc định trên Neon). Không service nào đọc thẳng database của service khác.
- **Gọi chéo bằng REST:** service cần dữ liệu của service khác thì gọi route `/api/v1/internal/...` của service đó qua typed HttpClient.
- **Việc nền trong từng service:** hết hạn thanh toán, chuyển trạng thái phiên đấu giá, gửi lại thông báo, đối soát Stripe... chạy bằng `BackgroundService` ngay trong tiến trình của service.
- **Redis dùng chung:** Gateway dùng cho rate limit, UserService dùng cho OTP và cache.

## 3. Cài đặt và chạy

### 3.1. Chuẩn bị

| Công cụ | Dùng để |
|---|---|
| Git | Clone repo |
| Docker Desktop | Chạy local |
| .NET 8 SDK | Chỉ cần khi chạy hoặc test ngoài Docker, hoặc chạy migration bằng tay |
| Tài khoản Neon | Tùy chọn: database trên cloud (có thể dùng PostgreSQL local thay thế) |
| Tài khoản Render | Chỉ cần khi host |
| Key Stripe, GHN, Brevo, Cloudinary | Tùy chọn: nạp tiền, giao hàng thật, email, tải ảnh. Thiếu key thì hệ thống vẫn chạy, chỉ các chức năng đó lỗi |

### 3.2. Chạy local bằng Docker

**Bước 1. Clone repo**

```powershell
git clone https://github.com/quanvm737/FSA-NEXUS-BACKEND.git
cd FSA-NEXUS-BACKEND
```

**Bước 2. Tạo network Docker dùng chung.** Mỗi máy chỉ cần làm một lần.

```powershell
docker network create nexus-network
```

**Bước 3. Chạy Redis.** Container phải tên là `redis`, vì đó là địa chỉ mặc định các service tìm tới.

```powershell
docker run -d --name redis --network nexus-network -p 6379:6379 redis:7-alpine
```

**Bước 4. Chuẩn bị database.** Chọn một trong hai cách.

*Cách A: PostgreSQL local* (không cần tài khoản). Mỗi service có sẵn `docker-compose.db.yml`:

```powershell
foreach ($s in "UserService","CatalogService","CommerceService","NotificationService","FulfillmentService","WalletService","LogService","AuctionService") {
  Push-Location $s; docker compose -f docker-compose.db.yml up -d; Pop-Location
}
```

| Service | Container DB | Database | Port trên máy (cho công cụ DB) |
|---|---|---|---|
| User | `nexus-postgres-user` | `usermanagement_db` | 5433 |
| Catalog | `nexus-postgres-catalog` | `category_db` | 5434 |
| Commerce | `nexus-postgres-commerce` | `commerce_db` | 5435 |
| Log | `nexus-postgres-log` | `log_db` | 5436 |
| Auction | `nexus-postgres-auction` | `auction_db` | 5437 |
| Fulfillment | `nexus-postgres-fulfillment` | `fulfillment_db` | 5438 |
| Notification | `nexus-postgres-notification` | `notification_db` | 5439 |
| Wallet | `nexus-postgres-wallet` | `wallet_db` | 5440 |

Chuỗi kết nối cho container service (user `postgres`, mật khẩu `postgres`, port 5432 bên trong network):

```
Host=nexus-postgres-user;Port=5432;Database=usermanagement_db;Username=postgres;Password=postgres
```

*Cách B: Neon.* Tạo mỗi service một database, rồi dùng chuỗi kết nối dạng:

```
Host=<ep-xxx>.neon.tech;Database=<db>;Username=<user>;Password=<password>;SSL Mode=Require
```

**Bước 5. Tạo `.env` trong từng thư mục service.** Chép `.env.example` thành `.env` ở cả 9 thư mục (kể cả `Gateway`), rồi điền:

1. **Database:** chuỗi kết nối từ bước 4, vào biến của từng service:

   | Service | Biến |
   |---|---|
   | User | `USER_DB_CONNECTION` |
   | Catalog | `CATALOG_DB_CONNECTION` |
   | Commerce | `COMMERCE_DB_CONNECTION` |
   | Log | `LOG_DB_CONNECTION` |
   | Auction | `AUCTION_DB_CONNECTION` |
   | Fulfillment | `FULFILLMENT_DB_CONNECTION` |
   | Notification | `NOTIFICATION_DB_CONNECTION` |
   | Wallet | `WALLET_CONNECTION_STRING` |

2. **Secret dùng chung:** `JWT_SIGNATURE`, `JWT_ISSUER`, `JWT_AUDIENCE` phải giống nhau ở User, Gateway và Notification; `INTERNAL_SERVICE_SECRET` phải giống nhau ở mọi service. Tạo khóa ngẫu nhiên bằng Git Bash:

   ```bash
   openssl rand -base64 48
   ```

3. **Địa chỉ service:** mọi biến `*_SERVICE_URL` phải có dạng `http://<tên>-service:<port>`, ví dụ `http://user-service:8001`. Vài file mẫu đang để `localhost` hoặc `example.test`, cần thay.
4. **Redis:** `REDIS_CONNECTION_STRING=redis:6379` ở User và Gateway.
5. **Lần đầu chạy NotificationService:** đặt `NOTIFICATION_APPLY_MIGRATIONS=true` để service tạo bảng. Các service khác tự chạy migration khi khởi động.
6. **Tùy chọn:** `EMAIL_PROVIDER` và key tương ứng (gửi email OTP), `STRIPE_*`, `GHN_*`, `CLOUDINARY_*`.

**Bước 6. Build và chạy các service.** Thứ tự là quan trọng: Gateway chạy sau cùng.

```powershell
foreach ($s in "UserService","CatalogService","CommerceService","NotificationService","FulfillmentService","WalletService","LogService","AuctionService","Gateway") {
  Push-Location $s; docker compose up -d --build; Pop-Location
}
```

Lần build đầu mất vài phút; các lần sau dùng cache nên nhanh hơn.

**Bước 7. Kiểm tra**

```powershell
foreach ($p in 8001..8008 + 8080) { "{0} -> {1}" -f $p, (Invoke-WebRequest "http://localhost:$p/health" -UseBasicParsing).StatusCode }
```

Mọi dòng phải ra `200`. Swagger của cả hệ thống ở http://localhost:8080/swagger.

**Bước 8. Đăng nhập bằng tài khoản mẫu.** UserService tạo sẵn bốn tài khoản, cùng mật khẩu `Password123!`:

| Email | Vai trò |
|---|---|
| `admin@nexus.com` | Admin |
| `staff@nexus.com` | Staff |
| `seller@nexus.com` | Seller |
| `buyer@nexus.com` | Buyer |

```powershell
Invoke-RestMethod -Method Post http://localhost:8080/api/v1/auth/login -ContentType "application/json" -Body '{"identifier":"admin@nexus.com","password":"Password123!"}'
```

**Bước 9. Nối frontend.** Trong repo [FSA-NEXUS-FRONTEND](https://github.com/Nexus-Fe/FSA-NEXUS-FRONTEND):

```powershell
copy .env.example .env.local     # đặt API_GATEWAY_URL=http://localhost:8080
npm install
npm run dev                       # http://localhost:3000
```

**Dừng:** chạy `docker compose down` trong từng thư mục. Thêm `-v` vào lệnh `docker-compose.db.yml` nếu muốn xóa luôn dữ liệu database local.

### 3.3. Chạy một service ngoài Docker

```powershell
cd CatalogService
dotnet run --project Catalog.Api
```

Cấu hình lấy từ `appsettings.json` và `appsettings.Development.json`. Hai file này không đưa lên Git; tạo từ `appsettings.example.json` và `appsettings.Development.example.json` có sẵn trong repo. Dùng địa chỉ `localhost` cho các service khác và port trên máy của database.

### 3.4. Deploy lên Render

Bạn sẽ tạo 9 Web Service (mỗi thư mục một cái) và 1 Key Value. Dùng cùng một region cho tất cả, ví dụ Singapore.

**Bước 1. Tạo database trên Neon.** Tạo mỗi service một database như cách B ở mục 3.2, giữ lại 8 chuỗi kết nối dạng `Host=...;SSL Mode=Require`.

**Bước 2. Tạo Redis.** Trên Render chọn **New → Key Value**, cùng region. Tạo xong, chép host nội bộ (`red-xxxxxxxx`). Chuỗi kết nối Redis cho các service là:

```
red-xxxxxxxx:6379
```

**Bước 3. Tạo mỗi service backend một Web Service.** Trên Render chọn **New → Web Service**, kết nối repo `FSA-NEXUS-BACKEND`, rồi điền:

| Trường | Giá trị |
|---|---|
| Name | ví dụ `nexus-user-service` |
| Region | Giống Redis |
| Branch | `main` |
| Language | Docker |
| Root Directory | Thư mục của service, ví dụ `UserService` |
| Dockerfile Path | `./Dockerfile` |
| Instance Type | Free nếu chỉ để demo; xem lưu ý bên dưới |
| Health Check Path (Advanced) | `/health` |

Port đặt vào biến `PORT` (bước 4):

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

**Bước 4. Thêm biến môi trường.** Render không dùng Docker Compose, nên tên biến trong `.env` không được tự đổi sang tên cấu hình .NET.
- **Tên biến:** lấy đúng các tên ở bên trái khối `environment:` trong `docker-compose.yml` của service đó, rồi tự điền giá trị.
- **Giá trị dùng chung:** nên gom `JWT_*`, `INTERNAL_SERVICE_SECRET`... vào một **Environment Group** và gắn cho mọi service, để sau này chỉ sửa một chỗ.

Mọi service:

| Biến | Giá trị |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Development` (giống bản đang chạy; xem lưu ý) |
| `PORT` | Port trong bảng trên |
| `ConnectionStrings__DefaultConnection` | Chuỗi kết nối của service đó từ bước 1 |
| `InternalSecurity__ServiceKey`, `INTERNAL_SERVICE_SECRET` | Cùng một secret ở mọi service |
| `*_SERVICE_URL` (tên như trong compose) | URL công khai của service đích, ví dụ `NOTIFICATION_SERVICE_URL=https://nexus-notification-service.onrender.com` |

Biến riêng của từng service:

| Service | Biến thêm |
|---|---|
| User | `Jwt__Issuer`, `Jwt__Audience`, `Jwt__Signature`, `Redis__ConnectionString`, `CLOUDINARY_*` |
| Catalog | `CLOUDINARY_*` |
| Notification | `Jwt__Issuer`, `Jwt__Audience`, `Jwt__Signature`, `EmailProvider`, `Email__Provider`, `Brevo__*` hoặc `Smtp__*`, `DatabaseInitialization__ApplyMigrationsOnStartup=true` |
| Wallet | `InternalSecurity__AuctionServiceKey`, `Stripe__SecretKey`, `Stripe__WebhookSecret`, `Stripe__SuccessUrl`, `Stripe__CancelUrl` |
| Fulfillment | `GHN_TOKEN`, `GHN_SHOP_ID`, `GHN_BASE_URL`, `GHN_ENVIRONMENT` |
| Gateway | Xem bảng dưới |

Gateway đọc trực tiếp cấu hình JWT và Redis, và cần địa chỉ của từng service:

| Biến | Giá trị |
|---|---|
| `JWT_SIGNATURE`, `JWT_ISSUER`, `JWT_AUDIENCE` | Giống UserService |
| `REDIS_CONNECTION_STRING` | `red-xxxxxxxx:6379` |
| `ReverseProxy__Clusters__user-cluster__Destinations__user-service__Address` | `https://nexus-user-service.onrender.com` |
| `ReverseProxy__Clusters__catalog-cluster__Destinations__catalog-service__Address` | `https://nexus-catalog-service.onrender.com` |
| `ReverseProxy__Clusters__commerce-cluster__Destinations__commerce-service__Address` | `https://nexus-commerce-service.onrender.com` |
| `ReverseProxy__Clusters__log-cluster__Destinations__log-service__Address` | `https://nexus-log-service.onrender.com` |
| `ReverseProxy__Clusters__auction-cluster__Destinations__auction-service__Address` | `https://nexus-auction-service.onrender.com` |
| `ReverseProxy__Clusters__fulfillment-cluster__Destinations__fulfillment-service__Address` | `https://nexus-fulfillment-service.onrender.com` |
| `ReverseProxy__Clusters__notification-cluster__Destinations__notification-service__Address` | `https://nexus-notification-service.onrender.com` |
| `ReverseProxy__Clusters__wallet-cluster__Destinations__wallet-service__Address` | `https://nexus-wallet-service.onrender.com` |
| `Cors__AllowedOrigins__0` | URL frontend, ví dụ `https://nexus-fe.onrender.com` |

Trên Render, Gateway được build từ Git nên không có `appsettings.json`; nó tự đọc bảng route từ `appsettings.example.json`. Các biến địa chỉ cluster ở trên sẽ ghi đè giá trị `localhost` trong file đó.

**Bước 5. Deploy các service theo thứ tự:** User → Catalog → Commerce → Notification → Fulfillment → Wallet → Log → Auction.
- Đợi từng service hiện **Live**.
- Sau đó mở `https://<service>.onrender.com/health` để kiểm tra.

**Bước 6. Deploy Gateway sau cùng**, rồi kiểm tra `https://<gateway>.onrender.com/health` và `/swagger`.

**Bước 7. Đăng ký webhook**

| Nhà cung cấp | URL webhook | Sau đó |
|---|---|---|
| Stripe | `https://<gateway>.onrender.com/api/v1/wallets/stripe/webhooks` | Chép signing secret vào `Stripe__WebhookSecret` của WalletService |
| GHN | `https://<gateway>.onrender.com/webhooks/ghn` | |

**Bước 8. Trỏ frontend về Gateway.** Ở bản deploy frontend:
- đặt `API_GATEWAY_URL` và `REALTIME_URL` bằng URL Gateway;
- thêm URL frontend vào `Cors__AllowedOrigins__0` của Gateway.

**Bước 9. Sau lần deploy đầu tiên thành công:**
- có thể đặt lại `DatabaseInitialization__ApplyMigrationsOnStartup=false` cho NotificationService nếu muốn tự quản lý migration;
- **đổi mật khẩu các tài khoản mẫu.**

Render tự deploy lại khi bạn push lên `main`. Mỗi Web Service có Root Directory riêng, nên chỉ service nào có file thay đổi mới bị build lại.

**Lưu ý**
- **Gói Free sẽ ngủ** sau khoảng 15 phút không có request. Khi đó request đầu tiên mất tới một phút, và các worker nền (hết hạn thanh toán, vòng đời phiên đấu giá, thử lại) cũng dừng trong lúc ngủ. Muốn demo ổn định thì dùng gói trả phí.
- **`ASPNETCORE_ENVIRONMENT=Production` sẽ tắt migration lúc khởi động của NotificationService.** Khi đó chạy migration từ máy của bạn, trỏ vào database Neon:

  ```powershell
  dotnet ef database update --project Notification.Infrastructure --startup-project Notification.Api
  ```

### 3.5. Biến môi trường

File mẫu trong mỗi thư mục service:
- `.env.example`: đầy đủ (mọi service).
- `.env.local.example`: dùng database local (trừ Wallet).
- `.env.server.example`: chạy trên server (trừ Wallet).

| Biến | Service dùng | Ý nghĩa |
|---|---|---|
| `<SERVICE>_DB_CONNECTION` | Từng service | Chuỗi kết nối PostgreSQL của service đó (bảng ở bước 5). Commerce, Notification, Fulfillment, Log, Auction **bắt buộc** có, thiếu thì compose dừng |
| `JWT_SIGNATURE` | User, Gateway, Notification | Khóa ký JWT. Ba service phải dùng cùng một giá trị |
| `JWT_ISSUER`, `JWT_AUDIENCE` | User, Gateway, Notification | Phải khớp nhau giữa các service |
| `INTERNAL_SERVICE_SECRET` | Tất cả | Khóa gửi trong header `X-Internal-Service-Key` khi service gọi nhau. Wallet bắt buộc có |
| `REDIS_CONNECTION_STRING` | User, Gateway | Mặc định `redis:6379` |
| `*_SERVICE_URL` | Gateway và service gọi chéo | Địa chỉ service đích. Trong Docker dùng tên container, ví dụ `http://user-service:8001` |
| `GHN_TOKEN`, `GHN_SHOP_ID`, `GHN_BASE_URL` | Fulfillment | Tài khoản GHN; mặc định trỏ môi trường staging |
| `STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET` | Wallet | Nạp tiền qua Stripe |
| `EMAIL_PROVIDER` | Notification | `Brevo`, `Smtp` hoặc `Resend`, kèm key của nhà cung cấp tương ứng |
| `CLOUDINARY_*` | User, Catalog | Lưu ảnh đại diện, ảnh sản phẩm, tài liệu đăng ký seller |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Tất cả | Gửi trace về Tempo; để trống là tắt |

`.env`, `appsettings.json` và `appsettings.Development.json` đều chứa khóa thật, không đưa lên Git.

## 4. Danh sách service

| Service | Port | Việc chính | Số endpoint (internal / admin) |
|---|---|---|---|
| **Gateway** | 8080 | Cửa vào duy nhất, xác thực JWT, rate limit, chuyển tiếp | 86 route |
| **UserService** | 8001 | Tài khoản, đăng nhập, phiên, seller, uy tín, báo cáo vi phạm | 105 (19 / 34) |
| **CatalogService** | 8002 | Danh mục, sản phẩm, biến thể (SKU), ảnh, đánh giá sản phẩm | 75 (19 / 8) |
| **CommerceService** | 8003 | Giỏ hàng, báo giá checkout, đơn hàng, mã giảm giá, hoàn tiền, đơn đấu giá | 88 (8 / 13) |
| **LogService** | 8004 | Gom nhật ký kiểm toán, cảnh báo bảo mật, tình trạng hệ thống | 11 (0 / 6) |
| **AuctionService** | 8005 | Phiên đấu giá, đặt cọc, trả giá thời gian thực, người thắng | 75 (11 / 21) |
| **FulfillmentService** | 8006 | Kho, tồn kho, giữ chỗ, vận đơn GHN, tra phí ship | 83 (38 / 2) |
| **NotificationService** | 8007 | Thông báo trong app, email, OTP, push, mẫu thông báo | 83 (4 / 15) |
| **WalletService** | 8008 | Ví, giữ tiền, nạp Stripe, rút tiền, sổ cái kép, đối soát | 90 (23 / 34) |

Số endpoint đếm từ các thuộc tính `[HttpGet]`, `[HttpPost]`... trong controller. Tổng cộng khoảng 610.

## 5. Gateway

Gateway dùng YARP. Gateway không có database và không chứa nghiệp vụ.

### Thứ tự xử lý một request

| Bước | Middleware | Việc |
|---|---|---|
| 1 | `GlobalExceptionMiddleware` | Bắt mọi lỗi, trả về dạng `application/problem+json` kèm `traceId` |
| 2 | `ClientContextMiddleware` | **Chống giả danh:** request từ ngoài mà tự gắn `x-user-id`, `x-user-roles`, `x-user-permissions` hay `x-internal-service-key` bị chặn 403. Chặn luôn `/api/v1/notifications/email/*` từ bên ngoài |
| 3 | CORS | Policy `AllowFrontend`, hỗ trợ credentials cho SignalR; giới hạn theo `Cors:AllowedOrigins` nếu có cấu hình |
| 4 | Authentication / Authorization | Kiểm JWT Bearer (issuer, audience, chữ ký) |
| 5 | `SensitiveRateLimitMiddleware` | Giới hạn theo IP cho các route nhạy cảm (bảng dưới), đếm bằng Redis, Redis lỗi thì đếm trong bộ nhớ |
| 6 | `AdminAuthorizationGuardMiddleware` | `/api/v1/admin/*` và `/api/v1/auction-settlements` cần role `admin`, `staff` hoặc `administrator`; thiếu đăng nhập trả 401, sai role trả 403 |
| 7 | `IdempotencyGuardMiddleware` | Với POST/PUT/PATCH có header `Idempotency-Key`: rỗng hoặc dài quá 128 ký tự thì trả 400 |
| 8 | `ResponseEnvelopeMiddleware` | Chuẩn hóa định dạng phản hồi |
| 9 | YARP | Gắn danh tính người dùng vào header rồi chuyển tới service đích |

### Rate limit

| Route | Giới hạn mỗi IP |
|---|---|
| `POST /api/v1/auth/login` | 10 lần / 60 giây |
| `POST /api/v1/auth/register` | 5 lần / 300 giây |
| `POST /api/v1/auth/otp/verify` | 5 lần / 60 giây |
| `POST /api/v1/auth/otp/resend` | 3 lần / 60 giây |

Vượt giới hạn trả `429` kèm header `Retry-After`.

### Bảng route

Route khai báo trong mục `ReverseProxy:Routes`.
- **Không có `appsettings.json`** (vừa clone về, hoặc build Docker từ Git như trên Render): Gateway tự đọc `appsettings.example.json`, là bản chuẩn có trên Git.
- **Có `appsettings.json` ở máy:** file này được ưu tiên. Khi kéo code mới về phải chép lại phần `Routes` từ bản example, nếu không các route mới sẽ trả 404.
- **Địa chỉ các service** (`Clusters`) bị ghi đè bằng biến môi trường: `*_SERVICE_URL` khi chạy Docker Compose, hoặc `ReverseProxy__Clusters__...` trên Render.
- **Route internal:** `/api/v1/internal/*` không được khai báo, nên từ ngoài gọi vào sẽ nhận 404.

## 6. Chi tiết từng service

Service nào cũng có:
- `GET /health`;
- cặp `GET /api/v1/internal/audit-logs/unsynced` và `POST /api/v1/internal/audit-logs/mark-synced` để LogService lấy nhật ký (mục 6.8).

### 6.1. UserService (8001)

Quản lý danh tính và mọi thứ gắn với một con người: tài khoản, phiên đăng nhập, hồ sơ seller, điểm uy tín.

| Nhóm | Đường dẫn | Việc |
|---|---|---|
| Xác thực | `/api/v1/auth/*` | Đăng ký kèm OTP email, đăng nhập bằng email hoặc username, đăng nhập Google, refresh token, đăng xuất một hoặc mọi thiết bị, quên và đổi mật khẩu |
| Tôi | `/api/v1/me/*` | Hồ sơ, ảnh đại diện, sổ địa chỉ (có địa chỉ mặc định), phiên đăng nhập đang mở, điểm uy tín, án phạt, báo cáo đã gửi |
| Seller | `/api/v1/sellers/*` | Đăng ký bán hàng (OTP và tài liệu), trạng thái hồ sơ, hồ sơ shop, trang trưng bày (showcase), danh sách shop công khai |
| Người dùng công khai | `/api/v1/users/*` | Hồ sơ, lịch sử uy tín, đánh giá nhận được, gửi báo cáo vi phạm kèm file |
| Đánh giá người bán | `/api/v1/reviews/*` | Kiểm tra quyền đánh giá, gửi đánh giá, tải file |
| Uy tín | `/api/v1/reputation/policy` | Chính sách tính điểm |
| Admin | `/api/v1/admin/*` | Người dùng (tạo, sửa, khóa, mở khóa, gán role, chỉnh điểm), duyệt hoặc từ chối đăng ký seller, tạm ngưng seller, xử lý báo cáo và án phạt, ẩn đánh giá, vi phạm đấu giá, cấu hình hệ thống có lịch sử thay đổi |

Role có sẵn: `Buyer`, `Seller`, `Staff`, `Support`, `Admin`/`Administrator`. JWT hết hạn sau 60 phút, gia hạn bằng refresh token.

Ngưỡng điểm để đăng ký seller và điểm khởi đầu của seller là cấu hình (`SystemConfigs`), Admin chỉnh được qua `/api/v1/admin/configs`.

**Gọi tới:** Notification (gửi OTP, email tài khoản), Fulfillment (tạo kho cho seller vừa được duyệt), Commerce (kiểm tra quyền đánh giá).

**Việc nền:**
- `SellerWarehouseRetryWorker`: tạo lại kho cho seller nếu lần tạo lúc duyệt bị lỗi.
- `NotificationRetryWorker`: gửi lại thông báo thất bại.

### 6.2. CatalogService (8002)

| Nhóm | Đường dẫn | Việc |
|---|---|---|
| Danh mục | `/api/v1/categories/*` | Cây danh mục; Admin thêm, sửa, xóa |
| Sản phẩm | `/api/v1/products/*` | Danh sách, tìm kiếm, chi tiết, tạo, sửa, đổi trạng thái, ảnh, thêm biến thể, chọn biến thể mặc định |
| Sản phẩm đấu giá | `/api/v1/products/auction*` | Tạo sản phẩm dùng cho đấu giá, đối chiếu danh mục theo lô (tối đa 100 sản phẩm) cho AuctionService |
| Biến thể (SKU) | `/api/v1/variants/*` | Sửa giá, thuộc tính, trạng thái, ảnh riêng của từng biến thể |
| Ảnh | `/api/v1/images/*` | Sửa thứ tự, xóa |
| Của seller | `/api/v1/seller/products/*` | Sản phẩm của tôi, sản phẩm đấu giá của tôi, gợi ý mã SKU |
| Đánh giá sản phẩm | `/api/v1/products/{id}/reviews`, `/api/v1/reviews/*` | Điểm trung bình, danh sách, kiểm tra quyền, gửi, sửa, xóa |
| Báo cáo sản phẩm | `/api/v1/products/{id}/reports` | Người dùng báo cáo sản phẩm vi phạm |
| Admin | `/api/v1/admin/products`, `/admin/reviews`, `/admin/reports/products` | Kiểm duyệt sản phẩm, đánh giá, báo cáo |

Route internal dành cho Commerce và Auction:
- Lấy SKU theo lô, kiểm tra SKU còn bán được không.
- Kiểm tra khi buyer đổi biến thể trong giỏ.
- Đánh dấu đã đặt hàng.
- Khóa và mở khóa sản phẩm đang đấu giá.

**Gọi tới:** Fulfillment (khởi tạo tồn kho cho SKU mới), User (thông tin seller), Notification.

**Việc nền:** `InventoryInitializationWorker` khởi tạo lại tồn kho cho các SKU mà lần gọi Fulfillment đầu tiên bị lỗi.

### 6.3. CommerceService (8003)

Trung tâm của luồng mua hàng: giữ giỏ hàng, tính tiền, tạo đơn, và điều phối thanh toán, giao hàng, hoàn tiền với các service khác.

| Nhóm | Đường dẫn | Việc |
|---|---|---|
| Giỏ hàng | `/api/v1/carts/me/*` | Thêm, sửa số lượng, đổi biến thể, xóa, nhóm theo shop, tính tiền, kiểm tra trước checkout, gộp giỏ khách vãng lai |
| Báo giá | `/api/v1/checkouts/quote` | Báo giá có hạn (tiền hàng, phí ship theo từng shop, giảm giá), tính lại khi đổi địa chỉ hoặc đơn vị vận chuyển |
| Đơn hàng | `/api/v1/orders/*` | Tạo đơn, thanh toán, xem chi tiết, đổi địa chỉ, xem vận đơn, xem hoàn tiền |
| Đơn con | `/api/v1/sub-orders/*` | Seller nhận hoặc từ chối; buyer xác nhận đã nhận, hủy, yêu cầu hoàn tiền, khiếu nại; xem hành trình giao hàng, chi tiết tài chính, tạo lại vận đơn |
| Mã giảm giá | `/api/v1/discounts/*` | Seller tạo mã; buyer xem mã dùng được, kiểm tra mã, nhận gợi ý mã tốt nhất |
| Hoàn tiền | `/api/v1/refunds/*` | Danh sách, duyệt, từ chối |
| Đơn đấu giá | `/api/v1/auction-orders/*` | Đơn sinh ra từ phiên đấu giá: chọn địa chỉ, thanh toán, seller nhận hoặc từ chối, xác nhận nhận hàng, hủy |
| Admin | `/api/v1/admin/*` | Mọi đơn và đơn con, doanh thu, chi phí ship, phí sàn, quỹ hoàn tiền, gỡ án phạt buyer từ chối nhận hàng |

Trạng thái đơn con: `PendingPayment → Paid → SellerAccepted → Shipping → Shipped → Delivered → Completed`, cùng các nhánh `Cancelled`, `Expired`, `Refunded`, `Returning`.

Phí sàn mặc định 5% (`PlatformFee:DefaultPercent`), Admin đổi được. Buyer từ chối nhận hàng với mã lý do GHN nằm trong danh sách cấu hình thì bị trừ 5 điểm uy tín.

**Gọi tới:** Wallet (thanh toán, giữ và trả tiền), Catalog (giá, tình trạng SKU), Fulfillment (giữ tồn kho, phí ship, vận đơn), User (địa chỉ, uy tín), Auction (kết quả phiên), Notification.

**Việc nền:**

| Worker | Việc |
|---|---|
| `PaymentTimeoutWorker` | Hủy đơn quá hạn thanh toán, nhả tồn kho, thử lại hoàn tiền bị lỗi |
| `DeliveredAutoCompleteWorker` | Tự hoàn tất đơn con đã giao sau 3 ngày nếu buyer không xác nhận |
| `SettlementRetryWorker` | Thử lại trả tiền cho seller, trả lại trợ giá voucher của đơn bị hủy |
| `AuctionFinancialRetryWorker`, `AuctionCallbackRetryWorker` | Thử lại các bước tài chính và báo kết quả cho AuctionService |
| `NotificationOutboxWorker` | Gửi thông báo đã xếp hàng sang NotificationService |

### 6.4. AuctionService (8005)

| Nhóm | Đường dẫn | Việc |
|---|---|---|
| Phiên | `/api/v1/auctions/*` | Danh sách, chi tiết, tạo, sửa, hủy, tạo lại, lịch sử trạng thái, kết quả |
| Trả giá | `/api/v1/auctions/{id}/bids`, `/api/v1/me/bids` | Đặt giá, xem lịch sử giá |
| Đặt cọc | `/api/v1/auctions/{id}/deposits`, `/api/v1/me/deposits` | Mức cọc yêu cầu, đặt cọc, xem cọc của tôi |
| Mua ngay | `/api/v1/auctions/{id}/buy-now` | Mua luôn ở giá mua ngay |
| Người thắng | `.../winner-offers/*`, `.../second-chance/*` | Chấp nhận hoặc từ chối lời mời mua; mời người giá cao kế tiếp (second chance) khi người thắng bỏ |
| Giá sàn | `.../reserve-approval/*` | Seller chấp nhận bán hay không khi giá cuối thấp hơn giá sàn |
| Theo dõi | `/api/v1/auctions/{id}/watch`, `/api/v1/me/watchlist` | Danh sách theo dõi |
| Của seller | `/api/v1/seller/auctions/*` | Phiên của tôi, người tham gia, lịch sử giá, giá; thống kê và lịch sử của một seller |
| Báo cáo | `/api/v1/auctions/{id}/reports` | Báo cáo phiên vi phạm |
| Admin | `/api/v1/admin/auctions/*`, `/admin/auction-configs/*` | Duyệt, từ chối, buộc hủy, đổi lịch, vô hiệu một lượt giá, đối soát cọc, cấu hình (kể cả chính sách cọc) |

Trạng thái phiên: `Draft`, `PendingApproval`, `Scheduled`, `Running`, `Ended`, `Settled`, `Failed`, `Cancelled`.

Seller cần **tối thiểu 60 điểm uy tín** để tạo phiên.

**Thời gian thực:** SignalR hub `/hubs/auctions`.
- `JoinAuction(auctionId)`: vào nhóm `auction:{id}` để nhận giá mới.
- `LeaveAuction`: rời nhóm.

**Gọi tới:** Catalog (khóa sản phẩm, đánh dấu đã bán), User (điều kiện được trả giá, uy tín, vi phạm), Wallet (giữ và trả tiền cọc), Commerce (tạo đơn cho người thắng), Notification.

**Việc nền:**
- `AuctionLifecycleWorker`: quét mỗi 5 giây (`AuctionLifecycle:IntervalSeconds`, từ 1 đến 300).
  - Chuyển phiên `Scheduled → Running` khi tới giờ, `Running → Ended/Failed` khi hết giờ.
  - Đóng các lời mời mua đã quá hạn.
  - Mỗi phiên xử lý trong một scope riêng, nên lỗi ở một phiên không ảnh hưởng phiên khác.
- Đồng bộ với Catalog và Commerce, gửi thông báo.

### 6.5. FulfillmentService (8006)

| Nhóm | Đường dẫn | Việc |
|---|---|---|
| Kho | `/api/v1/warehouses/*` | Kho của seller: tạo, sửa, bật tắt |
| Tồn kho | `/api/v1/inventories/*` | Xem, điều chỉnh, điều chỉnh hàng loạt, nhập từ file (xem trước rồi xác nhận), ngưỡng cảnh báo, hàng sắp hết, hàng tồn lâu, thống kê, sổ biến động kho (xuất được file) |
| Vận chuyển | `/api/v1/shipping/*` | Tỉnh, huyện, xã; dịch vụ GHN; ca lấy hàng; tính phí |
| Vận đơn | `/api/v1/shipments/*` | Danh sách, chi tiết, tra mã vận đơn, hủy, in nhãn, đồng bộ trạng thái, xác nhận hàng hoàn |
| Webhook | `POST /webhooks/ghn` | GHN báo trạng thái vận đơn |
| Giả lập | `/api/v1/shipments/{tracking}/simulate-shipper-status` | Giả lập shipper đổi trạng thái để demo khi không có GHN thật |
| Admin | `/api/v1/admin/fulfillment/*` | Bảng điều khiển, lịch sử webhook |

Đây là service có nhiều route internal nhất (38), dùng cho:
- giữ chỗ tồn kho: giữ, xác nhận, nhả, nhả theo lô, tự hết hạn;
- giữ hàng cho đấu giá;
- tạo và hủy vận đơn;
- báo giá ship, kiểm tra địa chỉ.

**Gọi tới:** GHN, Commerce (báo đã giao), Notification.

**Việc nền:**
- `ReservationAutoExpireWorker`: nhả giữ chỗ đã quá hạn.
- `CommerceDeliveryNotificationWorker`: báo Commerce khi vận đơn đổi trạng thái.

### 6.6. NotificationService (8007)

| Nhóm | Đường dẫn | Việc |
|---|---|---|
| Của tôi | `/api/v1/notifications/me`, `/{id}` | Danh sách, số chưa đọc, đánh dấu đã đọc một hoặc tất cả |
| Tùy chọn | `/api/v1/notifications/preferences` | Bật tắt từng loại thông báo |
| Thiết bị | `/api/v1/notifications/devices` | Đăng ký và gỡ token push (FCM) |
| Nhận sự kiện | `/api/v1/notifications/<loại-sự-kiện>` | Khoảng 30 loại do service khác gửi tới, liệt kê bên dưới |
| Email | `/api/v1/notifications/email/*` | OTP, email khóa và mở khóa tài khoản. Gateway chặn nhóm này từ bên ngoài |
| Admin | `/api/v1/admin/notifications/*` | Mẫu thông báo, kênh gửi, lịch sử gửi và log từng lần, gửi lại, nhật ký sự kiện, tình trạng worker |

Các loại sự kiện nhận vào:
- **Đơn hàng:** thanh toán, quyết định của seller, hoàn tất, hoàn tiền, quyết toán.
- **Đấu giá:** bắt đầu, bị vượt giá, thắng, thất bại, hủy, cọc, quá hạn thanh toán.
- **Vận đơn.**
- **Ví:** nạp, rút.
- **Tài khoản:** đổi mật khẩu, bị khóa.
- **Seller được duyệt.**

**Kênh gửi:**
- **Trong app:** lưu database và đẩy realtime qua SignalR `/hubs/notifications` (cần đăng nhập).
- **Email:** qua Brevo, SMTP hoặc Resend, chọn bằng `EMAIL_PROVIDER`.
- **Push:** qua Firebase Cloud Messaging, cần `FCM_PROJECT_ID` và file credentials (`docker-compose.fcm.yml`).

**Việc nền:**
- `DurableOtpWorker`: gửi OTP có lưu trạng thái, thử lại tối đa 3 lần.
- `DatabaseEmailWorker`, `EmailBackgroundWorker`: hàng đợi gửi email, thử lại có giãn cách.
- `EventLogRetentionWorker`: dọn nhật ký sự kiện cũ, mặc định tắt.

### 6.7. WalletService (8008)

| Nhóm | Đường dẫn | Việc |
|---|---|---|
| Ví của tôi | `/api/v1/wallets/me`, `/transactions` | Số dư, lịch sử giao dịch |
| Nạp tiền | `/api/v1/wallets/topups/*` | Tạo phiên thanh toán Stripe, tiếp tục phiên dang dở, xem trạng thái |
| Webhook | `POST /api/v1/wallets/stripe/webhooks` | Stripe báo kết quả thanh toán |
| Rút tiền | `/api/v1/wallets/withdrawals/*`, `/bank-accounts/*` | Tài khoản ngân hàng, yêu cầu rút, hủy |
| Chuyển tiền | `/api/v1/wallets/transfers` | Chuyển giữa hai ví |
| Giữ tiền | `/api/v1/wallets/holds/*` | Giữ, nhả, thu (capture), hoàn phần đã thu; dùng cho cọc đấu giá và thanh toán đơn |
| Thanh toán đơn | `/api/v1/wallets/checkout/direct/*` | Trừ tiền đơn hàng, tiếp tục, hủy |
| Admin | `/api/v1/admin/wallets/*` | Danh sách ví, đóng băng và mở, điều chỉnh số dư, duyệt rút tiền, quỹ hoàn tiền, ngân sách trợ giá voucher, doanh thu sàn, sổ cái (nhật ký, bảng cân đối thử, dòng tiền), đối soát (lượt chạy, sai lệch), xử lý Stripe lệch |

Tiền được ghi theo **sổ cái kép**: mỗi giao dịch sinh bút toán Nợ/Có cân nhau. Admin xem bảng cân đối thử để kiểm tra tổng Nợ bằng tổng Có.

23 route internal dành cho Commerce và Auction: thanh toán, quyết toán cho seller, hoàn tiền, giữ trợ giá, hết hạn thanh toán. Wallet kiểm tra khóa bằng attribute `RequireInternalServiceKey` và `RequireAuctionServiceKey` gắn trên từng action.

**Việc nền:**
- `JournalPostingWorker`: ghi bút toán vào sổ cái.
- `StripeTopupReconciliationWorker`: đối soát các lượt nạp Stripe còn treo.
- `WithdrawalNotificationRetryWorker`: gửi lại thông báo rút tiền.

### 6.8. LogService (8004)

| Nhóm | Đường dẫn | Việc |
|---|---|---|
| Nhật ký | `/api/v1/logs/*` | Tra cứu nhật ký, loại sự kiện |
| Nhận theo lô | `POST /api/v1/logs/batch` | Service khác đẩy nhật ký theo lô |
| Admin | `/api/v1/admin/audit-logs/*`, `/security-alerts/*`, `/system-health` | Nhật ký kiểm toán, tình trạng đồng bộ, cảnh báo bảo mật, tình trạng hệ thống |

**Cách gom nhật ký:**
1. Mỗi service ghi nhật ký kiểm toán vào database của chính nó.
2. `AuditSyncWorker` của LogService định kỳ gọi `GET /api/v1/internal/audit-logs/unsynced` của từng service (kèm khóa internal).
3. Lưu xong, LogService gọi `mark-synced` để đánh dấu.
4. Service nguồn tạm ngừng thì lần chạy sau lấy tiếp, không mất bản ghi.

## 7. Các luồng nghiệp vụ chính

### Mua hàng
1. Buyer thêm sản phẩm vào giỏ. Commerce kiểm tra giá và tình trạng SKU với Catalog.
2. `POST /checkouts/quote`: Commerce lấy phí ship từng shop từ Fulfillment, áp mã giảm giá, trả báo giá có hạn.
3. `POST /orders`: tạo đơn và các đơn con. Fulfillment giữ chỗ tồn kho.
4. `POST /orders/{id}/pay`: Wallet trừ tiền ví và giữ lại. Quá hạn chưa trả thì `PaymentTimeoutWorker` hủy đơn và nhả tồn kho.
5. Seller nhận đơn con. Fulfillment tạo vận đơn GHN.
6. GHN gửi webhook. Fulfillment cập nhật trạng thái và báo Commerce.
7. Buyer xác nhận đã nhận, hoặc hệ thống tự hoàn tất sau 3 ngày.
8. Wallet trả tiền cho seller sau khi trừ phí sàn. Lỗi thì `SettlementRetryWorker` thử lại.

### Đấu giá
1. Seller (từ 60 điểm uy tín) tạo sản phẩm đấu giá và phiên. Phiên chờ Admin duyệt.
2. Admin duyệt, phiên chuyển `Scheduled`. Tới giờ, `AuctionLifecycleWorker` chuyển sang `Running`.
3. Người tham gia đặt cọc (Wallet giữ tiền), rồi trả giá. Giá mới đẩy qua `/hubs/auctions`.
4. Hết giờ, phiên chuyển `Ended`.
   - Giá cuối dưới giá sàn: seller quyết định có bán không.
   - Người thắng không mua: mời người giá cao kế tiếp (second chance).
5. Commerce tạo đơn đấu giá. Người thắng thanh toán, giao hàng như đơn thường.
6. Cọc của người thua được nhả lại. Phiên kết thúc ở `Settled` hoặc `Failed`.

### Nạp tiền vào ví
1. `POST /wallets/topups/stripe`: Wallet tạo phiên thanh toán Stripe, trả link cho Frontend.
2. Người dùng thanh toán trên Stripe.
3. Stripe gọi webhook. Wallet cộng tiền và ghi sổ cái.
4. Webhook không tới thì `StripeTopupReconciliationWorker` hỏi lại Stripe.

### Đăng ký bán hàng
1. Buyer gửi `POST /sellers/registration`, xác thực OTP email, tải tài liệu lên.
2. Admin duyệt ở `/admin/seller-registrations`.
3. Duyệt xong, UserService gán role Seller và gọi Fulfillment tạo kho. Tạo lỗi thì `SellerWarehouseRetryWorker` thử lại.

## 8. Giao tiếp giữa các service

| Gọi từ | Gọi tới | Để làm gì |
|---|---|---|
| User | Notification | OTP, email tài khoản |
| User | Fulfillment | Tạo kho cho seller mới |
| Catalog | Fulfillment | Khởi tạo tồn kho cho SKU mới |
| Commerce | Catalog, Fulfillment, Wallet, User | Giá, tồn kho, phí ship, vận đơn, thanh toán, địa chỉ |
| Auction | Catalog, User, Wallet, Commerce | Khóa sản phẩm, điều kiện trả giá, cọc, đơn cho người thắng |
| Fulfillment | Commerce | Báo trạng thái giao hàng |
| Log | Tất cả | Lấy nhật ký kiểm toán chưa đồng bộ |
| Mọi service | Notification | Gửi thông báo |

- Route gọi chéo nằm dưới `/api/v1/internal/...`, cùng tiền tố cho mọi service.
- Service gọi đi gửi kèm header `X-Internal-Service-Key` với giá trị `INTERNAL_SERVICE_SECRET`.
- Mức kiểm tra khóa này hiện khác nhau giữa các service, xem mục 13.

Định dạng phản hồi chung:
- Thành công: `200` (có body), `201` (tạo mới), `204` (không có body).
- Lỗi theo RFC 9110 dạng `application/problem+json`, gồm `errorCode`, `detail`, `traceId`, `timestamp`.

## 9. Bảo mật, độ tin cậy, xử lý lỗi

- **Xác thực:**
  - JWT ký HMAC, hết hạn sau 60 phút, có refresh token.
  - Người dùng xem và thu hồi được từng phiên đăng nhập.
  - Hỗ trợ đăng nhập Google.
- **Chống giả danh:** chỉ Gateway được gắn header `x-user-*`. Request từ ngoài tự gắn các header này bị chặn.
- **Phân quyền:**
  - Route admin bị Gateway chặn trước, service kiểm tra lại lần nữa.
  - Service kiểm tra quyền sở hữu tài nguyên, ví dụ seller chỉ sửa được sản phẩm của mình.
- **Chống dò mật khẩu và spam OTP:** rate limit theo IP ở Gateway (mục 5).
- **Chống trừ tiền hai lần:** API tạo giao dịch nhận header `Idempotency-Key`.
- **Tiền:**
  - Sổ cái kép, có đối soát định kỳ và đối soát với Stripe.
  - Admin đóng băng được ví khi nghi ngờ.
- **Lỗi khi gọi service khác:**
  - Bước chính (thanh toán, trừ kho) lỗi thì trả lỗi rõ ràng cho người dùng.
  - Bước phụ (thông báo, tạo kho, quyết toán) được xếp hàng và thử lại bằng worker, không làm hỏng giao dịch chính.
- **Theo dõi request:** mọi phản hồi có header `X-Trace-Id`. Bật `OTEL_EXPORTER_OTLP_ENDPOINT` để xem toàn bộ đường đi của một request trên Grafana Tempo.

## 10. Kiểm thử

Mỗi service có project test riêng (xUnit). Chạy trong thư mục service:

```powershell
cd CommerceService
dotnet test
```

| Service | Project test | Số hàm test (`[Fact]`/`[Theory]`) |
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

Tổng khoảng 2.300 hàm test. Một `[Theory]` có thể chạy nhiều ca, nên số ca thực chạy sẽ nhiều hơn.

Số liệu trên đếm từ mã nguồn, không phải kết quả một lần chạy.

LogService và AuctionService có ít test so với độ phức tạp của chúng.

## 11. CI/CD và triển khai

**Triển khai:** Render tự deploy lại khi bạn push lên `main`. Mỗi Web Service có Root Directory riêng, nên chỉ service nào có file thay đổi mới bị build lại. Cách thiết lập ở mục 3.4.

**Workflow CI:**
- Mỗi thư mục service vẫn giữ `.github/workflows/ci-cd.yml` từ repo gốc. Workflow này build image khi có pull request, và khi push vào `dev` thì đẩy lên Docker Hub rồi gọi deploy hook của Render.
- **GitHub chỉ chạy workflow nằm ở `.github/workflows/` tại gốc repo**, nên các file này không chạy trong repo này. Chúng được giữ lại để tham khảo.
- Muốn có CI ở đây, cần thêm một workflow ở gốc repo chạy `dotnet test` cho từng thư mục service.

Image build từ `mcr.microsoft.com/dotnet/sdk:8.0`, chạy trên image `aspnet:8.0`.

## 12. Cấu trúc mã nguồn

Mọi service theo cùng một khuôn (lấy CatalogService làm ví dụ):

```
CatalogService/
  Catalog.Api/              Controller, middleware, worker nền, Program.cs, appsettings
  Catalog.Application/      Use case, DTO, interface (không phụ thuộc hạ tầng)
  Catalog.Domain/           Entity, enum, quy tắc nghiệp vụ thuần
  Catalog.Infrastructure/   EF Core DbContext, migration, HttpClient gọi service khác
  Catalog.Tests/            Test tự động
  Dockerfile
  docker-compose.yml        Chạy service, nối vào network nexus-network
  docker-compose.db.yml     PostgreSQL local (tùy chọn)
  .env.example              Mẫu biến môi trường
  docs/, specs/             Tài liệu API và đặc tả
```

Phụ thuộc đi một chiều: `Api → Application → Domain`. `Infrastructure` cài đặt các interface do `Application` khai báo.

Gateway khác khuôn vì không có nghiệp vụ:

```
Gateway/
  Gateway/
    Authentication/   JWT, scheme riêng cho AuctionService gửi thông báo
    Middlewares/      Global/ (lỗi, chống giả danh, định dạng phản hồi), Features/ (rate limit, admin, idempotency)
    Transforms/       Gắn danh tính người dùng vào header chuyển tiếp
    Extensions/       Swagger tổng hợp, OpenTelemetry
  Gateway.Tests/
```

| Thư mục | Nội dung |
|---|---|
| `UserService/` | Tài khoản, seller, uy tín |
| `CatalogService/` | Sản phẩm, danh mục |
| `CommerceService/` | Giỏ hàng, đơn hàng |
| `LogService/` | Nhật ký kiểm toán |
| `AuctionService/` | Đấu giá |
| `FulfillmentService/` | Kho, vận chuyển |
| `NotificationService/` | Thông báo |
| `WalletService/` | Ví, thanh toán |
| `Gateway/` | API Gateway |

## 13. Giới hạn hiện tại

- **Khóa internal chưa thống nhất:**
  - Notification, Fulfillment, Log bật middleware kiểm tra `X-Internal-Service-Key`.
  - Wallet và Auction kiểm tra khóa bằng attribute gắn trên action và controller internal.
  - User, Catalog, Commerce đang tắt middleware (dòng đăng ký bị comment). Chỉ vài endpoint internal của ba service này, như route audit-log, tự kiểm tra khóa; số còn lại nhận request từ bất kỳ ai trong mạng nội bộ.
  - Gateway không mở route internal ra ngoài, nhưng cần bật lại đồng bộ trước khi chạy thật.
- **Gọi đồng bộ dây chuyền:** mọi giao tiếp là REST đồng bộ. Một service chậm làm chậm cả chuỗi gọi; phần bù trừ dựa vào worker thử lại, chưa có circuit breaker đầy đủ.
- **Route Gateway ở máy có thể bị cũ:** `appsettings.json` ở máy được ưu tiên hơn bản example, nên phải tự cập nhật khi có route mới.
- **Gọi chéo giữa các môi trường:** `.env` có thể trỏ `*_SERVICE_URL` tới bản trên Render. Khi đó Gateway local gọi service trên cloud, không gọi container vừa build.
- **Tài liệu trong `docs/`, `specs/` và README con của từng service có chỗ đã cũ** (ví dụ còn nhắc gRPC, RabbitMQ). Khi tài liệu và code khác nhau, code là đúng.
- **Chưa có CI ở gốc repo** (mục 11).
- **Push và Resend chưa cấu hình sẵn:** cần tự điền `FCM_*`, `RESEND_*`.
- **GHN dùng môi trường staging;** trình giả lập shipper chỉ dành cho demo.
- **Ít test:** LogService và AuctionService có ít test so với phần còn lại.

## 14. Lỗi thường gặp

| Hiện tượng | Cách xử lý |
|---|---|
| `network nexus-network declared as external, but could not be found` | Chạy `docker network create nexus-network` |
| `COMMERCE_DB_CONNECTION is required` (hoặc biến `*_DB_CONNECTION` khác) | Chưa có `.env`, hoặc `.env` thiếu chuỗi kết nối. Chép từ `.env.example` và điền |
| `INTERNAL_SERVICE_SECRET must be set` khi chạy Wallet | Thêm biến này vào `WalletService/.env` |
| NotificationService báo lỗi "relation ... does not exist" | Bảng chưa được tạo. Đặt `NOTIFICATION_APPLY_MIGRATIONS=true` (trên Render: `DatabaseInitialization__ApplyMigrationsOnStartup=true`) rồi khởi động lại |
| Gọi qua Gateway trả 404 nhưng gọi thẳng service thì được | Route chưa có trong `Gateway/appsettings.json` ở máy. Chép phần `ReverseProxy:Routes` từ `appsettings.example.json`, hoặc xóa file ở máy, rồi build lại Gateway |
| Gateway trên Render trả 502 | Thiếu hoặc sai biến `ReverseProxy__Clusters__...__Address`, hoặc service đích đang ngủ. Mở thẳng `/health` của service đó để kiểm tra |
| Mọi request có token đều 401 | `JWT_SIGNATURE`, `JWT_ISSUER`, `JWT_AUDIENCE` không khớp giữa User, Gateway, Notification |
| 403 "forbidden identity header" | Client tự gửi header `x-user-*`. Bỏ đi, Gateway tự gắn |
| Trình duyệt báo lỗi CORS | Thêm URL frontend vào `Cors__AllowedOrigins__0` của Gateway |
| 429 khi đăng nhập hoặc gửi OTP | Đã chạm rate limit. Chờ hết thời gian trong `Retry-After` |
| Sửa code nhưng chạy vẫn như cũ | Gateway đang trỏ tới service trên Render. Đổi `*_SERVICE_URL` trong `Gateway/.env` sang `http://<tên>-service:<port>` rồi chạy lại Gateway |
| Không nhận được email OTP | Kiểm tra `EMAIL_PROVIDER` và key tương ứng trong `NotificationService/.env`; xem log `nexus-notification-service` |
| Request đầu tiên trên Render mất cả phút | Instance Free đang ngủ. Chờ, hoặc dùng gói trả phí |
| Cổng đã bị dùng | Đổi `<SERVICE>_PORT` trong `.env` của service đó |
| Sửa `.env` không có tác dụng | Chạy lại `docker compose up -d` để tạo lại container |
