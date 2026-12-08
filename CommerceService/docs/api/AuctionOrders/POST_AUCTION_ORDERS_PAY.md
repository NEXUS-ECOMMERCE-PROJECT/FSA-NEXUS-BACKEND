# COMMERCE SERVICE - POST /api/v1/auction-orders/{auctionOrderId}/pay

> **Feature / Use Case:** Pay Auction Order via Nexus Wallet or Stripe
> **Trạng thái:** Đang kiểm thử
> **Ngày tạo:** 2026-11-21
> **Tác giả:** AI Assistant (via `service-api-doc` skill)

---

## 1. Thông tin Định tuyến & RBAC (Routing & Authorization)
- **HTTP Method:** `POST`
- **Route Endpoint:** `/api/v1/auction-orders/{auctionOrderId}/pay`
- **Quyền hạn (RBAC Policy):** Buyer, Admin, Staff (`[RequireRole("buyer", "admin", "staff")]`)
- **Quy tắc Sở hữu (Resource Ownership):** Winner sở hữu đơn đấu giá
- **Controller:** `Commerce.Api/Controllers/Public/AuctionOrdersController.cs`
- **Application Contract:** `Commerce.Application/Services/AuctionOrder/IAuctionOrderService.cs`

---

## 2. Đầu vào & Quy chuẩn Validation (Input & Validation Schema)
### 2.1 Route Parameters & Query Parameters
| Tham số | Vị trí | Kiểu C# | Bắt buộc | Ràng buộc / Giới hạn | Ghi chú |
| :--- | :--- | :--- | :---: | :--- | :--- |
| `auctionOrderId` | Route | `Guid` | Có | UUIDv4 | ID đơn đấu giá |
| `paymentMethod` | Query | enum | Không | `Wallet` hoặc `Stripe` | Mặc định Wallet |

### 2.2 Request Body Record DTO
Không có (Phương thức không yêu cầu body payload).

---

## 3. Đầu ra & Hợp đồng DTO thuần (Response Contract - Pure DTO)
> **LƯU Ý:** CommerceService CHỈ trả về DTO thuần hoặc `PagedData<T>`, KHÔNG bọc qua `ApiResponse<T>`. Vỏ envelope sẽ do Gateway tự động đóng gói tại biên.

- **Tên C# Record:** `PayAuctionOrderResponse`
- **Mã HTTP thành công:** `200 OK`
- **JSON Response Body mẫu (Pure DTO - camelCase):**
```json
{
  "orderId": "7b8c9d0e-1f2a-3b4c-5d6e-7f8a9b0c1d2e",
  "status": "Paid",
  "paidAt": "2026-11-21T06:00:00Z"
}
```

---

## 4. Ma trận Mã lỗi RFC 9110 (Error Matrix)

| HTTP Status | Error Code | Message (Sentence case) | Điều kiện kích hoạt (Trigger Condition) |
| :---: | :--- | :--- | :--- |
| `400 Bad Request` | `INSUFFICIENT_WALLET_BALANCE` | `Insufficient balance to complete payment.` | Ví không đủ tiền |

---

## 5. Kế hoạch Thực thi & Checklist Kiểm chứng (Pre-Code Plan & Checklist)

### 5.1 Các bước thực thi nghiệp vụ (Execution Flow Plan)
1. **Bước 1:** Khấu trừ tiền hàng còn lại và cước ship qua WalletService.
2. **Bước 2:** Chuyển đơn sang Paid, kích hoạt hạn 24h cho Seller duyệt.
3. **Bước 3:** Gửi thông báo sang AuctionService.
4. **Bước 4:** Trả về 200 OK.

### 5.2 Checklist hoàn thành
- [x] **Pre-Code:** Đã đối soát code có sẵn trong CommerceService để tái sử dụng DTO/Enum/Naming.
- [x] **Pre-Code:** Tài liệu API nội bộ này đã được viết và lưu tại `docs/api/AuctionOrders/POST_AUCTION_ORDERS_PAY.md`.
- [x] **Application:** Tầng Application và DTOs đã hoàn thiện.
- [x] **Api:** Thin Controller đã ghép cặp 1-to-1, trả DTO thuần.
- [x] **Tests:** Đã viết unit/integration tests bao phủ luồng chính và mã lỗi.
- [x] **Verify:** `dotnet build Commerce.sln -c Release` vượt qua 100% với 0 lỗi.

Stripe trả `PendingPayment` và `paymentUrl` trong khi chờ thanh toán. `paidAt` và `sellerRespondDeadlineAt` chỉ có giá trị sau khi Wallet xác nhận giao dịch. Commerce đối chiếu mã giao dịch, số tiền và đơn trước khi báo Paid cho Auction. Nếu đang xử lý hủy hoặc Wallet chưa xác nhận kết quả, có thể trả 409. Lỗi mất kết nối với cổng thanh toán trả 503.
