# USER SERVICE - GET /api/v1/sellers/{id}/showcase

> **Feature / Use Case:** Seller — GetPublicSellerShowcase
> **Trạng thái:** ✅ VERIFIED
> **Ngày tạo:** 2026-12-01
> **Tác giả:** AI Agent
> **Mô tả chức năng:** Retrieves the public storefront showcase configuration for an approved and active seller shop.

---

## 1. Thông tin Định tuyến & RBAC (Routing & Authorization)
- **HTTP Method:** `GET`
- **Route Endpoint:** `/api/v1/sellers/{id:guid}/showcase`
- **Quyền hạn (RBAC Policy):** `AllowAnonymous`
- **Controller:** `User.Api/Controllers/Public/SellerController.cs`
- **Application Contract:** `User.Application/Services/Seller/ISellerService.cs`

---

## 2. Đầu vào & Quy chuẩn Validation (Input & Validation Schema)
- Route parameter `id` (`Guid`, non-empty; matches either `SellerProfile.Id` or `SellerProfile.UserId`).

---

## 3. Đầu ra & Hợp đồng DTO thuần (Response Contract - Pure DTO)
- **Vị trí file:** `User.Application/Services/Seller/SellerDtos.cs`
- **Tên C# Record:** `SellerShowcaseConfigDto`
- **Mã HTTP thành công:** `200 OK`

---

## 4. Ma trận Mã lỗi RFC 9110 (Error Matrix)

| HTTP Status | Error Code | Message (Sentence case) | Điều kiện kích hoạt (Trigger Condition) |
| :---: | :--- | :--- | :--- |
| `400 Bad Request` | `VAL_INVALID_INPUT` | `Seller or shop identifier is required.` | `id` is empty GUID |
| `404 Not Found` | `SELLER_NOT_FOUND` | `Seller shop was not found.` | Seller does not exist, is not approved, or owner account is inactive |

---

## 5. Checklist Kiểm chứng
- [x] **Pre-Code:** Tài liệu API nội bộ đã lập tại `docs/api/A_Active/User/Seller/GET_sellers_id_showcase.md`.
- [x] **Application:** `GetPublicSellerShowcaseAsync`.
- [x] **Api:** `SellerController.GetPublicSellerShowcase`.
- [x] **Tests:** Unit & controller tests pass 100%.
- [x] **Verify:** `dotnet build User.sln -c Release` và `dotnet test User.sln -c Release`.
