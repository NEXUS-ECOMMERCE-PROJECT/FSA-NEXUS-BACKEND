# Báo Cáo Bàn Giao Kỹ Thuật: Tích Hợp Luồng Thông Báo Đơn Hàng (Commerce -> Notification)

Tài liệu bàn giao kết quả tích hợp giữa CommerceService và NotificationService cho toàn bộ các sự kiện trong vòng đời đơn hàng.

---

## 1. Tóm Tắt Kết Quả Triển Khai

CommerceService đã hoàn tất tích hợp 100% các sự kiện vòng đời đơn hàng sang NotificationService qua mô hình Transactional Outbox:
- Bản ghi sự kiện được lưu trữ nguyên tử cùng transaction database với thay đổi nghiệp vụ đơn hàng.
- Tiến trình nền tự động quét và gửi qua HTTP REST S2S tới NotificationService.
- Toàn bộ 7 luồng sự kiện cam kết đúng JSON schema, headers xác thực liên dịch vụ, định dạng thời gian chuẩn UTC ISO 8601 và cơ chế chống gửi trùng qua `sourceEventId`.

---

## 2. Thông Số Giao Tiếp & Giao Thức Liên Dịch Vụ

- **Base URL:** `http://notification-service:8007` (hoặc cấu hình qua biến môi trường `NOTIFICATION_SERVICE_URL`).
- **Headers bắt buộc:**
  ```http
  Content-Type: application/json
  x-user-id: 00000000-0000-0000-0000-0000000000c3
  x-user-roles: service
  X-Caller-Service: commerce-service
  ```
- **Cơ chế Idempotency:**
  Mọi sự kiện gửi sang đều mang trường `sourceEventId` duy nhất và xác định (deterministic UUID). Khi NotificationService nhận lại cùng một `sourceEventId`, hệ thống cam kết trả về `200 OK` với thông báo cũ và không gửi lặp thông báo tới người dùng.
- **Định dạng thời gian:** 100% timestamp ở chuẩn UTC ISO 8601 (`"yyyy-MM-ddTHH:mm:ssZ"`).
- **Cơ chế Retry:** Áp dụng Exponential Backoff (15s $\rightarrow$ 30s $\rightarrow$ 1m ... tối đa 15m) khi gặp lỗi tạm thời (408, 429, 5xx) với thời gian chờ tối đa 24 giờ.

```mermaid
sequenceDiagram
    autonumber
    participant Order as Nghiệp vụ Đơn hàng
    participant Outbox as Bảng Hàng đợi Outbox
    participant Worker as Tiến trình Quét Outbox
    participant Noti as NotificationService (Port 8007)
    participant Client as Người dùng (In-App / Push)

    Order->>Outbox: Lưu bản ghi Outbox cùng Transaction DB
    Worker->>Outbox: Quét các mục Pending / AwaitingData
    Worker->>Noti: POST /api/v1/notifications/{kind}
    Noti->>Client: Tạo thông báo In-App + FCM Push
    Noti-->>Worker: 200 OK (id, status)
    Worker->>Outbox: Đánh dấu hoàn tất (Status = Sent)
```

---

## 3. Danh Mục Sự Kiện Đã Hoàn Tất Tích Hợp

| STT | Luồng sự kiện | Endpoint tiếp nhận | Outcome / Trạng thái | Đối tượng nhận |
| :---: | :--- | :--- | :---: | :---: |
| 1 | Người bán từ chối đơn hàng | `POST /api/v1/notifications/order-decisions` | `outcome: "Rejected"`, `orderStatus: "Cancelled"` | Buyer & Seller |
| 2 | Quá hạn 24h shop không duyệt đơn | `POST /api/v1/notifications/order-decisions` | `outcome: "AcceptanceTimedOut"`, `orderStatus: "Cancelled"` | Buyer & Seller |
| 3 | Hết hạn thanh toán đơn hàng | `POST /api/v1/notifications/order-payment-timeouts` | `orderStatus: "Cancelled"` | Buyer |
| 4 | Người mua tự hủy đơn trước khi duyệt | `POST /api/v1/notifications/order-buyer-cancellations` | `orderStatus: "Cancelled"` | Buyer & Seller |
| 5 | Giao vận chuyển phát GHN | `POST /api/v1/notifications/shipment-events` | 9 trạng thái chuẩn PascalCase | Buyer & Seller |
| 6 | Hoàn tiền đơn hàng thành công | `POST /api/v1/notifications/order-refunds` | `currency: "VND"`, `refundAmount` | Buyer & Seller |
| 7a | Hoàn tất đơn hàng | `POST /api/v1/notifications/order-completions` | `orderStatus: "Completed"`, `shipmentStatus: "Delivered"` | Buyer & Seller |
| 7b | Quyết toán tiền về ví người bán | `POST /api/v1/notifications/order-settlements` | `netCreditAmount`, `currency: "VND"` | Seller |

---

## 4. Chi Tiết Payload Từng Luồng Sự Kiện

### 4.1. Seller Từ Chối Đơn Hàng (`order-decisions` - `Rejected`)
- **Điểm phát sinh:** Người bán gọi từ chối đơn hàng con.
- **Endpoint:** `POST /api/v1/notifications/order-decisions`
- **Payload mẫu:**
  ```json
  {
    "sourceEventId": "b182cb03-5182-5d45-901b-c12140bbbfd1",
    "orderId": "6c457fa9-0f46-49eb-8367-937cbfd27c95",
    "shopId": "33333333-3333-3333-3333-333333333333",
    "buyerUserId": "44444444-4444-4444-4444-444444444444",
    "sellerUserId": "55555555-5555-5555-5555-555555555555",
    "orderKind": "Regular",
    "outcome": "Rejected",
    "orderStatus": "Cancelled",
    "orderNo": "SO-123456",
    "reason": "Hết hàng tại kho phân phối",
    "paidAt": "2026-11-29T10:00:00Z",
    "sellerAcceptStartedAt": "2026-11-29T10:00:00Z",
    "sellerAcceptDeadline": "2026-11-30T10:00:00Z",
    "decidedAt": "2026-11-29T11:00:00Z"
  }
  ```

### 4.2. Quá Hạn 24h Người Bán Không Xác Nhận (`order-decisions` - `AcceptanceTimedOut`)
- **Điểm phát sinh:** Tiến trình nền quét các đơn hàng đã thanh toán quá hạn 24 giờ mà người bán chưa xác nhận.
- **Endpoint:** `POST /api/v1/notifications/order-decisions`
- **Payload mẫu:**
  ```json
  {
    "sourceEventId": "9c12a7bf-6453-5fa9-b88d-7128e0adcf0a",
    "orderId": "6c457fa9-0f46-49eb-8367-937cbfd27c95",
    "shopId": "33333333-3333-3333-3333-333333333333",
    "buyerUserId": "44444444-4444-4444-4444-444444444444",
    "sellerUserId": "55555555-5555-5555-5555-555555555555",
    "orderKind": "Regular",
    "outcome": "AcceptanceTimedOut",
    "orderStatus": "Cancelled",
    "orderNo": "SO-123456",
    "reason": "Người bán không xác nhận đơn trong vòng 24 giờ quy định.",
    "paidAt": "2026-11-28T10:00:00Z",
    "sellerAcceptStartedAt": "2026-11-28T10:00:00Z",
    "sellerAcceptDeadline": "2026-11-29T10:00:00Z",
    "decidedAt": "2026-11-29T10:01:00Z"
  }
  ```

### 4.3. Hết Hạn Thanh Toán Đơn Hàng (`order-payment-timeouts`)
- **Điểm phát sinh:** Đơn hàng ở trạng thái chờ thanh toán quá hạn (5 phút).
- **Endpoint:** `POST /api/v1/notifications/order-payment-timeouts`
- **Payload mẫu:**
  ```json
  {
    "sourceEventId": "7dfb6381-8b01-5262-b43e-f63bbd186c32",
    "orderId": "a901844b-6101-49b8-b4b3-2947230bcf84",
    "buyerUserId": "44444444-4444-4444-4444-444444444444",
    "orderKind": "Regular",
    "orderNo": "ORD-A901844B",
    "orderStatus": "Cancelled",
    "paymentDeadline": "2026-11-29T10:05:00Z",
    "orderCreatedAt": "2026-11-29T10:00:00Z",
    "cancelledAt": "2026-11-29T10:05:30Z"
  }
  ```

### 4.4. Người Mua Tự Hủy Đơn Trước Khi Duyệt (`order-buyer-cancellations`)
- **Điểm phát sinh:** Người mua bấm hủy đơn khi người bán chưa xác nhận.
- **Endpoint:** `POST /api/v1/notifications/order-buyer-cancellations`
- **Payload mẫu:**
  ```json
  {
    "sourceEventId": "34f19b8a-2c81-591b-a91b-6893cbdf8261",
    "orderId": "6c457fa9-0f46-49eb-8367-937cbfd27c95",
    "shopId": "33333333-3333-3333-3333-333333333333",
    "buyerUserId": "44444444-4444-4444-4444-444444444444",
    "sellerUserId": "55555555-5555-5555-5555-555555555555",
    "orderKind": "Regular",
    "orderNo": "SO-123456",
    "orderStatus": "Cancelled",
    "reason": "Người mua đổi ý không muốn mua nữa",
    "paidAt": "2026-11-29T10:00:00Z",
    "cancelledAt": "2026-11-29T10:15:00Z"
  }
  ```

### 4.5. Sự Kiện Giao Vận Chuyển Phát GHN (`shipment-events`)
- **Điểm phát sinh:** Tiếp nhận Webhook cập nhật tiến độ bưu tá từ GHN / Fulfillment.
- **Endpoint:** `POST /api/v1/notifications/shipment-events`
- **Danh sách 9 trạng thái chuẩn:** `Created`, `PickedUp`, `InTransit`, `OutForDelivery`, `Delivered`, `DeliveryFailed`, `Returning`, `Returned`, `Cancelled`.
- **Payload mẫu:**
  ```json
  {
    "sourceEventId": "5a278d91-628f-5192-80ba-742918bcde01",
    "shipmentId": "6c457fa9-0f46-49eb-8367-937cbfd27c95",
    "orderId": "6c457fa9-0f46-49eb-8367-937cbfd27c95",
    "shopId": "33333333-3333-3333-3333-333333333333",
    "buyerUserId": "44444444-4444-4444-4444-444444444444",
    "sellerUserId": "55555555-5555-5555-5555-555555555555",
    "orderKind": "Regular",
    "orderNo": "SO-123456",
    "carrier": "GHN",
    "trackingCode": "GHN123456789VN",
    "sourceVersion": 1,
    "status": "InTransit",
    "paidAt": "2026-11-29T10:00:00Z",
    "sellerAcceptedAt": "2026-11-29T10:30:00Z",
    "shipmentCreatedAt": "2026-11-29T10:30:00Z",
    "occurredAt": "2026-11-29T14:00:00Z",
    "reason": null
  }
  ```

### 4.6. Hoàn Tiền Đơn Hàng Thành Công (`order-refunds`)
- **Điểm phát sinh:** Khi số tiền hoàn đơn được ví ghi nhận thành công.
- **Endpoint:** `POST /api/v1/notifications/order-refunds`
- **Payload mẫu:**
  ```json
  {
    "sourceEventId": "f7842c90-410a-5872-91bf-a810cdba9274",
    "orderId": "6c457fa9-0f46-49eb-8367-937cbfd27c95",
    "shopId": "33333333-3333-3333-3333-333333333333",
    "buyerUserId": "44444444-4444-4444-4444-444444444444",
    "sellerUserId": "55555555-5555-5555-5555-555555555555",
    "orderKind": "Regular",
    "orderNo": "SO-123456",
    "refundAmount": 250000.00,
    "currency": "VND",
    "refundReason": "Shop hết hàng và hủy đơn hàng",
    "refundedAt": "2026-11-29T12:00:00Z"
  }
  ```

### 4.7. Đơn Hàng Hoàn Tất & Quyết Toán Ví Người Bán
- **Điểm phát sinh:** Người mua xác nhận đã nhận hàng hoặc hệ thống tự động hoàn tất sau 3 ngày giao hàng thành công.
- **Sự kiện 1 - Hoàn tất đơn hàng (`order-completions`):**
  `POST /api/v1/notifications/order-completions`
  ```json
  {
    "sourceEventId": "e1903ba2-7104-5892-b481-9874cbdf9182",
    "orderId": "6c457fa9-0f46-49eb-8367-937cbfd27c95",
    "shopId": "33333333-3333-3333-3333-333333333333",
    "shipmentId": "6c457fa9-0f46-49eb-8367-937cbfd27c95",
    "buyerUserId": "44444444-4444-4444-4444-444444444444",
    "sellerUserId": "55555555-5555-5555-5555-555555555555",
    "orderKind": "Regular",
    "orderNo": "SO-123456",
    "orderStatus": "Completed",
    "shipmentStatus": "Delivered",
    "paidAt": "2026-11-29T10:00:00Z",
    "deliveredAt": "2026-11-29T15:00:00Z",
    "completedAt": "2026-11-29T16:00:00Z"
  }
  ```
- **Sự kiện 2 - Quyết toán tiền về ví người bán (`order-settlements`):**
  `POST /api/v1/notifications/order-settlements`
  ```json
  {
    "sourceEventId": "d98124ca-1903-5712-a892-8172cdae8194",
    "orderId": "6c457fa9-0f46-49eb-8367-937cbfd27c95",
    "shopId": "33333333-3333-3333-3333-333333333333",
    "sellerUserId": "55555555-5555-5555-5555-555555555555",
    "orderKind": "Regular",
    "orderNo": "SO-123456",
    "netCreditAmount": 237500.00,
    "currency": "VND",
    "settledAt": "2026-11-29T16:05:00Z"
  }
  ```

---

## 5. Kết Quả Kiểm Chứng Hệ Thống

1. **Biên dịch hệ thống:** `dotnet build Commerce.sln -c Release` đạt chuẩn 0 lỗi và 0 cảnh báo.
2. **Kiểm thử tự động:** Toàn bộ 743 unit tests đạt tỷ lệ pass 100%.
3. **Kiểm tra tương thích Worker:** Bộ test giả lập S2S đã xác minh việc chuyển phát thành công cả 7 loại Kind tới NotificationService với đúng định dạng và headers quy định.

CommerceService sẵn sàng cho việc phối hợp kiểm thử liên thông (E2E Integration Testing) trên môi trường phát triển chung.
