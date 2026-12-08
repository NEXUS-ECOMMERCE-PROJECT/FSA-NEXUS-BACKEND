# USER SERVICE - PUT /api/v1/sellers/showcase

> **Feature / Use Case:** Seller — UpdateSellerOwnShowcase
> **Trạng thái:** ✅ VERIFIED
> **Ngày tạo:** 2026-12-01
> **Tác giả:** AI Agent
> **Mô tả chức năng:** Saves and validates the storefront showcase configuration (auction banner, voucher spotlight, up to 6 pinned products/vouchers/auctions) for the authenticated seller.

---

## 1. Thông tin Định tuyến & RBAC (Routing & Authorization)
- **HTTP Method:** `PUT`
- **Route Endpoint:** `/api/v1/sellers/showcase`
- **Quyền hạn (RBAC Policy):** `RequireRole("seller", "admin")`
- **Quy tắc Sở hữu (Resource Ownership):** `currentUserId`
- **Controller:** `User.Api/Controllers/Public/SellerController.cs`
- **Application Contract:** `User.Application/Services/Seller/ISellerService.cs`

---

## 2. Đầu vào & Quy chuẩn Validation (Input & Validation Schema)
- **Vị trí file:** `User.Application/Services/Seller/SellerRequests.cs`
- **Tên C# Class:** `UpdateSellerShowcaseDto`
- `voucherSection.title`: tối đa 120 ký tự.
- `voucherSection.description`: tối đa 500 ký tự.
- `voucherSection.pinnedVouchers`: tối đa 6 voucher; badge hợp lệ: `NEW`, `HOT`, `LIMITED` hoặc `null`.
- `featuredSection.title`: tối đa 120 ký tự.
- `featuredSection.pinnedProducts`: tối đa 6 sản phẩm; badge hợp lệ: `SALE`, `PROMO`, `BESTSELLER`, `NEW`.
- `auctionSection.title`: tối đa 120 ký tự; `description`: tối đa 500 ký tự; `mode`: `AUTO_TODAY` hoặc `PINNED`; `pinnedAuctionIds`: tối đa 6 phiên đấu giá.

---

## 3. Đầu ra & Hợp đồng DTO thuần (Response Contract - Pure DTO)
- **Vị trí file:** `User.Application/Services/Seller/SellerDtos.cs`
- **Tên C# Record:** `SellerShowcaseConfigDto`
- **Mã HTTP thành công:** `200 OK`

---

## 4. Ma trận Mã lỗi RFC 9110 (Error Matrix)

| HTTP Status | Error Code | Message (Sentence case) | Điều kiện kích hoạt (Trigger Condition) |
| :---: | :--- | :--- | :--- |
| `400 Bad Request` | `VAL_INVALID_INPUT` | `At most 6 pinned products are allowed.` | Pinned items exceed 6 or invalid title/description/mode/badge |
| `401 Unauthorized` | `UNAUTHORIZED` | `Authentication is required.` | Missing bearer token |
| `403 Forbidden` | `USER_BANNED` | `User account has been banned.` | User account is banned |
| `403 Forbidden` | `SELLER_SUSPENDED` | `Seller shop is currently suspended.` | Seller profile is suspended |
| `403 Forbidden` | `SELLER_NOT_APPROVED` | `Seller profile is not approved yet.` | Seller profile is pending or rejected |
| `404 Not Found` | `SELLER_NOT_FOUND` | `Seller profile was not found for the current user.` | No seller profile associated with this account |

---

## 5. Checklist Kiểm chứng
- [x] **Pre-Code:** Tài liệu API nội bộ đã lập tại `docs/api/A_Active/User/Seller/PUT_sellers_showcase.md`.
- [x] **Persistence:** `SellerProfile.ShowcaseConfigJson` & `ShowcaseUpdatedAt` + migration.
- [x] **Application:** `UpdateSellerOwnShowcaseAsync` + AuditLog.
- [x] **Api:** `SellerController.UpdateSellerOwnShowcase` trả `SellerShowcaseConfigDto`.
- [x] **Tests:** Unit & controller tests pass 100%.
- [x] **Verify:** `dotnet build User.sln -c Release` và `dotnet test User.sln -c Release`.
