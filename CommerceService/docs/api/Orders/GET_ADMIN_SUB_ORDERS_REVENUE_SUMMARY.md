# COMMERCE SERVICE - GET /api/v1/admin/sub-orders/revenue-summary

> **Feature / Use Case:** Admin Sub-Orders Financial & Commission Revenue Summary
> **Trạng thái:** ✅ VERIFIED
> **Ngày tạo:** 2026-11-30
> **Tác giả:** AI Assistant (via `service-api-doc` skill)

---

## 1. Thông tin Định tuyến & RBAC (Routing & Authorization)
- **HTTP Method:** `GET`
- **Route Endpoint:** `/api/v1/admin/sub-orders/revenue-summary`
- **Quyền hạn (RBAC Policy):** Admin, Staff (`[RequireRole("admin", "staff")]`)
- **Quy tắc Sở hữu (Resource Ownership):** Quản trị viên và nhân viên sàn
- **Controller:** `Commerce.Api/Controllers/Public/OrdersController.cs`
- **Application Contract:** `Commerce.Application/Services/Order/IOrderService.cs`

---

## 2. Đầu vào & Quy chuẩn Validation (Input & Validation Schema)
### 2.1 Route Parameters & Query Parameters
| Tham số | Vị trí | Kiểu C# | Bắt buộc | Ràng buộc / Giới hạn | Ghi chú |
| :--- | :--- | :--- | :---: | :--- | :--- |
| `sellerId` | Query | `Guid?` | Không | UUIDv4 | Lọc theo shop |
| `buyerId` | Query | `Guid?` | Không | UUIDv4 | Lọc theo người mua |
| `status` | Query | `SubOrderStatus?` | Không | Enum | Lọc theo trạng thái đơn con |
| `paymentMethod` | Query | `PaymentMethod?` | Không | Enum | `Wallet`, `Cod`, `Stripe` |
| `isEscrowSettled` | Query | `bool?` | Không | Boolean | Đã quyết toán vào hệ thống hay chưa |
| `search` | Query | `string?` | Không | Case-insensitive | Tìm theo `SubOrderNo` hoặc `TrackingCode` |
| `fromDate` | Query | `DateTimeOffset?` | Không | ISO 8601 | Lọc từ ngày tạo |
| `toDate` | Query | `DateTimeOffset?` | Không | ISO 8601 | Lọc đến ngày tạo |

### 2.2 Request Body Record DTO
Không có.

---

## 3. Đầu ra & Hợp đồng DTO thuần (Response Contract - Pure DTO)
> **LƯU Ý:** CommerceService CHỈ trả về DTO thuần, KHÔNG bọc qua `ApiResponse<T>`. Vỏ envelope do Gateway tự động đóng gói tại biên.

- **Tên C# Record:** `AdminSubOrderRevenueSummaryResponse`
- **Mã HTTP thành công:** `200 OK`
- **JSON Response Body mẫu (Pure DTO - camelCase):**
```json
{
  "totalSubOrders": 12,
  "completedSubOrders": 8,
  "settledSubOrders": 7,
  "pendingSettlementSubOrders": 3,
  "totalItemsAmount": 2500000,
  "totalShippingFeeAmount": 280000,
  "totalSellerReceiveAmount": 2375000,
  "totalPlatformFeeAmount": 125000,
  "totalSystemDiscountAmount": 20000,
  "netPlatformRevenueAmount": 105000,
  "settledSellerWalletAmount": 2375000,
  "platformVoucherBuyerCount": 2,
  "platformVoucherUseCount": 3,
  "platformVoucherDiscountAmount": 20000
}
```

---

- `settledSellerWalletAmount`: Tổng tiền seller trên các đơn con đã hoàn tất, đã quyết toán và thanh toán qua Wallet hoặc Stripe. Tôn trọng bộ lọc đơn hiện có.
- `platformVoucherBuyerCount`, `platformVoucherUseCount`, `platformVoucherDiscountAmount`: Thống kê toàn sàn, không áp dụng bộ lọc đơn. Đếm người mua duy nhất, số bản ghi và tổng số tiền giảm từ `DiscountCodeUsage` còn ở trạng thái `Used` (1), với mã thuộc phạm vi `System` (0). Không tính giữ chỗ hoặc lượt đã giải phóng.

## 4. Ma trận Mã lỗi RFC 9110 (Error Matrix)

| HTTP Status | Error Code | Message (Sentence case) | Điều kiện kích hoạt (Trigger Condition) |
| :---: | :--- | :--- | :--- |
| `401 Unauthorized` | `UNAUTHORIZED` | `Authentication is required to access this resource.` | Thiếu danh tính người dùng |
| `403 Forbidden` | `FORBIDDEN` | `You do not have permission to access this resource.` | Không có vai trò `admin` hoặc `staff` |

---

## 5. Checklist hoàn thành
- [x] **Pre-Code:** Đối soát `SubOrder` và `AdminSubOrderFilterRequest`.
- [x] **Pre-Code:** Tài liệu API nội bộ này lưu tại `docs/api/Orders/GET_ADMIN_SUB_ORDERS_REVENUE_SUMMARY.md`.
- [x] **Application:** `IOrderService`, `OrderService`, `OrderRequests`, `OrderResponses`.
- [x] **Api:** `OrdersController.GetAdminSubOrderRevenueSummary`.
- [x] **Tests:** `AdminOrderQueryTests` đạt 100%.
- [x] **Verify:** `dotnet build Commerce.sln -c Release` & `dotnet test Commerce.sln -c Release` đạt 756 test. 13 test tích hợp PostgreSQL được bỏ qua trong môi trường kiểm tra này.
