# COMMERCE SERVICE - PATCH /api/v1/carts/me/items/{cartItemId}/variant

> **Feature / Use Case:** Change Product Variant in Cart
> **Trạng thái:** ✅ VERIFIED
> **Ngày tạo:** 2026-11-21
> **Tác giả:** AI Assistant (via `service-api-doc` skill)

---

## 1. Thông tin Định tuyến & RBAC (Routing & Authorization)
- **HTTP Method:** `PATCH`
- **Route Endpoint:** `/api/v1/carts/me/items/{cartItemId}/variant`
- **Quyền hạn (RBAC Policy):** Buyer (`[RequireRole("buyer", "seller", "admin", "staff")]`)
- **Quy tắc Sở hữu (Resource Ownership):** buyerId sở hữu giỏ
- **Controller:** `Commerce.Api/Controllers/Public/CartsController.cs`
- **Application Contract:** `Commerce.Application/Services/Cart/ICartService.cs`

---

## 2. Đầu vào & Quy chuẩn Validation (Input & Validation Schema)
### 2.1 Route Parameters & Query Parameters
| Tham số | Vị trí | Kiểu C# | Bắt buộc | Ràng buộc / Giới hạn | Ghi chú |
| :--- | :--- | :--- | :---: | :--- | :--- |
| `cartItemId` | Route | `Guid` | Có | UUIDv4 | ID món hàng |

### 2.2 Request Body Record DTO
- **Tên C# Record:** `ChangeCartItemVariantRequest`
- **Khai báo C# & DataAnnotations:**
```csharp
public sealed record ChangeCartItemVariantRequest(
    Guid NewSkuId
);
```

- **JSON Request Body mẫu (camelCase):**
```json
{
  "newSkuId": "52000000-0000-0000-0000-000000000002"
}
```

---

## 3. Đầu ra & Hợp đồng DTO thuần (Response Contract - Pure DTO)
> **LƯU Ý:** CommerceService CHỈ trả về DTO thuần hoặc `PagedData<T>`, KHÔNG bọc qua `ApiResponse<T>`. Vỏ envelope sẽ do Gateway tự động đóng gói tại biên.

- **Tên C# Record:** `CartDto`
- **Mã HTTP thành công:** `200 OK`
- **JSON Response Body mẫu (Pure DTO - camelCase):**
```json
{
  "id": "ca100000-0000-0000-0000-000000000001",
  "buyerId": "b0100000-0000-0000-0000-000000000001",
  "status": "Active",
  "itemCount": 1,
  "subtotalAmount": 1500000.0,
  "items": [{
    "id": "ca100000-0000-0000-0000-000000000002",
    "skuId": "52000000-0000-0000-0000-000000000002",
    "productId": "12000000-0000-0000-0000-000000000003",
    "sellerId": "53000000-0000-0000-0000-000000000004",
    "productName": "Shirt",
    "quantity": 2,
    "unitPriceSnapshot": 750000.0,
    "lineTotal": 1500000.0,
    "addedAt": "2026-11-21T05:50:00Z",
    "isAvailable": true,
    "disabledReason": null
  }],
  "lastActivityAt": "2026-11-21T06:00:00Z"
}
```

---

## 4. Ma trận Mã lỗi RFC 9110 (Error Matrix)

| HTTP Status | Error Code | Message (Sentence case) | Điều kiện kích hoạt (Trigger Condition) |
| :---: | :--- | :--- | :--- |
| `404 Not Found` | `CART_ITEM_NOT_FOUND` | `Cart item not found in the current cart.` | Món không có trong giỏ |
| `400 Bad Request` | `CATALOG_VARIANT_MISMATCH` | `New SKU does not belong to the same parent product.` | Biến thể không cùng sản phẩm |

---

| `400 Bad Request` | `CATALOG_SKU_INACTIVE` | `The requested product variant is unavailable or inactive.` | SKU đích không thể mua |
| `400 Bad Request` | `INSUFFICIENT_STOCK` | `The requested product variant does not have enough warehouse stock available.` | Kho không đáp ứng số lượng sau khi đổi hoặc gộp dòng |

## 5. Kế hoạch Thực thi & Checklist Kiểm chứng (Pre-Code Plan & Checklist)

### 5.1 Các bước thực thi nghiệp vụ (Execution Flow Plan)
1. **Bước 1:** Tra cứu SKU mới qua Catalog.
2. **Bước 2:** Xác minh cùng sản phẩm gốc.
3. **Bước 3:** Kiểm tra tồn kho cho số lượng cuối cùng. Nếu giỏ đã có SKU đích, tính tổng hai dòng theo giới hạn 99 sản phẩm mỗi dòng.
4. **Bước 4:** Cập nhật SKU và giá, gộp dòng khi trùng SKU rồi lưu giỏ và trả về `CartDto`.

### 5.2 Checklist hoàn thành
- [x] **Pre-Code:** Đã đối soát code có sẵn trong CommerceService để tái sử dụng DTO/Enum/Naming.
- [x] **Pre-Code:** Tài liệu API nội bộ này đã được viết và lưu tại `docs/api/Carts/PATCH_CARTS_ME_ITEMS_VARIANT.md`.
- [x] **Application:** Tầng Application và DTOs đã hoàn thiện.
- [x] **Api:** Thin Controller đã ghép cặp 1-to-1, trả DTO thuần.
- [x] **Tests:** Unit test kiểm tra đủ và thiếu tồn kho khi gộp dòng. Toàn bộ suite có 773 test đạt, 14 test được bỏ qua.
- [x] **Verify:** `dotnet build Commerce.sln -c Release` vượt qua 100% với 0 lỗi.
