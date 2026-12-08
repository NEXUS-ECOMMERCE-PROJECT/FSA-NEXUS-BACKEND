# COMMERCE SERVICE - POST /api/v1/sub-orders/{subOrderId}/reject

> **Feature / Use Case:** Seller Reject Sub-Order Directly & Release Stock / Refund  
> **Trạng thái:** ✅ VERIFIED  
> **Ngày tạo:** 2026-11-29  
> **Tác giả:** AI Assistant (via `service-api-doc` skill)  

---

## 1. Thông tin Định tuyến & RBAC (Routing & Authorization)
- **HTTP Method:** `POST`
- **Route Endpoint:** `/api/v1/sub-orders/{subOrderId}/reject`
- **Quyền hạn (RBAC Policy):** Seller, Admin, Staff (`[RequireRole("seller", "admin", "staff")]`)
- **Quy tắc Sở hữu (Resource Ownership):** Seller sở hữu shop (`so.SellerId == currentUserId`)
- **Controller:** `Commerce.Api/Controllers/Public/OrdersController.cs`
- **Application Contract:** `Commerce.Application/Services/Order/IOrderService.cs` (`SellerRejectSubOrderDirectAsync`)

---

## 2. Đầu vào & Quy chuẩn Validation (Input & Validation Schema)
### 2.1 Route Parameters
| Tham số | Vị trí | Kiểu C# | Bắt buộc | Ràng buộc / Giới hạn | Ghi chú |
| :--- | :--- | :--- | :---: | :--- | :--- |
| `subOrderId` | Route | `Guid` | Có | UUIDv4 | Định danh duy nhất của đơn hàng con |

### 2.2 Request Body Record DTO
- **Tên C# Record:** `SellerRejectOrderRequest`
- **Khai báo C#:**
```csharp
public sealed record SellerRejectOrderRequest(
    Guid SubOrderId = default,
    CancellationReasonCode ReasonCode = CancellationReasonCode.SellerRejected,
    string? ReasonText = null);
```

- **JSON Request Body mẫu (camelCase):**
```json
{
  "reasonCode": "OutOfStock",
  "reasonText": "Sản phẩm tạm thời hết hàng tại kho"
}
```

---

## 3. Đầu ra & Hợp đồng DTO thuần (Response Contract - Pure DTO)
- **Tên C# Record:** `SellerRejectOrderResponse`
- **Mã HTTP thành công:** `200 OK`
- **JSON Response Body mẫu (Pure DTO - camelCase):**
```json
{
  "subOrderId": "80e7381a-7c95-4243-ad13-9afd950115b9",
  "subOrderNo": "SUB-20261127-80E738",
  "status": "Cancelled",
  "cancellationReason": "OutOfStock",
  "rejectedAt": "2026-11-29T09:05:00Z"
}
```

---

## 4. Ma trận Mã lỗi (RFC 9110 Error Matrix)
| HTTP Status | Mã lỗi (`errorCode`) | Thông báo (`message`) | Kịch bản phát sinh |
| :---: | :--- | :--- | :--- |
| `401` | `UNAUTHORIZED` | Authentication credentials are missing or invalid. | Không có JWT Bearer token |
| `403` | `FORBIDDEN` | You do not have permission to manage this sub-order. | User gọi không phải chủ sở hữu SubOrder |
| `404` | `SUB_ORDER_NOT_FOUND` | Entity 'SubOrder' with key '{subOrderId}' was not found. | Không tìm thấy SubOrder theo ID |
| `400` | `INVALID_STATUS` | Sub-order cannot be rejected once shipped or completed. | Đơn đã giao cho vận chuyển hoặc đã hoàn tất |
