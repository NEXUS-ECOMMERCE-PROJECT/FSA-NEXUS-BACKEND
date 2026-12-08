# COMMERCE SERVICE - POST /api/v1/checkouts/quote

> **Feature / Use Case:** Checkout Preview & Shipping Fee Quotation (15-min TTL)
> **Trạng thái:** ✅ VERIFIED
> **Ngày tạo:** 2026-11-21
> **Tác giả:** AI Assistant (via `service-api-doc` skill)

---

## 1. Thông tin Định tuyến & RBAC (Routing & Authorization)
- **HTTP Method:** `POST`
- **Route Endpoint:** `/api/v1/checkouts/quote`
- **Quyền hạn (RBAC Policy):** Buyer (`[RequireRole("buyer", "seller", "admin", "staff")]`)
- **Quy tắc Sở hữu (Resource Ownership):** buyerId từ HttpContext.GetUserId()
- **Controller:** `Commerce.Api/Controllers/Public/OrdersController.cs`
- **Application Contract:** `Commerce.Application/Services/Order/IOrderService.cs`

---

## 2. Đầu vào & Quy chuẩn Validation (Input & Validation Schema)
### 2.1 Route Parameters & Query Parameters
Không có tham số route hay query bắt buộc.

### 2.2 Request Body Record DTO
- **Tên C# Record:** `CheckoutQuoteRequest`
- **Khai báo C# & DataAnnotations:**
```csharp
public sealed record CheckoutQuoteRequest(
    [Required, MinLength(1)] List<Guid> CartItemIds,
    ShippingAddressInput? ShippingAddress = null,
    string? ContactPhone = null,
    PaymentMethod PaymentMethod = PaymentMethod.Wallet
);
```

- **JSON Request Body mẫu (camelCase):**
```json
{
  "cartItemIds": ["c1000000-0000-0000-0000-000000000001"]
}
```

---

## 3. Đầu ra & Hợp đồng DTO thuần (Response Contract - Pure DTO)
> **LƯU Ý:** CommerceService CHỈ trả về DTO thuần hoặc `PagedData<T>`, KHÔNG bọc qua `ApiResponse<T>`. Vỏ envelope sẽ do Gateway tự động đóng gói tại biên.

- **Tên C# Record:** `CheckoutQuoteResponse`
- **Mã HTTP thành công:** `200 OK`
- **JSON Response Body mẫu (Pure DTO - camelCase):**
```json
{
  "quoteId": "b1000000-0000-0000-0000-000000000001",
  "grandTotal": 1250000.0,
  "shops": []
}
```

---

## 4. Ma trận Mã lỗi RFC 9110 (Error Matrix)

| HTTP Status | Error Code | Message (Sentence case) | Điều kiện kích hoạt (Trigger Condition) |
| :---: | :--- | :--- | :--- |
| `400 Bad Request` | `SHIPPING_DESTINATION_UNSUPPORTED` | The carrier does not accept the selected delivery ward. Choose a current delivery address. | GHN rejects the destination ward during checkout verification. |
| `400 Bad Request` | `VAL_INVALID_INPUT` | `Cart item IDs cannot be empty.` | Không có món nào |
| `400 Bad Request` | `VOUCHER_NOT_FOUND` | `Voucher code '{code}' was not found.` | Mã giảm giá không tồn tại |
| `400 Bad Request` | `VOUCHER_NOT_ACTIVE` | `Voucher code '{code}' is currently inactive.` | Mã đang tạm ngưng |
| `400 Bad Request` | `VOUCHER_NOT_STARTED` | `Voucher code '{code}' has not started yet.` | Chưa đến giờ hiệu lực |
| `400 Bad Request` | `VOUCHER_EXPIRED` | `Voucher code '{code}' has expired.` | Mã đã hết hạn |
| `400 Bad Request` | `VOUCHER_USAGE_LIMIT_EXCEEDED` | `Voucher code '{code}' has reached its total usage limit.` | Mã đã hết lượt tổng |
| `400 Bad Request` | `VOUCHER_USER_LIMIT_EXCEEDED` | `You have reached the usage limit for voucher '{code}'.` | Người mua đã dùng hết lượt |
| `400 Bad Request` | `VOUCHER_MIN_ORDER_NOT_MET` | `Order amount does not meet the minimum requirement for voucher '{code}'.` | Không đạt giá trị tối thiểu ở tầng áp dụng |
| `400 Bad Request` | `VOUCHER_SCOPE_MISMATCH` | `Voucher code '{code}' does not apply to any selected items in your cart.` | Sai phạm vi shop hoặc sản phẩm |
| `400 Bad Request` | `VOUCHER_STACKING_CONFLICT` | `Multiple system vouchers cannot be applied to the same order.` | Chọn nhiều hơn 1 mã toàn sàn |
| `400 Bad Request` | `SHOP_MULTIPLE_VOUCHERS_NOT_ALLOWED` | `Only one voucher per shop can be applied.` | Chọn cả mã sản phẩm và mã shop cho cùng 1 shop |
| `409 Conflict` | `SYSTEM_VOUCHER_NOT_ALLOWED_FOR_COD` | `Platform vouchers cannot be used with cash on delivery.` | Dùng mã toàn sàn khi thanh toán COD |

---

## 5. Kế hoạch Thực thi & Checklist Kiểm chứng (Pre-Code Plan & Checklist)

### 5.1 Các bước thực thi nghiệp vụ (Execution Flow Plan)
1. **Bước 1:** Lấy các món hàng từ giỏ.
2. **Bước 2:** Tính cước GHN theo từng shop.
3. **Bước 3:** Lưu báo giá vào cache với TTL 15 phút.
4. **Bước 4:** Trả về CheckoutQuoteResponse.

### 5.2 Checklist hoàn thành
- [x] **Pre-Code:** Đã đối soát code có sẵn trong CommerceService để tái sử dụng DTO/Enum/Naming.
- [x] **Pre-Code:** Tài liệu API nội bộ này đã được viết và lưu tại `docs/api/Orders/POST_CHECKOUTS_QUOTE.md`.
- [x] **Application:** Tầng Application và DTOs đã hoàn thiện.
- [x] **Api:** Thin Controller đã ghép cặp 1-to-1, trả DTO thuần.
- [x] **Tests:** Đã viết unit/integration tests bao phủ luồng chính và mã lỗi.
- [x] **Verify:** `dotnet build Commerce.sln -c Release` vượt qua 100% với 0 lỗi.
