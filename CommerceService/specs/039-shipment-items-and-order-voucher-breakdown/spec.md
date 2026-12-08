# Feature Specification: Order Financial Breakdown & Seller Settlement Transparency

**Feature Directory**: `specs/039-shipment-items-and-order-voucher-breakdown`  
**Feature Branch**: `039-shipment-items-and-order-voucher-breakdown`  
**Created**: 2026-11-27  
**Last Refined**: 2026-11-29  
**Status**: Ready for Planning & Implementation  
**Target Service**: `CommerceService` (Port `8003`, Database `commerce_db:5435`)  
**Scope**: Inward-Only (Commerce.Application Order DTOs, OrderService mapping, Financial Aggregation, Backward-compatible Contracts)  

---

## 1. Executive Summary & Codebase Baseline

### 1.1. Context & Demo 27/11 Retrospective
Buổi demo hệ thống ngày 27/11/2026 ghi nhận các phản hồi quan trọng từ ban kiểm thử và người dùng:
1. **Thiếu thông tin sản phẩm khi theo dõi vận chuyển**: Xem chi tiết đơn hàng vận chuyển không thấy danh sách sản phẩm.
2. **Thiếu mục giảm giá voucher và chi tiết tiền hàng ở Đơn mua của Buyer**: Khi buyer bấm xem lại chi tiết Master Order (`GET /api/v1/orders/{orderId}`), giao diện chỉ có tổng tiền thanh toán (`TotalAmount`) mà không hiển thị được tổng tiền hàng trước giảm, tổng cước vận chuyển GHN và tổng số tiền đã được giảm giá từ các voucher.
3. **Lỗi hiển thị màn hình Seller ("Sai trầm trọng tính toán tiền đơn hàng")**: Màn hình chi tiết SubOrder của người bán hiển thị số liệu gây khó hiểu (khách thanh toán 582.000 đ, voucher giảm 180.000 đ, nhưng thực nhận lại là 420.000 đ). Nguyên nhân cốt lõi: Backend `SubOrderDetailResponse` **chưa trả về các trường quyết toán của Shop** (`SellerReceiveAmount`, `PlatformFeeAmount`, `PlatformFeePercent`), khiến Frontend phải tự tính toán sai lệch hoặc hiển thị nhầm lẫn giữa dòng tiền của Buyer và dòng tiền của Seller.

### 1.2. Baseline Đã Hoàn Thành Trong Codebase (Commits `89494f6` & `cc4cf63`)
Trước khi bước vào đợt triển khai này, các thành viên trong nhóm đã sáp nhập vào nhánh `dev` một phần công việc:
- ✅ **Đã hoàn thành**: Thuộc tính `Items: List<SubOrderItemResponse>?` đã được bổ sung vào `ShipmentTimelineResponse`, `SubOrderShipmentInfo`, và `SubOrderSummaryResponse`. Logic mapping từ entity `SubOrder.Items` đã được tích hợp đầy đủ trong `GetShipmentTimelineAsync` và `GetShipmentTrackingAsync`.
- ✅ **Đã hoàn thành**: Thuộc tính `AppliedVouchers: List<AppliedVoucherDetail>?` đã được bổ sung vào `OrderResponse` và `SubOrderDetailResponse`, giải quyết việc liệt kê danh sách mã voucher áp dụng kèm số tiền giảm trừ chi tiết.

### 1.3. Trọng Tâm Tinh Chỉnh Của Spec 039 (Phần Còn Lại Cần Triển Khai)
Spec 039 sau khi tinh chỉnh tập trung giải quyết triệt để **2 lỗ hổng dữ liệu tài chính lớn nhất**:
1. **Tổng hợp tài chính Master Order (`OrderResponse`)**: Bổ sung `TotalItemsAmount`, `TotalShippingFeeAmount`, `TotalDiscountAmount` ở cấp độ đơn hàng tổng để Buyer xem lại chi tiết đơn mua có đầy đủ 4 chỉ số tài chính.
2. **Minh bạch tài chính quyết toán Shop (`SubOrderDetailResponse`)**: Bổ sung `SellerReceiveAmount`, `PlatformFeeAmount`, `PlatformFeePercent` (đã có sẵn trong database entity `SubOrder`) vào DTO chi tiết SubOrder để Frontend Seller Portal hiển thị tách biệt rõ ràng 2 khối: **"Khách thanh toán"** và **"Quyết toán cho Shop"**.
3. **Cấu hình dự phòng phí sàn (Platform Fee Hygiene)**: Đảm bảo cấu hình fallback `PlatformFee:DefaultPercent` đạt chuẩn 5.0% (thay vì 0.0% hoặc giá trị bất thường) khi hệ thống chưa có dữ liệu cấu hình trong Redis/Database.

---

## 2. User Scenarios & Acceptance Testing

### User Story 1 - Người mua Xem Tổng kết Tiền hàng & Giảm giá Đơn hàng Tổng (Priority: P1) 🎯 MVP

As a buyer reviewing my placed order details (`GET /api/v1/orders/{orderId}`),  
I need the response to include the high-level financial summary (`TotalItemsAmount`, `TotalShippingFeeAmount`, `TotalDiscountAmount`, `TotalAmount`),  
So that I can clearly see how much my items cost before discounts, how much shipping I paid, and total savings from all vouchers applied.

- **Independent Test**:
  1. Tạo đơn hàng gồm 2 shop:
     - Shop A: Tiền hàng 300.000 đ, phí ship 20.000 đ, voucher giảm 20.000 đ $\rightarrow$ Tiền đơn shop A = 300.000 đ.
     - Shop B: Tiền hàng 400.000 đ, phí ship 30.000 đ, voucher giảm 30.000 đ $\rightarrow$ Tiền đơn shop B = 400.000 đ.
  2. Tổng thanh toán: `TotalAmount` = 700.000 đ.
  3. Buyer gọi `GET /api/v1/orders/{orderId}`.
  4. Kiểm tra response trả về:
     - `totalItemsAmount`: 700.000 đ.
     - `totalShippingFeeAmount`: 50.000 đ.
     - `totalDiscountAmount`: 50.000 đ.
     - `totalAmount`: 700.000 đ.
     - Quan hệ bất biến: `totalAmount == totalItemsAmount + totalShippingFeeAmount - totalDiscountAmount`.
- **Acceptance Scenarios**:
  1. **Given** một Master Order có 1 hoặc nhiều SubOrders,  
     **When** buyer gọi `GET /api/v1/orders/{orderId}`,  
     **Then** `totalItemsAmount` bằng tổng `ItemsAmount` của tất cả SubOrders; `totalShippingFeeAmount` bằng tổng `ShippingFeeAmount` của tất cả SubOrders; `totalDiscountAmount` bằng tổng `ShopDiscountAmount + ProductDiscountAmount + SystemDiscountAmount` của tất cả SubOrders.
  2. **Given** một Master Order không áp dụng voucher nào,  
     **When** buyer gọi `GET /api/v1/orders/{orderId}`,  
     **Then** `totalDiscountAmount` trả về `0.0`, và `totalAmount == totalItemsAmount + totalShippingFeeAmount`.

---

### User Story 2 - Người bán Xem Minh bạch Số tiền Thực nhận & Phí sàn Trong Chi tiết Đơn con (Priority: P1) 🎯 MVP

As a seller reviewing sub-order details on Seller Portal (`GET /api/v1/sub-orders/{subOrderId}` or inside `OrderResponse.SubOrders`),  
I need the response to provide `SellerReceiveAmount`, `PlatformFeeAmount`, and `PlatformFeePercent`,  
So that the seller UI can display an unambiguous, professional payout card separated from the buyer payment card, eliminating demo confusion.

- **Independent Test**:
  1. Đơn hàng con có:
     - `ItemsAmount`: 600.000 đ.
     - `ShippingFeeAmount`: 32.000 đ (khách trả cho GHN).
     - `ShopDiscountAmount`: 0 đ.
     - `SystemDiscountAmount`: 50.000 đ (voucher sàn tài trợ).
     - `PlatformFeePercent`: 5.0%.
     - `PlatformFeeAmount`: 30.000 đ (5% của netSeller 600.000 đ).
     - `SellerReceiveAmount`: 570.000 đ (Shop thực nhận vào ví).
     - `TotalAmount` (Khách trả): 582.000 đ (600.000 - 50.000 + 32.000).
  2. Người bán gọi `GET /api/v1/sub-orders/{subOrderId}`.
  3. Kiểm tra response có đủ 3 trường:
     - `sellerReceiveAmount`: 570.000 đ.
     - `platformFeeAmount`: 30.000 đ.
     - `platformFeePercent`: 5.0.
  4. Frontend Seller hiển thị 2 khối rõ ràng:
     - **Khối A (Khách thanh toán)**: Tiền hàng 600.000 đ + Phí ship 32.000 đ - Voucher sàn 50.000 đ = 582.000 đ.
     - **Khối B (Shop thực nhận)**: Doanh thu 600.000 đ - Phí sàn 5% (30.000 đ) = Thực nhận ví Shop 570.000 đ.
- **Acceptance Scenarios**:
  1. **Given** một SubOrder được lưu trong database với `SellerReceiveAmount`, `PlatformFeeAmount`, `PlatformFeePercent`,  
     **When** gọi `GET /api/v1/sub-orders/{subOrderId}` hoặc xem danh sách `subOrders` trong `GET /api/v1/orders/{orderId}`,  
     **Then** response trả về đầy đủ `sellerReceiveAmount`, `platformFeeAmount`, `platformFeePercent` khớp với entity trong DB.
  2. **Given** một đơn hàng cũ được tạo trước khi có snapshot tỷ lệ phí (`PlatformFeePercent == null`),  
     **When** gọi `GET /api/v1/sub-orders/{subOrderId}`,  
     **Then** `platformFeePercent` trả về `null` an toàn mà không gây lỗi serialize.

---

### User Story 3 - Chuẩn hóa Cấu hình Phí sàn Mặc định 5.0% (Priority: P2)

As a system administrator and commerce developer,  
I need the default fallback platform fee rate to be configured at 5.0% across configuration files and service fallbacks,  
So that whenever Redis cache and `SystemSettings` database records are cold or empty, newly calculated orders default to the standard 5.0% fee rather than 0% or arbitrary rates.

- **Acceptance Scenarios**:
  1. **Given** Redis cache trống và bảng `SystemSettings` chưa có bản ghi `PLATFORM_FEE_PERCENT`,  
     **When** dịch vụ tính phí sàn cho đơn hàng mới qua `GetActivePlatformMarkupPercentAsync`,  
     **Then** tỷ lệ phí sàn mặc định trả về giá trị cấu hình `PlatformFee:DefaultPercent` (5.0%) thay vì 0%.

---

### User Story 4 - Đảm bảo Hồi quy cho Danh sách Sản phẩm Vận chuyển (Priority: P2 - Regression Guard)

As a QA engineer,  
I need automated regression tests verifying that `ShipmentTimelineResponse` and `SubOrderShipmentInfo` continue returning complete `items` lists,  
So that recent team contributions in commits `89494f6` and `cc4cf63` remain fully verified and protected from regression.

- **Acceptance Scenarios**:
  1. **Given** SubOrder có các line items,  
     **When** gọi `GetShipmentTimelineAsync` và `GetShipmentTrackingAsync`,  
     **Then** trường `items` không bao giờ bị null hoặc rỗng, chứa đúng `skuId`, `productName`, `quantity`, `unitPrice`.

---

## 3. Requirements

### 3.1. Functional Requirements

- **FR-001**: Hệ thống BẮT BUỘC bổ sung 3 trường tổng kết tài chính vào `OrderResponse` (`Commerce.Application/Services/Order/OrderResponses.cs`):
  - `decimal TotalItemsAmount`: Tổng tiền hàng gốc của tất cả SubOrders thuộc đơn.
  - `decimal TotalShippingFeeAmount`: Tổng phí vận chuyển GHN của tất cả SubOrders.
  - `decimal TotalDiscountAmount`: Tổng số tiền giảm giá từ tất cả các nguồn (Product, Shop, Platform voucher).
- **FR-002**: Tại `OrderService.GetOrderDetailAsync`, hệ thống BẮT BUỘC tính toán:
  ```csharp
  var totalItemsAmount = order.SubOrders.Sum(s => s.ItemsAmount);
  var totalShippingFeeAmount = order.SubOrders.Sum(s => s.ShippingFeeAmount);
  var totalDiscountAmount = order.SubOrders.Sum(s => s.ShopDiscountAmount + s.ProductDiscountAmount + s.SystemDiscountAmount);
  ```
- **FR-003**: Hệ thống BẮT BUỘC đảm bảo quan hệ bất biến tài chính ở cấp độ đơn hàng tổng:
  $$\text{TotalAmount} = \text{TotalItemsAmount} + \text{TotalShippingFeeAmount} - \text{TotalDiscountAmount}$$
- **FR-004**: Hệ thống BẮT BUỘC bổ sung 3 trường quyết toán người bán vào `SubOrderDetailResponse`:
  - `decimal SellerReceiveAmount`: Số tiền shop thực nhận vào ví khi đơn hoàn tất.
  - `decimal PlatformFeeAmount`: Số tiền phí sàn trích thu từ shop.
  - `decimal? PlatformFeePercent`: Tỷ lệ phần trăm phí sàn áp dụng cho đơn (ví dụ 5.0).
- **FR-005**: Tại `OrderService.cs`, cả hai phương thức `GetOrderDetailAsync` (khi map danh sách SubOrders) và `GetSubOrderDetailAsync` BẮT BUỘC ánh xạ trực tiếp `so.SellerReceiveAmount`, `so.PlatformFeeAmount`, `so.PlatformFeePercent` từ entity `SubOrder` vào `SubOrderDetailResponse`.
- **FR-006**: Cấu hình fallback `PlatformFee:DefaultPercent` trong `appsettings.json` và code fallback BẮT BUỘC thiết lập mức chuẩn 5.0%.
- **FR-007**: Tất cả các trường mới thêm vào DTOs BẮT BUỘC có default value (`= 0m` hoặc `= null`) để đảm bảo 100% tương thích ngược (Backward Compatibility) với các constructor hiện hữu và serialization.

### 3.2. Non-Functional & Quality Requirements

- **NFR-001 (Zero Compiler Warning)**: Biên dịch toàn bộ giải pháp `Commerce.sln` dưới cấu hình `Release` đạt **0 Error, 0 Warning**.
- **NFR-002 (Test Pass Rate)**: 100% unit tests hiện hữu (723+ tests) và các unit test mới bổ sung cho Spec 039 đều chạy thành công.
- **NFR-003 (Pure DTO Standards)**: Tuân thủ quy chuẩn Thin Controller và Pure DTO, không bọc dữ liệu trong `ApiResponse<T>`, không sử dụng ResultFilter.
- **NFR-004 (English Sentence-Case Errors)**: Toàn bộ thông báo ngoại lệ tuân thủ quy chuẩn tiếng Anh sentence-case và mã lỗi SCREAMING_SNAKE_CASE.

---

## 4. Contract Specifications

### 4.1. Contract: `GET /api/v1/orders/{orderId}` (`OrderResponse`)

```json
{
  "id": "11112222-3333-4444-5555-666677778888",
  "orderNo": "ORD-11112222",
  "buyerId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "status": "Paid",
  "totalItemsAmount": 700000.0,
  "totalShippingFeeAmount": 50000.0,
  "totalDiscountAmount": 50000.0,
  "totalAmount": 700000.0,
  "paymentDeadlineAt": "2026-11-27T15:00:00Z",
  "createdAt": "2026-11-27T14:15:00Z",
  "appliedVouchers": [
    {
      "code": "SAN50K",
      "scopeType": "System",
      "ownerSellerId": null,
      "discountAmount": 50000.0
    }
  ],
  "subOrders": [
    {
      "subOrderId": "80e7381a-7c95-4243-ad13-9afd950115b9",
      "subOrderNo": "SUB-20261127-80E738",
      "orderId": "11112222-3333-4444-5555-666677778888",
      "buyerId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "sellerId": "7b8c9d0e-1f2a-3b4c-5d6e-7f8a9b0c1d2e",
      "shopName": "Nexus Official Store",
      "status": "Confirmed",
      "paymentMethod": "Wallet",
      "itemsAmount": 600000.0,
      "productDiscountAmount": 0.0,
      "shopDiscountAmount": 0.0,
      "systemDiscountAmount": 50000.0,
      "discountAmount": 50000.0,
      "shippingFeeAmount": 32000.0,
      "totalAmount": 582000.0,
      "sellerReceiveAmount": 570000.0,
      "platformFeeAmount": 30000.0,
      "platformFeePercent": 5.0,
      "carrierCode": "GHN",
      "trackingCode": "GHNSGN1029384",
      "shipmentPendingCreation": false,
      "labelPrintUrl": "https://print.ghn.vn/order/GHNSGN1029384",
      "createdAt": "2026-11-27T14:15:00Z",
      "items": [
        {
          "orderItemId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
          "productId": "12345678-1234-1234-1234-123456789012",
          "skuId": "87654321-4321-4321-4321-210987654321",
          "productName": "Gối ôm công thái học Nexus",
          "skuCode": "GOI-CTH-XN",
          "quantity": 3,
          "unitPrice": 200000.0,
          "lineTotal": 600000.0,
          "unitPriceAfterDiscount": null
        }
      ],
      "appliedVouchers": [
        {
          "code": "SAN50K",
          "scopeType": "System",
          "ownerSellerId": null,
          "discountAmount": 50000.0
        }
      ]
    }
  ]
}
```

### 4.2. Contract: `GET /api/v1/sub-orders/{subOrderId}` (`SubOrderDetailResponse`)

```json
{
  "subOrderId": "80e7381a-7c95-4243-ad13-9afd950115b9",
  "subOrderNo": "SUB-20261127-80E738",
  "orderId": "11112222-3333-4444-5555-666677778888",
  "buyerId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "sellerId": "7b8c9d0e-1f2a-3b4c-5d6e-7f8a9b0c1d2e",
  "shopName": "Nexus Official Store",
  "status": "Confirmed",
  "paymentMethod": "Wallet",
  "itemsAmount": 600000.0,
  "productDiscountAmount": 0.0,
  "shopDiscountAmount": 0.0,
  "systemDiscountAmount": 50000.0,
  "discountAmount": 50000.0,
  "shippingFeeAmount": 32000.0,
  "totalAmount": 582000.0,
  "sellerReceiveAmount": 570000.0,
  "platformFeeAmount": 30000.0,
  "platformFeePercent": 5.0,
  "carrierCode": "GHN",
  "trackingCode": "GHNSGN1029384",
  "shipmentPendingCreation": false,
  "labelPrintUrl": "https://print.ghn.vn/order/GHNSGN1029384",
  "createdAt": "2026-11-27T14:15:00Z",
  "items": [ ... ],
  "appliedVouchers": [ ... ]
}
```

### 4.3. Hướng dẫn Hiển thị Frontend (Seller Portal Financial Cards)
Với payload của `SubOrderDetailResponse`, Frontend phân tách 2 khối giao diện độc lập:
- **Khối 1: Khách thanh toán (Buyer Payment)**:
  - Tiền hàng (`itemsAmount`): `600.000 đ`
  - Phí vận chuyển GHN (`shippingFeeAmount`): `+ 32.000 đ`
  - Giảm giá voucher (`discountAmount`): `- 50.000 đ`
  - **Tổng khách thanh toán (`totalAmount`)**: `582.000 đ`
- **Khối 2: Quyết toán cho Shop (Seller Payout Breakdown)**:
  - Doanh thu hàng (`itemsAmount - shopDiscountAmount`): `600.000 đ`
  - Phí hoa hồng sàn (`platformFeePercent` = 5.0%): `- 30.000 đ` (`platformFeeAmount`)
  - **Thực nhận ví người bán (`sellerReceiveAmount`)**: `570.000 đ`
  - *Ghi chú giải thích cho Shop: Khoản voucher sàn tài trợ 50.000 đ do Nexus chi trả, không trừ vào tiền của Shop.*

---

## 5. Verification Checklist & Success Criteria

1. **Biên dịch**: `dotnet build Commerce.sln -c Release` thành công 100% với 0 cảnh báo và 0 lỗi.
2. **Kiểm thử tự động**:
   - `OrderFinancialAggregationTests.cs`: Tạo đơn hàng có nhiều sub-orders và voucher, kiểm tra `OrderResponse` có `TotalItemsAmount`, `TotalShippingFeeAmount`, `TotalDiscountAmount` khớp 100% với tổng các đơn con.
   - `SubOrderSettlementDetailTests.cs`: Kiểm tra `GetSubOrderDetailAsync` trả về chính xác `SellerReceiveAmount`, `PlatformFeeAmount`, `PlatformFeePercent`.
   - Toàn bộ suite kiểm thử `dotnet test tests/Commerce.UnitTests/Commerce.UnitTests.csproj -c Release` đạt 100% Pass (723+ tests).
3. **Tuân thủ quy chuẩn**:
   - Inward-Only 100%: Không trỏ ra ngoài repo.
   - Clean Architecture: DTOs thuộc `Commerce.Application`, logic mapping trong `OrderService.cs`.
   - Backward Compatibility: Có giá trị mặc định cho các tham số mới của records.
