# USER SERVICE - GET /api/v1/sellers/showcase

> **Feature / Use Case:** Seller — GetSellerOwnShowcase
> **Trạng thái:** ✅ VERIFIED
> **Ngày tạo:** 2026-12-01
> **Tác giả:** AI Agent
> **Mô tả chức năng:** Retrieves the storefront showcase configuration (auction banner, voucher spotlight, pinned products) for the authenticated seller. Returns default empty configuration when the seller has not saved a custom layout yet.

---

## 1. Thông tin Định tuyến & RBAC (Routing & Authorization)
- **HTTP Method:** `GET`
- **Route Endpoint:** `/api/v1/sellers/showcase`
- **Quyền hạn (RBAC Policy):** `RequireRole("seller", "admin")`
- **Quy tắc Sở hữu (Resource Ownership):** `currentUserId`
- **Controller:** `User.Api/Controllers/Public/SellerController.cs`
- **Application Contract:** `User.Application/Services/Seller/ISellerService.cs`

---

## 2. Đầu vào & Quy chuẩn Validation (Input & Validation Schema)
- Identity extracted via `HttpContext.GetUserId()`.

---

## 3. Đầu ra & Hợp đồng DTO thuần (Response Contract - Pure DTO)
- **Vị trí file:** `User.Application/Services/Seller/SellerDtos.cs`
- **Tên C# Record:** `SellerShowcaseConfigDto`
- **Mã HTTP thành công:** `200 OK`

---

## 4. Ma trận Mã lỗi RFC 9110 (Error Matrix)

| HTTP Status | Error Code | Message (Sentence case) | Điều kiện kích hoạt (Trigger Condition) |
| :---: | :--- | :--- | :--- |
| `401 Unauthorized` | `UNAUTHORIZED` | `Authentication is required.` | Missing bearer token |
| `403 Forbidden` | `FORBIDDEN` | `You do not have permission to access or modify this resource.` | User does not hold seller or admin role |
| `404 Not Found` | `SELLER_NOT_FOUND` | `Seller profile was not found for the current user.` | No seller profile associated with this account |

---

## 5. Checklist Kiểm chứng
- [x] **Pre-Code:** Tài liệu API nội bộ đã lập tại `docs/api/A_Active/User/Seller/GET_sellers_showcase.md`.
- [x] **Persistence:** `SellerProfile.ShowcaseConfigJson` & `ShowcaseUpdatedAt` + migration.
- [x] **Application:** `GetSellerOwnShowcaseAsync` trong `ISellerService` / `SellerService`.
- [x] **Api:** `SellerController.GetSellerOwnShowcase` trả `SellerShowcaseConfigDto`.
- [x] **Tests:** Unit & controller tests pass 100%.
- [x] **Verify:** `dotnet build User.sln -c Release` và `dotnet test User.sln -c Release`.
