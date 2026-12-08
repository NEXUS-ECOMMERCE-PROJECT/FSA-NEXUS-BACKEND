# Feature Specification: SubOrder Direct Accept/Reject API & Shipment Lifecycle Hardening

**Feature Branch**: `038-suborder-accept-reject-and-shipment-lifecycle`  
**Created**: 2026-11-27  
**Status**: Ready for Implementation  
**Target Service**: `CommerceService` (Port `8003`, Database `commerce_db:5435`)  
**Scope**: Inward-Only (CommerceService internal architecture, SubOrder state machine, routing, and GHN shipment creation trigger)  
**Input**: Khắc phục lỗi chí mạng trong demo 27/11/2026: (1) Seller bấm "Chấp nhận đơn" không hoạt động và không lưu thay đổi vào database; (2) Chuẩn hóa route trực tiếp trên SubOrder `POST /api/v1/sub-orders/{subOrderId}/accept` và `.../reject`; (3) Đảm bảo tính lũy đẳng và liên kết bưu tá GHN khi tiếp nhận đơn; (4) Minh bạch cờ `ShipmentPendingCreation` để FE hiển thị nút tạo lại vận đơn khi GHN quá tải.

---

## 1. Background & Root Cause Analysis

Sau buổi demo nghiệm thu ngày 27/11/2026, nhóm kiểm thử phát hiện lỗi nghiêm trọng: **"Accept order chưa hoạt động – chưa có lưu trong db"** tại trang chi tiết đơn bán `/seller/orders/{subOrderId}` (`80e7381a-7c95-4243-ad13-9afd950115b9`).

### 1.1. Nguyên nhân kỹ thuật cốt lõi (Root Cause)
1. **Lệch cấu trúc Route & Định danh (Route & Identifier Mismatch)**:
   - Trong `OrdersController.cs` (dòng 208-221), action tiếp nhận đơn đang được cấu hình là:
     ```csharp
     [HttpPost("{orderId:guid}/accept")]
     public async Task<IActionResult> SellerAcceptOrder([FromRoute] Guid orderId, [FromBody] SellerAcceptOrderRequest request, CancellationToken ct)
     ```
   - Controller có base route là `[Route("api/v1/orders")]`. Do đó URL thực tế là: `POST /api/v1/orders/{orderId}/accept`.
   - Trong khi đó, ở giao diện Người bán (Seller Portal), người bán chỉ xem và quản lý **Đơn hàng con (`SubOrder`)** đại diện bởi `subOrderId` (`80e7381a...`).
   - Khi Frontend gửi request:
     - Hoặc FE gọi `POST /api/v1/sub-orders/{subOrderId}/accept` $\rightarrow$ Nhận lỗi **HTTP 404 Not Found** vì CommerceService hoàn toàn không có route này.
     - Hoặc FE gọi `POST /api/v1/orders/{subOrderId}/accept` (truyền ID của SubOrder vào route `{orderId}`). Khi vào đến `OrderService.cs`:
       ```csharp
       var so = await _dbContext.SubOrders
           .Include(s => s.Items)
           .FirstOrDefaultAsync(s => s.Id == request.SubOrderId && s.OrderId == orderId, ct)
           ?? throw new EntityNotFoundException("SUB_ORDER_NOT_FOUND", "SubOrder", request.SubOrderId);
       ```
       Vì `s.OrderId` là mã đơn cha (Master Order ID), trong khi `{orderId}` được truyền vào là `subOrderId`, nên mệnh đề `s.OrderId == orderId` luôn luôn **sai (`false`)**. Service lập tức ném ngoại lệ `EntityNotFoundException` và không có bất kỳ trạng thái nào được lưu vào database.
2. **Tắc nghẽn kích hoạt tạo vận đơn GHN**:
   - Do lệnh Accept thất bại ngay ở tầng kiểm tra dữ liệu, hàm gọi sang `FulfillmentClient.CreateShipmentAsync` không bao giờ được chạm tới.
   - Dẫn đến việc đơn không có `TrackingCode`, không có `CarrierCode` và gây hiểu lầm trong demo là *"Chưa thấy tạo đơn GHN sau khi thanh toán"*.
3. **Thiếu tính linh hoạt trong Request DTO**:
   - `SellerAcceptOrderRequest` đang bắt buộc chứa trường `Guid SubOrderId`. Nếu request gửi lên đường dẫn đã có sẵn `{subOrderId}`, việc bắt buộc body phải truyền lại `SubOrderId` là dư thừa và dễ gây lỗi nếu FE chỉ gửi `{ "pickShiftId": 1, "note": "..." }`.

---

## 2. User Scenarios & Testing *(mandatory)*

### User Story 1 - Seller Chấp nhận Đơn hàng con trực tiếp qua SubOrderId (Priority: P1) 🎯 MVP

As a seller managing a sub-order on the seller portal, I need to accept a sub-order directly via `POST /api/v1/sub-orders/{subOrderId}/accept`, so that the order status transitions from `Paid` (or `PendingPayment` for COD) to `Confirmed`, persists to the database, and immediately creates a GHN carrier shipment with my chosen pick shift.

- **Why this priority**:
  Đây là blocker nghiêm trọng nhất ngăn cản toàn bộ luồng hoàn tất đơn hàng của Người bán. Không chấp nhận đơn được thì không thể đóng gói, không thể tạo vận đơn GHN và không thể giao hàng.
- **Independent Test**:
  1. Tạo một đơn hàng có trạng thái `Paid`.
  2. Dùng token của người bán sở hữu đơn hàng con đó, gọi `POST /api/v1/sub-orders/{subOrderId}/accept` kèm body `{ "pickShiftId": 2, "note": "Đã gói hàng" }`.
  3. Kiểm tra HTTP 200 OK trả về với status `Confirmed`.
  4. Query database kiểm tra `SubOrder.Status == SubOrderStatus.Confirmed`, `SellerAcceptedAt != null` và có 1 bản ghi mới trong `OrderStatusHistories`.
- **Acceptance Scenarios**:
  1. **Given** một đơn con ở trạng thái `Paid` (thanh toán ví) hoặc `PendingPayment` (thanh toán COD) thuộc về Seller hiện tại, **When** Seller gọi `POST /api/v1/sub-orders/{subOrderId}/accept`, **Then** hệ thống cập nhật `Status = Confirmed`, lưu `SellerAcceptedAt = UtcNow`, ghi lịch sử `OrderStatusHistory` và trả về HTTP 200 OK.
  2. **Given** Seller gọi accept kèm `pickShiftId = 2`, **When** FulfillmentService tạo vận đơn GHN thành công, **Then** `TrackingCode`, `CarrierCode` ("GHN") và `LabelPrintUrl` được lưu trực tiếp vào SubOrder, cờ `ShipmentPendingCreation = false`.
  3. **Given** FulfillmentService hoặc hãng GHN gặp sự cố kết nối/timeout lúc Seller bấm accept, **Then** SubOrder vẫn được chuyển trạng thái `Confirmed` thành công, cờ `ShipmentPendingCreation = true`, `TrackingCode = null` và không ném lỗi 500 làm hỏng giao dịch của Seller.
  4. **Given** một người dùng không phải chủ shop sở hữu SubOrder, **When** gọi accept, **Then** hệ thống trả về HTTP 403 Forbidden với mã lỗi `FORBIDDEN`.
  5. **Given** SubOrder đang ở trạng thái không hợp lệ (ví dụ `Cancelled`, `Delivered`, `Confirmed`), **When** gọi accept, **Then** hệ thống trả về HTTP 400 Bad Request với mã `INVALID_STATUS`.

---

### User Story 2 - Seller Từ chối Đơn hàng con trực tiếp qua SubOrderId (Priority: P1)

As a seller unable to fulfill an order (e.g. out of stock), I need to reject the sub-order directly via `POST /api/v1/sub-orders/{subOrderId}/reject`, so that the sub-order is cancelled, stock is restored, and wallet refund is initiated for the buyer.

- **Why this priority**:
  Người bán cần quyền từ chối đơn hàng con độc lập khi hết hàng tại kho mà không bị lỗi route.
- **Independent Test**:
  1. Gọi `POST /api/v1/sub-orders/{subOrderId}/reject` với body `{ "reasonCode": "OutOfStock", "reasonText": "Hết hàng" }`.
  2. Kiểm tra `SubOrder.Status == Cancelled`, lý do hủy được lưu vào `OrderCancellations`.
- **Acceptance Scenarios**:
  1. **Given** một đơn con ở trạng thái `Paid` hoặc `PendingPayment` (COD), **When** Seller gọi reject, **Then** SubOrder chuyển sang `Cancelled`, hoàn tiền ví cho buyer (nếu đã thanh toán) và trả về HTTP 200 OK.
  2. **Given** đơn con đã ở trạng thái `Confirmed` hoặc `Shipped`, **When** Seller gọi reject, **Then** hệ thống trả về HTTP 400 `INVALID_STATUS` (chỉ được từ chối khi chưa xác nhận).

---

### User Story 3 - Duy trì Tương thích Ngược Route Cũ (Priority: P2)

As an existing client or automated integration script calling `POST /api/v1/orders/{orderId}/accept`, I need the endpoint to continue functioning without breaking changes.

- **Why this priority**:
  Đảm bảo zero-breakage cho bất kỳ caller nào vẫn đang sử dụng route phân cấp theo Master Order.
- **Independent Test**:
  Gọi `POST /api/v1/orders/{orderId}/accept` với body chứa `SubOrderId`. Xác nhận đơn vẫn được accept thành công.
- **Acceptance Scenarios**:
  1. **Given** route cũ `POST /api/v1/orders/{orderId}/accept`, **When** caller truyền đúng `{orderId}` và body có `{ subOrderId }`, **Then** request vẫn xử lý thành công với HTTP 200 OK.

---

### User Story 4 - Minh bạch Cờ Trạng thái Tạo lại Vận đơn GHN (Priority: P2)

As a seller viewing sub-order details where GHN shipment creation temporarily failed, I need the API response to clearly indicate `shipmentPendingCreation: true`, so that the frontend can display the "Retry Shipment Creation" button.

- **Why this priority**:
  Giải quyết phản hồi *"Seller thiếu API tạo lại vận đơn / check xem đơn đã tạo chưa"*. API retry đã có sẵn, chỉ cần DTO phản ánh cờ để FE hiển thị nút bấm.
- **Independent Test**:
  1. Tạo đơn có `ShipmentPendingCreation = true`.
  2. Gọi `GET /api/v1/sub-orders/{subOrderId}`.
  3. Kiểm tra trường `shipmentPendingCreation` trong response mang giá trị `true`.
- **Acceptance Scenarios**:
  1. **Given** một SubOrder có `ShipmentPendingCreation = true`, **When** gọi `GET /api/v1/sub-orders/{subOrderId}`, **Then** response trả về `shipmentPendingCreation: true`.

---

## 3. Edge Cases

1. **Seller truyền cả `subOrderId` trên route và trong body nhưng khác nhau:**  
   Ưu tiên giá trị trên Route (`FromRoute`) để đảm bảo tính nhất quán của RESTful resource URL.
2. **Body gửi lên không có `subOrderId` (chỉ có `pickShiftId` và `note`):**  
   Hệ thống tự động sử dụng `subOrderId` từ Route, không báo lỗi validation `Guid empty`.
3. **FulfillmentService trả về tracking code rỗng:**  
   Được xem như tạo vận đơn thất bại tạm thời $\rightarrow$ Đặt `ShipmentPendingCreation = true`, không làm rollback trạng thái `Confirmed` của đơn.
4. **Seller bấm Chấp nhận đơn 2 lần liên tiếp (Double-click / Concurrency):**  
   Lần 1 chuyển sang `Confirmed` thành công. Lần 2 phát hiện `Status != Paid` $\rightarrow$ Ném `INVALID_STATUS` ("Sub-order cannot be accepted in its current status.").

---

## 4. Requirements *(mandatory)*

### 4.1. Functional Requirements

- **FR-001**: Hệ thống BẮT BUỘC cung cấp endpoint `POST /api/v1/sub-orders/{subOrderId:guid}/accept` cho phép Seller chấp nhận đơn con trực tiếp bằng `subOrderId`.
- **FR-002**: Hệ thống BẮT BUỘC cung cấp endpoint `POST /api/v1/sub-orders/{subOrderId:guid}/reject` cho phép Seller từ chối đơn con trực tiếp bằng `subOrderId`.
- **FR-003**: Hệ thống BẮT BUỘC kiểm tra quyền sở hữu `SellerId == currentUserId` trước khi cho phép tiếp nhận hoặc từ chối đơn; ném `FORBIDDEN` (HTTP 403) nếu vi phạm.
- **FR-004**: Khi tiếp nhận đơn thành công, hệ thống BẮT BUỘC chuyển `SubOrderStatus` từ `Paid` (hoặc `PendingPayment` với COD) sang `Confirmed`, cập nhật `SellerAcceptedAt = UtcNow` và thêm bản ghi `OrderStatusHistory`.
- **FR-005**: Hệ thống BẮT BUỘC tự động kích hoạt tạo vận đơn GHN qua `IFulfillmentClient.CreateShipmentAsync`. Nếu thành công, lưu `TrackingCode`, `CarrierCode`, `LabelPrintUrl` và gán `ShipmentPendingCreation = false`. Nếu thất bại do sự cố mạng, gán `ShipmentPendingCreation = true`.
- **FR-006**: Request DTO tiếp nhận đơn BẮT BUỘC hỗ trợ các tham số tùy chọn: `int? PickShiftId` (ca bưu tá GHN lấy hàng) và `string? Note`.
- **FR-007**: Response DTO của `POST /api/v1/sub-orders/{subOrderId}/accept` BẮT BUỘC trả về đầy đủ các trường: `subOrderId`, `subOrderNo`, `status`, `carrierCode`, `trackingCode`, `labelPrintUrl`, `shipmentPendingCreation`, `acceptedAt`.
- **FR-008**: Hệ thống BẮT BUỘC duy trì tương thích ngược 100% cho 2 endpoint cũ: `POST /api/v1/orders/{orderId:guid}/accept` và `POST /api/v1/orders/{orderId:guid}/reject`.

### 4.2. Non-Functional & Architecture Requirements

- **NFR-001**: Tuân thủ Clean Architecture 4 tầng. Không dùng Repository Pattern bọc ngoài EF Core.
- **NFR-002**: Thông báo lỗi 100% bằng tiếng Anh Sentence-case. Mã lỗi viết hoa `SCREAMING_SNAKE_CASE` (ví dụ `SUB_ORDER_NOT_FOUND`, `INVALID_STATUS`, `FORBIDDEN`).
- **NFR-003**: Controller trả về Pure DTO thuần, không sử dụng `ApiResponse<T>` bọc ngoài.
- **NFR-004**: Biên dịch giải pháp `Commerce.sln` đạt **0 Error, 0 Warning** dưới cấu hình `Release`.

---

## 5. Contract Specifications

### 5.1. Direct SubOrder Accept
* **Path:** `POST /api/v1/sub-orders/{subOrderId:guid}/accept`
* **Auth:** Required, Role: `seller`
* **Request Body:**
  ```json
  {
    "pickShiftId": 2,
    "note": "Shop đã chuẩn bị hàng xong"
  }
  ```
* **Response (HTTP 200 OK):**
  ```json
  {
    "subOrderId": "80e7381a-7c95-4243-ad13-9afd950115b9",
    "subOrderNo": "SUB-20261127-80E738",
    "status": "Confirmed",
    "carrierCode": "GHN",
    "trackingCode": "GHNSGN1029384",
    "labelPrintUrl": "https://print.ghn.vn/order/GHNSGN1029384",
    "shipmentPendingCreation": false,
    "acceptedAt": "2026-11-27T15:30:00Z"
  }
  ```

### 5.2. Direct SubOrder Reject
* **Path:** `POST /api/v1/sub-orders/{subOrderId:guid}/reject`
* **Auth:** Required, Role: `seller`
* **Request Body:**
  ```json
  {
    "reasonCode": "OutOfStock",
    "reasonText": "Sản phẩm tạm thời hết hàng tại kho"
  }
  ```
* **Response (HTTP 200 OK):**
  ```json
  {
    "subOrderId": "80e7381a-7c95-4243-ad13-9afd950115b9",
    "subOrderNo": "SUB-20261127-80E738",
    "status": "Cancelled",
    "cancellationReason": "OutOfStock",
    "rejectedAt": "2026-11-27T15:35:00Z"
  }
  ```
