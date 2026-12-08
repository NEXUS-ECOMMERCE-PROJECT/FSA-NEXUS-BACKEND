# Implementation Plan: Order Notification Outbox Lifecycle Integration

**Branch**: `040-order-notification-outbox-lifecycle` | **Date**: 2026-11-29 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/040-order-notification-outbox-lifecycle/spec.md`

---

## 1. Summary

Triển khai tích hợp toàn diện 7 luồng sự kiện vòng đời đơn hàng từ `CommerceService` sang `NotificationService` (Port `8007`) theo mô hình Transactional Outbox. Mọi sự kiện phát sinh (Seller từ chối, quá hạn duyệt 24h, hết hạn thanh toán, buyer tự hủy, cập nhật vận chuyển GHN, hoàn tiền ví, hoàn tất đơn & quyết toán ví) đều được đóng gói thành `NotificationOutboxItem` và lưu trữ nguyên tử cùng transaction database trong `commerce_db`. `NotificationOutboxWorker` chịu trách nhiệm quét nền, gửi HTTP POST REST S2S kèm đầy đủ service headers, định dạng timestamp UTC ISO 8601 và cơ chế Exponential Backoff retry.

---

## 2. Technical Context

**Language/Version**: C# 12 / .NET 8.0  
**Primary Dependencies**: ASP.NET Core 8.0, Microsoft.EntityFrameworkCore 8.0, System.Text.Json  
**Storage**: PostgreSQL (`commerce_db:5435`), Bảng `NotificationOutbox`  
**Testing**: xUnit, FluentAssertions, Moq, TestCommerceDbContext (InMemory / Npgsql)  
**Target Platform**: Docker Linux (Port `8003`), Local Dev (Port `5105`/`7035`)  
**Project Type**: RESTful Web API Microservice  
**Performance Goals**: Enqueue outbox overhead < 5ms trong transaction; Worker dispatch latency < 5s  
**Constraints**: 100% Inward-Only, không dùng message broker (RabbitMQ/MassTransit), không dùng Repository pattern ngoài EF Core, 0 compiler warnings under `Release`  
**Scale/Scope**: ~8 file mới (7 notification notice helpers + test suite), ~4 file sửa đổi (`OrderService.cs`, `PaymentTimeoutWorker.cs`, `RefundOutcome.cs`, `NotificationOutboxWorker.cs`)  

---

## 3. Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Requirement | Compliance Status | Notes |
| :--- | :--- | :---: | :--- |
| **I. Clean Architecture & Direct EF Core** | No Repository pattern; DTOs in Application; direct `ICommerceDbContext` | ✅ PASS | Các helper notices thao tác trực tiếp với `ICommerceDbContext.NotificationOutbox`. Không tạo `INotificationRepository`. |
| **II. Synchronous REST Orchestration** | No RabbitMQ, MassTransit, Saga, Outbox tables | ✅ PASS | Giao tiếp liên dịch vụ qua HTTP REST S2S trực tiếp (`IHttpClientFactory`). Bảng `NotificationOutbox` là cơ chế dispatch cục bộ qua HTTP worker đã được phê duyệt trong migration `20261117100000_AddNotificationOutbox`. |
| **III. Immutable Infrastructure & Ports** | Container port 8003, DB 5435, Notification 8007 | ✅ PASS | Tất cả các cổng và cấu hình bất biến được giữ nguyên 100%. |
| **IV. Standardized System-Wide Errors** | 100% English sentence case, SCREAMING_SNAKE_CASE | ✅ PASS | Toàn bộ error logging và exception xử lý theo đúng quy chuẩn. |
| **V. Inward-Only Repository Boundary** | No external repository links | ✅ PASS | 100% tài nguyên và đường dẫn tự cung tự cấp bên trong `CommerceService`. |

**Gate Evaluation**: PASS (0 violations).

---

## 4. Project Structure

### Documentation (this feature)

```text
specs/040-order-notification-outbox-lifecycle/
├── spec.md                      # Feature specification
├── plan.md                      # This implementation plan
├── research.md                  # Phase 0 research & architectural decisions
├── data-model.md                # Phase 1 data models & state machine
├── quickstart.md                # Phase 1 end-to-end validation scenarios
├── checklists/
│   └── requirements.md          # Requirements quality checklist
└── contracts/
    ├── order-decisions.json             # Schema for order-decisions (Rejected / AcceptanceTimedOut)
    ├── order-payment-timeouts.json      # Schema for order-payment-timeouts
    ├── order-buyer-cancellations.json   # Schema for order-buyer-cancellations
    ├── shipment-events.json             # Schema for shipment-events
    ├── order-refunds.json               # Schema for order-refunds
    ├── order-completions.json           # Schema for order-completions
    └── order-settlements.json           # Schema for order-settlements
```

### Source Code Touches

```text
Commerce.Application/
└── Services/
    └── Order/
        ├── OrderService.cs              # Enqueue calls for reject, cancel, delivery status, complete
        └── NotificationNotices/         # Dedicated notification outbox enqueuing helpers
            ├── OrderDecisionNotices.cs
            ├── OrderPaymentTimeoutNotices.cs
            ├── OrderBuyerCancellationNotices.cs
            ├── ShipmentEventNotices.cs
            ├── OrderRefundNotices.cs
            ├── OrderCompletionNotices.cs
            └── OrderSettlementNotices.cs

Commerce.Api/
└── Workers/
    ├── NotificationOutboxWorker.cs      # Map 7 kinds, serialize ISO 8601 UTC, CompleteAsync dispatch
    └── PaymentTimeoutWorker.cs          # Sweep regular sub-orders 24h timeout, sweep payment timeout & auto-complete notices

tests/Commerce.UnitTests/
└── Application/
    ├── OrderNotificationLifecycleTests.cs  # Unit tests verifying enqueue for all 7 event flows
    └── NotificationOutboxWorkerTests.cs    # Parity tests verifying HTTP dispatch for all 7 kinds
```

---

## 5. Implementation Steps & Blast Radius

### Step 1: Tạo các Helper Enqueue trong `Commerce.Application`
Tạo thư mục `Commerce.Application/Services/Order/NotificationNotices/` gồm 7 helper classes kế thừa mẫu thiết kế của `OrderPaidNotices.cs`:
1. `OrderDecisionNotices`:
   - Hàm `EnqueueRejected(db, settings, subOrder, reason)`
   - Hàm `EnqueueAcceptanceTimedOut(db, settings, subOrder)`
2. `OrderPaymentTimeoutNotices`:
   - Hàm `Enqueue(db, settings, order)`
3. `OrderBuyerCancellationNotices`:
   - Hàm `Enqueue(db, settings, subOrder, reason)`
4. `ShipmentEventNotices`:
   - Hàm `Enqueue(db, settings, subOrder, status, reason, sourceVersion)`
5. `OrderRefundNotices`:
   - Hàm `Enqueue(db, settings, subOrder, refund)`
6. `OrderCompletionNotices`:
   - Hàm `Enqueue(db, settings, subOrder)`
7. `OrderSettlementNotices`:
   - Hàm `Enqueue(db, settings, subOrder, settledAmount)`

Mỗi helper tự động sinh `sourceEventId` xác định (deterministic UUID), kiểm tra trùng lặp `NotificationOutbox.Local`, và nếu đã có `ShopId` thì serialize ngay thành `NotificationOutboxStatus.Pending`.

### Step 2: Cập nhật `NotificationOutboxWorker.cs`
1. Đảm bảo hàm `SendAsync` gửi đúng endpoint `/api/v1/notifications/{item.Kind}`.
2. Mở rộng `CompleteAsync` xử lý fallback khi bản ghi ở trạng thái `AwaitingData` cho các `item.Kind` khác nhau (tra cứu `ShopId` qua `IUserClient` nếu còn thiếu).
3. Đảm bảo `JsonSerializerOptions` định dạng timestamp UTC ISO 8601 (`"yyyy-MM-ddTHH:mm:ssZ"`).

### Step 3: Tích hợp Enqueue vào `OrderService.cs`
1. Trong `ExecuteSellerRejectSubOrderAsync`: Gọi `OrderDecisionNotices.EnqueueRejected(...)`.
2. Trong `CancelSubOrderAsync`: Gọi `OrderBuyerCancellationNotices.Enqueue(...)`.
3. Trong `UpdateSubOrderDeliveryStatusAsync`: Gọi `ShipmentEventNotices.Enqueue(...)`.
4. Trong `BuyerConfirmSubOrderReceiptAsync`: Gọi `OrderCompletionNotices.Enqueue(...)` và `OrderSettlementNotices.Enqueue(...)`.

### Step 4: Tích hợp vào `PaymentTimeoutWorker.cs`
1. Bổ sung chu kỳ quét 24h `SellerRespondDeadlineAt` cho regular `SubOrders`:
   - Khi hết hạn: Hủy đơn, hoàn tiền, nhả kho, gọi `OrderDecisionNotices.EnqueueAcceptanceTimedOut(...)`.
2. Trong bước quét đơn hết hạn thanh toán (`expiredOrders`): Gọi `OrderPaymentTimeoutNotices.Enqueue(...)`.
3. Trong bước tự động hoàn tất đơn sau 3 ngày giao hàng: Gọi `OrderCompletionNotices.Enqueue(...)` và `OrderSettlementNotices.Enqueue(...)`.

### Step 5: Tích hợp vào `RefundOutcome.cs`
1. Khi hoàn tiền ví cho sub-order thành công (`RefundStatus.Completed`): Gọi `OrderRefundNotices.Enqueue(...)`.

### Step 6: Kiểm chứng & Viết Unit Tests
1. Tạo `OrderNotificationLifecycleTests.cs` kiểm tra việc lưu đúng bản ghi outbox, đúng payload và idempotency key cho cả 7 use cases.
2. Bổ sung test trong `NotificationOutboxWorkerTests.cs` xác nhận việc gửi HTTP POST tới NotificationService cho từng loại `Kind`.
3. Chạy `dotnet test` và `dotnet build` đạt 100% pass với 0 warnings/errors.

---

## 6. Verification Checklist

- [ ] `dotnet build Commerce.sln -c Release` biên dịch với 0 lỗi, 0 cảnh báo.
- [ ] Toàn bộ unit tests chạy pass 100%: `dotnet test Commerce.sln -c Release`.
- [ ] 7 contract schema JSON trong `contracts/` khớp 100% với tài liệu bàn giao từ NotificationService.
- [ ] Idempotency key `sourceEventId` được sinh xác định, không gây duplicate notification khi gọi lại.
- [ ] Không có liên kết nào trỏ ra ngoài phạm vi `CommerceService` (100% Inward-Only).
