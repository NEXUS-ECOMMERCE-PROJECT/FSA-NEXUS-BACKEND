# Feature Specification: Order Notification Outbox Lifecycle Integration

**Feature Directory**: `specs/040-order-notification-outbox-lifecycle`  
**Feature Branch**: `040-order-notification-outbox-lifecycle`  
**Created**: 2026-11-29  
**Status**: Ready for Review & Planning  
**Target Service**: `CommerceService` (Port `8003`, Database `commerce_db:5435`)  
**Scope**: Inward-Only (Commerce.Application Order Notification Notices, OrderService & PaymentTimeoutWorker Enqueuing, NotificationOutboxWorker REST Dispatch)  
**Input Description**: "Tích hợp luồng thông báo đơn hàng (Commerce -> Notification) qua mô hình Transactional Outbox cho 7 sự kiện vòng đời đơn hàng: Seller từ chối đơn hàng, Quá hạn 24h shop không duyệt đơn, Hết hạn thanh toán, Buyer tự hủy đơn trước khi duyệt, Giao vận chuyển phát GHN, Hoàn tiền đơn hàng thành công, Hoàn tất đơn hàng & Quyết toán ví"

---

## 1. Executive Summary & Context

Hệ thống thông báo (`NotificationService` - Port `8007`) chịu trách nhiệm gửi In-App notification và Mobile Push (FCM) cho cả Người mua (Buyer) và Người bán (Seller). Để đảm bảo tính tin cậy tuyệt đối và không làm mất thông báo khi có sự cố mạng, `CommerceService` sử dụng mô hình **Transactional Outbox**:
1. Mọi sự kiện đơn hàng được đóng gói thành bản ghi `NotificationOutboxItem` và lưu vào bảng `NotificationOutbox` **trong cùng Transaction Database** với hành động cập nhật trạng thái đơn hàng.
2. `NotificationOutboxWorker` (BackgroundService) chạy định kỳ quét các bản ghi `Pending` / `AwaitingData`, claim lease nguyên tử và gửi qua HTTP REST S2S tới NotificationService.
3. NotificationService cam kết tính **Idempotent** qua trường `sourceEventId`. Nếu gửi lặp lại cùng một `sourceEventId`, NotificationService sẽ trả về `200 OK` với thông báo cũ và không bắn lặp tới người dùng.

Trước đây, CommerceService chỉ mới triển khai sự kiện `order-payments` (thông báo đơn đã thanh toán). Đặc tả này chuẩn hóa và hoàn tất **toàn bộ 7 luồng sự kiện còn lại** theo đúng tài liệu bàn giao kỹ thuật từ nhóm phát triển NotificationService.

---

## 2. User Scenarios & Testing *(mandatory)*

### User Story 1 - Thông báo khi Shop Từ chối hoặc Quá hạn 24h không duyệt đơn (Priority: P1) 🎯 MVP

As a buyer and seller involved in a paid sub-order,  
I need immediate notifications when the seller rejects the sub-order or when 24 hours elapse without seller confirmation,  
So that the buyer knows their order was cancelled and refund is underway, and the seller has an audit trail of the cancellation decision.

- **Why this priority**: Trực tiếp ảnh hưởng tới trải nghiệm mua hàng và hoàn tiền của khách hàng khi shop không nhận đơn.
- **Independent Test**:
  1. Cho một sub-order đã thanh toán (`Status = Paid`), gọi `POST /api/v1/sub-orders/{id}/reject`.
  2. Xác minh `NotificationOutbox` xuất hiện bản ghi `Kind = "order-decisions"` với `outcome = "Rejected"`, `orderStatus = "Cancelled"`, và trường `reason` bắt buộc.
  3. Cho một sub-order đã thanh toán quá hạn `SellerRespondDeadlineAt`, worker quét tự động hủy đơn.
  4. Xác minh `NotificationOutbox` xuất hiện bản ghi `Kind = "order-decisions"` với `outcome = "AcceptanceTimedOut"`, `orderStatus = "Cancelled"`, `reason = "Người bán không xác nhận đơn trong vòng 24 giờ quy định."`.
- **Acceptance Scenarios**:
  1. **Given** một sub-order đang ở trạng thái `Paid`, **When** seller gọi từ chối đơn hàng, **Then** bản ghi outbox được tạo đồng thời với `OrderCancellation`, chứa đầy đủ `sourceEventId`, `orderId`, `shopId`, `buyerUserId`, `sellerUserId`, `outcome: "Rejected"`, `orderStatus: "Cancelled"`, `reason`, `paidAt`, `sellerAcceptStartedAt`, `sellerAcceptDeadline`, `decidedAt`.
  2. **Given** một sub-order đang ở trạng thái `Paid` có `SellerRespondDeadlineAt < UtcNow`, **When** hệ thống quét tự động hủy đơn, **Then** bản ghi outbox được tạo với `outcome: "AcceptanceTimedOut"`, `orderStatus: "Cancelled"`, và `decidedAt >= sellerAcceptDeadline`.

---

### User Story 2 - Thông báo Hủy đơn bởi Người mua & Quá hạn Thanh toán (Priority: P1) 🎯 MVP

As a buyer or seller,  
I need notifications when the buyer cancels an unconfirmed sub-order, or when the payment window expires for a pending order,  
So that both parties stay informed about order terminations and release of reserved items.

- **Why this priority**: Đảm bảo người mua nhận được thông báo rõ ràng về việc hết hạn giữ hàng, và người bán biết đơn đã bị hủy trước khi chuẩn bị hàng.
- **Independent Test**:
  1. Cho một sub-order ở trạng thái `PendingPayment` hoặc `Paid` chưa được shop xác nhận, buyer gọi `POST /api/v1/sub-orders/{id}/cancel`.
  2. Xác minh `NotificationOutbox` có bản ghi `Kind = "order-buyer-cancellations"` chứa `orderStatus = "Cancelled"`, `reason`, `paidAt`, `cancelledAt`.
  3. Cho một master order quá hạn `PaymentDeadlineAt`, worker quét tự động hủy đơn.
  4. Xác minh `NotificationOutbox` có bản ghi `Kind = "order-payment-timeouts"` với `orderId`, `buyerUserId`, `orderNo`, `orderStatus: "Cancelled"`, `paymentDeadline`, `orderCreatedAt`, `cancelledAt`.
- **Acceptance Scenarios**:
  1. **Given** một sub-order chưa được shop xác nhận, **When** buyer tự hủy đơn thành công, **Then** outbox lưu sự kiện `order-buyer-cancellations` với thông tin người mua, người bán, lý do hủy và mốc thời gian.
  2. **Given** một đơn hàng ở trạng thái `PendingPayment` quá hạn thanh toán, **When** hệ thống hủy đơn, **Then** outbox lưu sự kiện `order-payment-timeouts` gửi cho buyer.

---

### User Story 3 - Thông báo Tiến độ Vận chuyển GHN (Priority: P2)

As a buyer and seller tracking the physical parcel,  
I need notifications whenever GHN delivery status changes (picked up, in transit, out for delivery, delivered, failed, returning, returned, cancelled),  
So that the customer knows when their package will arrive and can take action if delivery encounters an issue.

- **Why this priority**: Cung cấp khả năng theo dõi tiến độ đơn hàng thời gian thực qua In-App và Push Notification.
- **Independent Test**:
  1. Giả lập webhook `POST /api/v1/sub-orders/{id}/delivery-status` từ FulfillmentService với trạng thái `"InTransit"`.
  2. Xác minh `NotificationOutbox` lưu bản ghi `Kind = "shipment-events"` với `status: "InTransit"`, `carrier: "GHN"`, `sourceVersion` tăng dần.
  3. Giả lập webhook với trạng thái `"DeliveryFailed"` kèm ghi chú `"Khách không nghe máy"`.
  4. Xác minh `NotificationOutbox` lưu bản ghi `shipment-events` với `status: "DeliveryFailed"`, trường `reason` bắt buộc được điền đầy đủ.
- **Acceptance Scenarios**:
  1. **Given** một sub-order đã phát hành vận đơn, **When** nhận webhook cập nhật tiến độ giao hàng, **Then** sự kiện `shipment-events` được lưu vào outbox với 1 trong 9 trạng thái chuẩn PascalCase (`Created`, `PickedUp`, `InTransit`, `OutForDelivery`, `Delivered`, `DeliveryFailed`, `Returning`, `Returned`, `Cancelled`).
  2. **Given** webhook cập nhật trạng thái là `DeliveryFailed`, `Returning`, `Returned`, hoặc `Cancelled`, **When** enqueue sự kiện, **Then** trường `reason` bắt buộc phải có nội dung mô tả nguyên nhân (tối đa 500 ký tự).

---

### User Story 4 - Thông báo Hoàn tiền Đơn hàng Thành công (Priority: P2)

As a buyer waiting for a refund after cancellation or dispute,  
I need a notification confirming that funds have been credited back to my wallet,  
So that I have immediate confirmation that the financial transaction is complete.

- **Why this priority**: Đảm bảo sự minh bạch tài chính và giảm thiểu thắc mắc / khiếu nại của khách hàng về hoàn tiền.
- **Independent Test**:
  1. Kích hoạt một tiến trình hoàn tiền (qua hủy đơn, shop từ chối, hoặc tranh chấp) gọi `_walletClient.RefundSubOrderPaymentAsync` thành công.
  2. Xác minh `NotificationOutbox` có bản ghi `Kind = "order-refunds"` với `refundAmount`, `currency = "VND"`, `refundReason`, `refundedAt`.
- **Acceptance Scenarios**:
  1. **Given** một yêu cầu hoàn tiền đơn hàng được ví thực hiện thành công (`RefundStatus.Completed`), **When** cập nhật kết quả hoàn tiền, **Then** sự kiện `order-refunds` được đưa vào outbox với đúng số tiền và lý do hoàn tiền.

---

### User Story 5 - Thông báo Hoàn tất Đơn hàng và Quyết toán Ví Người bán (Priority: P2)

As a buyer and seller when an order finishes successfully,  
I need the buyer to be notified that the order is completed, and the seller to be notified of the exact payout amount credited to their wallet,  
So that both parties have full closure on the completed transaction.

- **Why this priority**: Hoàn tất vòng đời đơn hàng, xác nhận doanh thu cho người bán và kết thúc bảo hộ thanh toán Escrow.
- **Independent Test**:
  1. Buyer gọi `POST /api/v1/sub-orders/{id}/confirm-receipt` (hoặc worker tự động hoàn tất sau 3 ngày).
  2. Xác minh `NotificationOutbox` sinh ra sự kiện `order-completions` với `orderStatus = "Completed"`, `shipmentStatus = "Delivered"`.
  3. Nếu đơn thanh toán ví và giải ngân Escrow thành công, xác minh tiếp sự kiện `order-settlements` được tạo với `netCreditAmount = so.SellerReceiveAmount` và `settledAt`.
- **Acceptance Scenarios**:
  1. **Given** sub-order ở trạng thái `Delivered`, **When** xác nhận hoàn tất đơn hàng, **Then** outbox lưu sự kiện `order-completions`.
  2. **Given** sub-order hoàn tất có tiền giải ngân vào ví người bán (`IsEscrowSettled = true`), **When** giải ngân thành công, **Then** outbox lưu sự kiện `order-settlements` với số tiền thực nhận của seller.

---

### User Story 6 - Đảm bảo Giao thức Outbox Worker Gửi Tin Chuẩn Xác & Không Bị Trùng (Priority: P1) 🎯 MVP

As the CommerceService notification dispatch subsystem,  
I need `NotificationOutboxWorker` to reliably deliver queued events over HTTP REST to `http://notification-service:8007`,  
So that all 7 event kinds reach NotificationService with required service headers, idempotency keys, ISO 8601 timestamps, and exponential backoff on retries.

- **Why this priority**: Đảm bảo lớp chuyển phát (transport) của Outbox hoạt động tin cậy, không làm gián đoạn hay trùng lặp thông báo.
- **Independent Test**:
  1. Chạy `NotificationOutboxWorker.RunOnceAsync` với các bản ghi thuộc 7 loại `Kind` mới.
  2. Kiểm tra request HTTP gửi đi:
     - URL: `http://notification-service:8007/api/v1/notifications/{item.Kind}`
     - Headers: `x-user-id: 00000000-0000-0000-0000-0000000000c3`, `x-user-roles: service`, `X-Caller-Service: commerce-service`, `Content-Type: application/json`.
     - Timestamp serialization: Định dạng chuẩn UTC ISO 8601 (`"yyyy-MM-ddTHH:mm:ssZ"`).
     - Response 200/201 $\rightarrow$ Đánh dấu `Status = Sent`.
     - Response 5xx/Timeout $\rightarrow$ Retry theo hàm `Backoff`.
- **Acceptance Scenarios**:
  1. **Given** một bản ghi trong outbox có `Kind` bất kỳ trong 7 loại mới, **When** worker gửi request, **Then** gửi đúng endpoint `/api/v1/notifications/{Kind}` và đúng bộ headers bắt buộc.
  2. **Given** NotificationService trả về lỗi tạm thời (408, 429, 5xx), **When** worker xử lý, **Then** giữ nguyên `sourceEventId` và lên lịch `NextRetryAt` tăng dần.

---

## 3. Edge Cases & Handling

1. **Trùng lặp sự kiện (Idempotency Collision):**
   - Sự kiện được sinh với `EventId` xác định (deterministic UUID derived from subOrderId / action / version). Nếu nghiệp vụ gọi enqueue lặp lại, index `IX_NotificationOutbox_EventId` sẽ bỏ qua hoặc trả về bản ghi cũ mà không ghi đè hay tạo dòng trùng.
2. **ShopId chưa được resolve tại thời điểm enqueue:**
   - Nếu `subOrder.ShopId` đã có sẵn trong DB (từ bước thanh toán), đóng băng payload ngay lập tức với `Status = Pending`.
   - Nếu `subOrder.ShopId` bị `null`, đánh dấu `Status = AwaitingData` để worker gọi `IUserClient.GetSellerShopAsync` tra cứu trước khi gửi.
3. **Đơn hàng COD (Cash on Delivery):**
   - Với đơn COD, khi hoàn tất đơn hàng, hệ thống không chuyển khoản ví cho shop qua escrow $\rightarrow$ Bỏ qua sự kiện `order-settlements` (chỉ gửi `order-completions`).
   - Tương tự khi hủy đơn COD chưa thanh toán $\rightarrow$ Bỏ qua sự kiện `order-refunds`.
4. **Đơn hàng có nhiều SubOrder khi thanh toán quá hạn:**
   - Khi Master Order bị hết hạn thanh toán, sự kiện `order-payment-timeouts` được gửi một lần duy nhất cho Buyer ở cấp Master Order (`orderId = parentOrder.Id`, `SubOrderId = parentOrder.Id`, `SellerUserId = Guid.Empty`).
5. **Webhook giao hàng gửi trạng thái lỗi không có lý do:**
   - Khi trạng thái là `DeliveryFailed`, `Returning`, `Returned`, hoặc `Cancelled` mà carrier không cung cấp lý do, hệ thống tự động gán fallback lý do mặc định hợp lệ (ví dụ: `"Giao hàng không thành công theo thông báo của bưu tá"`) để không vi phạm validation schema của NotificationService.

---

## 4. Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Hệ thống PHẢI đóng gói và lưu bản ghi sự kiện vào `NotificationOutbox` trong cùng một transaction database với thay đổi nghiệp vụ đơn hàng tương ứng.
- **FR-002**: Hệ thống PHẢI gửi sự kiện `order-decisions` (outcome: `Rejected`) tới `POST /api/v1/notifications/order-decisions` khi Seller từ chối đơn hàng, kèm `reason` hợp lệ (tối đa 500 ký tự) và `orderStatus: "Cancelled"`.
- **FR-003**: Hệ thống PHẢI gửi sự kiện `order-decisions` (outcome: `AcceptanceTimedOut`) tới `POST /api/v1/notifications/order-decisions` khi quá hạn 24 giờ mà Seller không xác nhận đơn, với `decidedAt >= sellerAcceptDeadline`.
- **FR-004**: Hệ thống PHẢI gửi sự kiện `order-payment-timeouts` tới `POST /api/v1/notifications/order-payment-timeouts` khi đơn hàng ở trạng thái `PendingPayment` bị hủy do hết hạn thanh toán.
- **FR-005**: Hệ thống PHẢI gửi sự kiện `order-buyer-cancellations` tới `POST /api/v1/notifications/order-buyer-cancellations` khi Người mua tự hủy đơn trước khi Người bán xác nhận.
- **FR-006**: Hệ thống PHẢI gửi sự kiện `shipment-events` tới `POST /api/v1/notifications/shipment-events` khi nhận webhook tiến độ vận chuyển từ GHN, ánh xạ chuẩn vào 1 trong 9 trạng thái PascalCase và tăng dần `sourceVersion`.
- **FR-007**: Hệ thống PHẢI gửi sự kiện `order-refunds` tới `POST /api/v1/notifications/order-refunds` khi tiền được hoàn về ví người mua thành công, với `currency: "VND"`.
- **FR-008**: Hệ thống PHẢI gửi sự kiện `order-completions` tới `POST /api/v1/notifications/order-completions` khi đơn hàng chuyển sang trạng thái `Completed` (thủ công bởi Buyer hoặc tự động sau thời hạn kiểm hàng).
- **FR-009**: Hệ thống PHẢI gửi sự kiện `order-settlements` tới `POST /api/v1/notifications/order-settlements` khi tiền bán hàng được giải ngân Escrow về ví người bán thành công, kèm `netCreditAmount` chính xác.
- **FR-010**: `NotificationOutboxWorker` PHẢI gửi đầy đủ các header: `x-user-id: 00000000-0000-0000-0000-0000000000c3`, `x-user-roles: service`, `X-Caller-Service: commerce-service`, và `Content-Type: application/json`.
- **FR-011**: Toàn bộ mốc thời gian (timestamp) trong payload JSON PHẢI được định dạng chuẩn UTC ISO 8601 (`"yyyy-MM-ddTHH:mm:ssZ"`).
- **FR-012**: Mọi sự kiện gửi đi PHẢI mang `sourceEventId` duy nhất và có tính xác định (deterministic) để đảm bảo Idempotent tại NotificationService.

### Key Entities

- **`NotificationOutboxItem`**: Bản ghi outbox lưu trong database `commerce_db`:
  - `Id` (`Guid`): Khóa chính bản ghi.
  - `EventId` (`Guid`): Idempotency key (`sourceEventId`) gửi sang Notification. Unique index.
  - `Kind` (`string`): Tên nhánh endpoint (ví dụ: `order-decisions`, `order-payment-timeouts`, `order-buyer-cancellations`, `shipment-events`, `order-refunds`, `order-completions`, `order-settlements`).
  - `SubOrderId` (`Guid`): ID đơn con liên quan (hoặc master order id nếu là sự kiện cấp order).
  - `SellerUserId` (`Guid`): ID người bán liên quan (`Guid.Empty` nếu là sự kiện chỉ gửi buyer).
  - `PayloadJson` (`string?`): Nội dung JSON payload đã đóng băng sẵn.
  - `Status` (`NotificationOutboxStatus`): `Pending`, `AwaitingData`, `Sent`, `NeedsAttention`.
  - `AttemptCount`, `NextRetryAt`, `LockedUntil`, `LastError`, `SentAt`, `GiveUpAt`.

---

## 5. Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: 100% các thao tác nghiệp vụ tương ứng (từ chối, hết hạn 24h, hết hạn thanh toán, buyer hủy, giao hàng, hoàn tiền, hoàn tất, quyết toán) tạo ra đúng 1 bản ghi outbox trong cùng transaction DB mà không làm chậm thời gian xử lý API quá 5ms.
- **SC-002**: 100% payload JSON sinh ra tuân thủ chính xác schema hợp đồng của NotificationService và vượt qua các unit tests xác thực schema.
- **SC-003**: Khi NotificationService phản hồi `200 OK`, bản ghi outbox chuyển sang `Status = Sent` trong vòng tối đa 5 giây kể từ khi được enqueue.
- **SC-004**: Khi NotificationService gặp sự cố tạm thời (503/timeout), worker tự động retry theo cơ chế Exponential Backoff và không gửi trùng lặp thông báo khi dịch vụ hồi phục.
- **SC-005**: `dotnet build Commerce.sln -c Release` biên dịch với 0 lỗi, và bộ unit tests mới đạt tỷ lệ pass 100%.

---

## 6. Assumptions

- **Dịch vụ thông báo khả dụng**: NotificationService đang hoạt động tại port `8007` (hoặc biến môi trường `NOTIFICATION_SERVICE_URL`) và hỗ trợ đúng 7 endpoint đã cam kết trong tài liệu bàn giao.
- **Khóa người bán (ShopId)**: `ShopId` là định danh Seller Profile từ UserService, đã được lưu trong `SubOrder.ShopId` khi thanh toán. Nếu đơn hàng chưa thanh toán (như payment timeout), `ShopId` không cần thiết trong payload.
- **Tiền tệ chuẩn**: Toàn bộ hệ thống giao dịch bằng Đồng Việt Nam (`currency: "VND"`).
- **Phân quyền liên dịch vụ**: Header `x-user-roles: service` và `X-Caller-Service: commerce-service` đã được NotificationService công nhận là quyền gọi nội bộ hợp lệ.
