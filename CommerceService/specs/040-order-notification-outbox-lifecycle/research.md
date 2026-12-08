# Phase 0: Research & Technical Architecture Decisions

**Feature**: Order Notification Outbox Lifecycle Integration  
**Directory**: `specs/040-order-notification-outbox-lifecycle`  
**Date**: 2026-11-29  

---

## 1. Context & Architectural Overview

`CommerceService` phát sinh các sự kiện trạng thái trong suốt vòng đời đơn hàng (từ chối, hủy, giao vận, hoàn tiền, hoàn tất, quyết toán). Các sự kiện này cần được gửi sang `NotificationService` (Port `8007`) để bắn thông báo In-App và FCM Push cho Buyer & Seller.

Để đảm bảo tính tin cậy tuyệt đối, hệ thống sử dụng bảng `NotificationOutbox` trong PostgreSQL `commerce_db` và `NotificationOutboxWorker` chạy nền để gửi HTTP REST S2S.

---

## 2. Research & Key Architectural Decisions

### Decision 1: Chiến lược Freeze Payload — Immediate Pending vs AwaitingData
- **Bối cảnh**: Hiện tại `OrderPaidNotices` lưu bản ghi ở trạng thái `AwaitingData` để `NotificationOutboxWorker` gọi `IUserClient.GetSellerShopAsync` lấy `ShopId`. Với 7 luồng sự kiện mới, phần lớn diễn ra sau khi đơn đã thanh toán hoặc khi đơn đã có `ShopId` trong database.
- **Quyết định**:
  1. Khi `subOrder.ShopId.HasValue`: Serialize payload JSON ngay tại thời điểm enqueue, lưu vào `PayloadJson` và đánh dấu `Status = NotificationOutboxStatus.Pending`. Worker chỉ việc đọc và gửi ngay (`SendAsync`), không cần truy vấn DB hay gọi service phụ.
  2. Khi `subOrder.ShopId == null` (chưa được resolve): Đánh dấu `Status = NotificationOutboxStatus.AwaitingData` để worker tra cứu và hoàn thiện payload qua `CompleteAsync`.
  3. Với `order-payment-timeouts`: Không cần `ShopId`, serialize trực tiếp thành `Pending`.
- **Lý do chọn**: Giảm tải truy vấn cho worker, tối ưu thời gian gửi thông báo từ ~500ms xuống còn <50ms sau khi sự kiện phát sinh.
- **Phương án bị bác bỏ**: Bắt buộc worker luôn luôn query lại DB và UserService trước khi gửi (bác bỏ vì gây nghẽn worker khi có đợt gửi số lượng lớn).

---

### Decision 2: Sinh Idempotency Key (`sourceEventId`) xác định (Deterministic UUID)
- **Bối cảnh**: NotificationService yêu cầu trường `sourceEventId` duy nhất cho mỗi sự kiện để chống gửi trùng lặp. Nếu gửi lại cùng `sourceEventId`, NotificationService trả về `200 OK` với thông báo cũ.
- **Quyết định**: Sinh `sourceEventId` bằng hàm băm MD5/UUIDv5 xác định dựa trên tuple ngữ cảnh:
  ```csharp
  public static Guid GenerateEventId(string eventKind, Guid entityId, string stateOrAction, int version = 0)
  {
      var raw = $"{eventKind}:{entityId:N}:{stateOrAction}:{version}";
      return new Guid(MD5.HashData(Encoding.UTF8.GetBytes(raw)));
  }
  ```
- **Lý do chọn**: 
  - Đảm bảo tính Idempotent 2 tầng: tầng 1 tại CommerceService qua Unique Index `IX_NotificationOutbox_EventId` (bảo vệ DB không bị duplicate row), tầng 2 tại NotificationService.
  - An toàn khi retry hoặc khi nhiều luồng cùng gọi một use-case.
- **Phương án bị bác bỏ**: Dùng `Guid.NewGuid()` ngẫu nhiên (bác bỏ vì nếu 1 hành động bị retry hoặc duplicate call thì 2 Guid khác nhau sẽ tạo 2 notification trùng cho người dùng).

---

### Decision 3: Tương thích Schema Database với Sự kiện cấp Master Order
- **Bối cảnh**: Bảng `NotificationOutbox` có 2 cột ràng buộc `NOT NULL (uuid)`: `"SubOrderId"` và `"SellerUserId"`. Tuy nhiên, sự kiện **3.3 (`order-payment-timeouts`)** xảy ra ở cấp Master Order gửi cho Buyer, chưa phân định cho 1 seller cụ thể.
- **Quyết định**: 
  - Lưu `SubOrderId = order.Id` (hoặc sub-order đầu tiên nếu có).
  - Lưu `SellerUserId = Guid.Empty`.
  - Không cần sửa đổi schema PostgreSQL hay tạo migration mới vì `Guid.Empty` là một UUID hợp lệ trong PostgreSQL.
- **Lý do chọn**: Giữ tính ổn định của schema hiện tại, không gây downtime hoặc rủi ro migration trên database production.

---

### Decision 4: Quét Quá Hạn Duyệt Đơn 24h cho Đơn Thường (Regular SubOrders)
- **Bối cảnh**: Tài liệu yêu cầu luồng 3.2 (`AcceptanceTimedOut`) khi seller không duyệt đơn sau 24h kể từ khi thanh toán. Hiện tại `PaymentTimeoutWorker.cs` mới chỉ quét cho `AuctionOrders`.
- **Quyết định**: Bổ sung một bước quét định kỳ trong `PaymentTimeoutWorker.ProcessExpiredOrdersAsync` dành cho regular `SubOrders`:
  1. Điều kiện quét: `Status == SubOrderStatus.Paid && SellerRespondDeadlineAt.HasValue && SellerRespondDeadlineAt < now`.
  2. Thực hiện: Hủy đơn (`Cancelled`), hoàn tiền ví người mua qua `_walletClient.RefundSubOrderPaymentAsync`, nhả tồn kho qua `_fulfillmentClient.ReleaseSubOrderStockAsync`, phạt điểm uy tín seller nếu áp dụng.
  3. Enqueue sự kiện `order-decisions` với `outcome = "AcceptanceTimedOut"`.
- **Lý do chọn**: `PaymentTimeoutWorker` đã chạy định kỳ 1 phút một lần, có đầy đủ các client phụ thuộc (`_walletClient`, `_fulfillmentClient`, `_userClient`), phù hợp nhất để gom toàn bộ logic timeout đơn hàng.

---

### Decision 5: Cấu trúc Helper Enqueue tập trung (Co-located Notices)
- **Bối cảnh**: Hiện tại codebase có file `OrderPaidNotices.cs` nằm tại `Commerce.Application/Services/Order/`.
- **Quyết định**: Tạo thư mục `Commerce.Application/Services/Order/NotificationNotices/` chứa 7 helper classes chuyên trách:
  - `OrderDecisionNotices.cs`
  - `OrderPaymentTimeoutNotices.cs`
  - `OrderBuyerCancellationNotices.cs`
  - `ShipmentEventNotices.cs`
  - `OrderRefundNotices.cs`
  - `OrderCompletionNotices.cs`
  - `OrderSettlementNotices.cs`
- **Lý do chọn**: Tuân thủ nguyên tắc Single Responsibility và Feature Co-location, giúp unit test độc lập và dễ bảo trì.

---

## 3. Technology Stack & Parity Matrix

| Thành phần | Công nghệ / Tiêu chuẩn | Ghi chú |
| :--- | :--- | :--- |
| **Giao thức liên dịch vụ** | HTTP/1.1 REST Client | `IHttpClientFactory` với client name `"notification-service"` |
| **Base URL** | `http://notification-service:8007` | Đọc từ `NOTIFICATION_SERVICE_URL` hoặc `Notification:BaseUrl` |
| **Authentication** | S2S Service Headers | `x-user-id`, `x-user-roles: service`, `X-Caller-Service: commerce-service` |
| **Timestamp Standard** | ISO 8601 UTC (`yyyy-MM-ddTHH:mm:ssZ`) | Tuân thủ `System.Text.Json` Web Defaults |
| **Retry Policy** | Exponential Backoff (15s $\rightarrow$ 15m) | Giữ nguyên lease atomic claim `LockedUntil` |
