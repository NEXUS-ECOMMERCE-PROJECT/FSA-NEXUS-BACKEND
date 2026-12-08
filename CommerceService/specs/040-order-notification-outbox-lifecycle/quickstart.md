# Phase 1: Quickstart & Validation Guide

**Feature**: Order Notification Outbox Lifecycle Integration  
**Directory**: `specs/040-order-notification-outbox-lifecycle`  
**Date**: 2026-11-29  

---

## 1. Prerequisites & Environment

1. **Service Running**: `CommerceService` chạy trên port `8003` (hoặc test environment).
2. **Notification Service Mock / Instance**: `NotificationService` lắng nghe tại `http://localhost:8007` (hoặc cấu hình `NOTIFICATION_SERVICE_URL`).
3. **Database**: PostgreSQL `commerce_db:5435` có bảng `NotificationOutbox`.
4. **App Setting**:
   ```json
   "Notification": {
     "Enabled": true,
     "BaseUrl": "http://localhost:8007",
     "ServiceUserId": "00000000-0000-0000-0000-0000000000c3"
   }
   ```

---

## 2. End-to-End Validation Scenarios

### Kịch bản 1: Seller Từ Chối Đơn Hàng (`order-decisions` - `Rejected`)
1. **Thực hiện**:
   ```bash
   curl -X POST "http://localhost:8003/api/v1/sub-orders/{subOrderId}/reject" \
     -H "Content-Type: application/json" \
     -H "x-user-id: {sellerUserId}" \
     -H "x-user-roles: seller" \
     -d '{
       "reasonCode": "OutOfStock",
       "reasonText": "Hết hàng tại kho phân phối"
     }'
   ```
2. **Xác minh trong Database**:
   ```sql
   SELECT "Kind", "Status", "PayloadJson" FROM "NotificationOutbox" WHERE "SubOrderId" = '{subOrderId}' AND "Kind" = 'order-decisions';
   ```
   - `Kind` = `"order-decisions"`
   - `PayloadJson` chứa `"outcome": "Rejected"`, `"orderStatus": "Cancelled"`, `"reason": "Hết hàng tại kho phân phối"`.
3. **Xác minh Worker**: Sau tối đa 5 giây, `Status` chuyển thành `2` (`Sent`).

---

### Kịch bản 2: Buyer Tự Hủy Đơn Chưa Duyệt (`order-buyer-cancellations`)
1. **Thực hiện**:
   ```bash
   curl -X POST "http://localhost:8003/api/v1/sub-orders/{subOrderId}/cancel" \
     -H "Content-Type: application/json" \
     -H "x-user-id: {buyerUserId}" \
     -H "x-user-roles: buyer" \
     -d '{
       "reasonCode": "ChangedMind",
       "reasonNote": "Đổi ý không muốn mua nữa"
     }'
   ```
2. **Xác minh trong Database**:
   - `Kind` = `"order-buyer-cancellations"`
   - `PayloadJson` chứa `"orderStatus": "Cancelled"`, `"reason": "Đổi ý không muốn mua nữa"`.

---

### Kịch bản 3: Webhook Giao Vận Chuyển Phát GHN (`shipment-events`)
1. **Thực hiện (Fulfillment Webhook)**:
   ```bash
   curl -X POST "http://localhost:8003/api/v1/sub-orders/{subOrderId}/delivery-status" \
     -H "Content-Type: application/json" \
     -H "X-Internal-Service-Key: {internalKey}" \
     -d '{
       "status": "InTransit",
       "carrierCode": "GHN",
       "trackingCode": "GHN123456789VN",
       "note": "Kiện hàng đã xuất kho trung chuyển",
       "location": "Kho Tân Bình"
     }'
   ```
2. **Xác minh trong Database**:
   - `Kind` = `"shipment-events"`
   - `PayloadJson` chứa `"status": "InTransit"`, `"carrier": "GHN"`, `"sourceVersion": 1`.

---

### Kịch bản 4: Buyer Xác Nhận Nhận Hàng & Quyết Toán Ví (`order-completions` & `order-settlements`)
1. **Thực hiện**:
   ```bash
   curl -X POST "http://localhost:8003/api/v1/sub-orders/{subOrderId}/confirm-receipt" \
     -H "Content-Type: application/json" \
     -H "x-user-id: {buyerUserId}" \
     -H "x-user-roles: buyer"
   ```
2. **Xác minh trong Database**:
   - Xuất hiện đồng thời 2 bản ghi:
     1. `Kind` = `"order-completions"`: `"orderStatus": "Completed"`, `"shipmentStatus": "Delivered"`.
     2. `Kind` = `"order-settlements"`: `"netCreditAmount": {sellerReceiveAmount}`, `"currency": "VND"`.

---

### Kịch bản 5: Quá Hạn Thanh Toán Master Order (`order-payment-timeouts`)
1. **Thực hiện**:
   - Đơn hàng `PendingPayment` quá hạn 5 phút.
   - Worker `PaymentTimeoutWorker` chạy chu kỳ quét.
2. **Xác minh trong Database**:
   - `Kind` = `"order-payment-timeouts"`
   - `PayloadJson` chứa `"orderId": "{masterOrderId}"`, `"buyerUserId": "{buyerUserId}"`, `"orderStatus": "Cancelled"`.

---

## 3. Automated Test Verification Command

Chạy toàn bộ unit test suite để xác minh chất lượng:
```powershell
dotnet test tests/Commerce.UnitTests --filter "FullyQualifiedName~Notification" -c Release
```
Kỳ vọng: 100% tests pass, 0 failed, 0 skipped không mong muốn.
