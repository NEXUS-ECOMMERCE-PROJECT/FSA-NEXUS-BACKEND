# Phase 1: Data Model & State Transitions

**Feature**: Order Notification Outbox Lifecycle Integration  
**Directory**: `specs/040-order-notification-outbox-lifecycle`  
**Date**: 2026-11-29  

---

## 1. Domain Entities & Database Mapping

### Entity: `NotificationOutboxItem`
Bảng lưu trữ hàng đợi Transactional Outbox trong database `commerce_db`:

| Thuộc tính | Kiểu dữ liệu | Nullable | Ràng buộc | Mô tả |
| :--- | :--- | :---: | :--- | :--- |
| `Id` | `Guid` | Không | Primary Key | Định danh duy nhất của bản ghi outbox. |
| `EventId` | `Guid` | Không | Unique Index (`IX_...`) | Khóa Idempotency (`sourceEventId`) gửi sang Notification. |
| `Kind` | `string` | Không | MaxLength(60) | Endpoint tương ứng tại NotificationService. |
| `SubOrderId` | `Guid` | Không | Index | ID đơn con liên quan (hoặc master order id nếu là order timeout). |
| `SellerUserId` | `Guid` | Không | - | ID tài khoản người bán (`Guid.Empty` nếu là sự kiện gửi buyer). |
| `PayloadJson` | `string?` | Có | Text | Chuỗi JSON payload đã đóng băng sẵn, sẵn sàng gửi qua HTTP. |
| `Status` | `NotificationOutboxStatus` | Không | Index | `Pending`, `AwaitingData`, `Sent`, `NeedsAttention`. |
| `AttemptCount` | `int` | Không | Default: 0 | Số lần đã thử gửi qua HTTP. |
| `NextRetryAt` | `DateTimeOffset` | Không | Index | Mốc thời gian thử gửi lại tiếp theo. |
| `LockedUntil` | `DateTimeOffset?` | Có | - | Mốc thời gian khóa lease atomic khi worker đang xử lý. |
| `LastError` | `string?` | Có | MaxLength(500) | Ghi nhận thông điệp lỗi gần nhất nếu request thất bại. |
| `SentAt` | `DateTimeOffset?` | Có | - | Thời điểm gửi thành công (`200 OK`). |
| `GiveUpAt` | `DateTimeOffset` | Không | Default: +24h | Hạn chót từ bỏ retry, chuyển sang `NeedsAttention`. |

---

## 2. Notification Payload Models (DTOs)

### 2.1. `order-decisions` (Rejected & AcceptanceTimedOut)
```json
{
  "sourceEventId": "uuid",
  "orderId": "uuid",
  "shopId": "uuid",
  "buyerUserId": "uuid",
  "sellerUserId": "uuid",
  "orderKind": "Regular",
  "outcome": "Rejected | AcceptanceTimedOut",
  "orderStatus": "Cancelled",
  "orderNo": "string",
  "reason": "string (1-500 chars)",
  "paidAt": "ISO8601 UTC string",
  "sellerAcceptStartedAt": "ISO8601 UTC string",
  "sellerAcceptDeadline": "ISO8601 UTC string",
  "decidedAt": "ISO8601 UTC string"
}
```

### 2.2. `order-payment-timeouts`
```json
{
  "sourceEventId": "uuid",
  "orderId": "uuid",
  "buyerUserId": "uuid",
  "orderKind": "Regular",
  "orderNo": "string",
  "orderStatus": "Cancelled",
  "paymentDeadline": "ISO8601 UTC string",
  "orderCreatedAt": "ISO8601 UTC string",
  "cancelledAt": "ISO8601 UTC string"
}
```

### 2.3. `order-buyer-cancellations`
```json
{
  "sourceEventId": "uuid",
  "orderId": "uuid",
  "shopId": "uuid",
  "buyerUserId": "uuid",
  "sellerUserId": "uuid",
  "orderKind": "Regular",
  "orderNo": "string",
  "orderStatus": "Cancelled",
  "reason": "string (1-500 chars)",
  "paidAt": "ISO8601 UTC string",
  "cancelledAt": "ISO8601 UTC string"
}
```

### 2.4. `shipment-events`
```json
{
  "sourceEventId": "uuid",
  "shipmentId": "uuid",
  "orderId": "uuid",
  "shopId": "uuid",
  "buyerUserId": "uuid",
  "sellerUserId": "uuid",
  "orderKind": "Regular",
  "orderNo": "string",
  "carrier": "GHN",
  "trackingCode": "string",
  "sourceVersion": 1,
  "status": "Created | PickedUp | InTransit | OutForDelivery | Delivered | DeliveryFailed | Returning | Returned | Cancelled",
  "paidAt": "ISO8601 UTC string",
  "sellerAcceptedAt": "ISO8601 UTC string",
  "shipmentCreatedAt": "ISO8601 UTC string",
  "occurredAt": "ISO8601 UTC string",
  "reason": "string? (mandatory if DeliveryFailed/Returning/Returned/Cancelled)"
}
```

### 2.5. `order-refunds`
```json
{
  "sourceEventId": "uuid",
  "orderId": "uuid",
  "shopId": "uuid",
  "buyerUserId": "uuid",
  "sellerUserId": "uuid",
  "orderKind": "Regular",
  "orderNo": "string",
  "refundAmount": 250000.00,
  "currency": "VND",
  "refundReason": "string (1-500 chars)",
  "refundedAt": "ISO8601 UTC string"
}
```

### 2.6. `order-completions`
```json
{
  "sourceEventId": "uuid",
  "orderId": "uuid",
  "shopId": "uuid",
  "shipmentId": "uuid?",
  "buyerUserId": "uuid",
  "sellerUserId": "uuid",
  "orderKind": "Regular",
  "orderNo": "string",
  "orderStatus": "Completed",
  "shipmentStatus": "Delivered",
  "paidAt": "ISO8601 UTC string",
  "deliveredAt": "ISO8601 UTC string",
  "completedAt": "ISO8601 UTC string"
}
```

### 2.7. `order-settlements`
```json
{
  "sourceEventId": "uuid",
  "orderId": "uuid",
  "shopId": "uuid",
  "sellerUserId": "uuid",
  "orderKind": "Regular",
  "orderNo": "string",
  "netCreditAmount": 237500.00,
  "currency": "VND",
  "settledAt": "ISO8601 UTC string"
}
```

---

## 3. Outbox Lifecycle & State Machine

```mermaid
stateDiagram-v2
    [*] --> AwaitingData: ShopId is null (Resolve needed)
    [*] --> Pending: ShopId is known (Payload frozen)
    
    AwaitingData --> Pending: ShopId resolved via IUserClient
    AwaitingData --> NeedsAttention: Shop lookup permanently failed
    
    Pending --> Claimed: Worker takes lease (LockedUntil)
    Claimed --> Sent: HTTP 200/201 Accepted
    Claimed --> Pending: HTTP 408/429/5xx (Retry with backoff)
    Claimed --> NeedsAttention: HTTP 4xx or GiveUpAt expired (24h)
    
    Sent --> [*]
    NeedsAttention --> [*]
```
