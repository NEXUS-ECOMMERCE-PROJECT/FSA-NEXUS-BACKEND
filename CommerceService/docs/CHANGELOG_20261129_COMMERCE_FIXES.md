# Ghi nhận thay đổi CommerceService ngày 29/11/2026

Tài liệu này tổng hợp các thay đổi đã thực hiện tại CommerceService nhằm khắc phục các phản hồi sau buổi demo ngày 27/11/2026 (thuộc phạm vi Spec 038 và Spec 039), hoàn thiện luồng xác nhận/từ chối đơn con của người bán và minh bạch hóa toàn bộ dữ liệu tài chính cho người mua và người bán.

## 1. Bổ sung endpoint xác nhận và từ chối đơn hàng con trực tiếp (Spec 038)

Trước đây, hệ thống chỉ hỗ trợ xác nhận/từ chối ở cấp đơn hàng tổng (`POST /api/v1/orders/{orderId}/accept` và `POST /api/v1/orders/{orderId}/reject`), gây lỗi cho Frontend Seller Portal khi thao tác trên từng đơn con (`subOrderId`) của shop mình.

Các thay đổi đã triển khai:
- Bổ sung 2 endpoint trực tiếp chuẩn RESTful tại `Commerce.Api/Controllers/Public/OrdersController.cs`:
  - `POST /api/v1/sub-orders/{subOrderId}/accept`
  - `POST /api/v1/sub-orders/{subOrderId}/reject`
- Trong `Commerce.Application/Services/Order/OrderService.cs`:
  - Thêm phương thức tra cứu linh hoạt `FindSubOrderForSellerAsync`, tự động nhận diện `targetSubOrderId` từ route đơn con, hoặc nhận diện qua route đơn cha kèm `SubOrderId` tùy chọn trong body request để đảm bảo tương thích ngược 100%.
  - Triển khai `SellerAcceptSubOrderDirectAsync` và `SellerRejectSubOrderDirectAsync`, tạo vận đơn GHN tự động khi người bán xác nhận đơn, chuyển trạng thái sang `Confirmed`, và hoàn trả tồn kho/hủy vận đơn nếu từ chối đơn.
  - Chuẩn hóa Pure DTOs trả về: `SellerAcceptOrderResponse` và `SellerRejectOrderResponse`.
- Bổ sung tài liệu API: `docs/api/Orders/POST_SUB_ORDERS_ACCEPT.md` và `docs/api/Orders/POST_SUB_ORDERS_REJECT.md`.

## 2. Bổ sung tổng hợp tài chính Master Order cho Người mua (Spec 039 - US1)

Endpoint xem chi tiết đơn mua `GET /api/v1/orders/{orderId}` trước đây chỉ trả về `TotalAmount` và danh sách đơn con, thiếu các trường tổng kết tài chính cấp đơn hàng tổng khiến người mua không theo dõi được cơ cấu tiền hàng và quyền lợi voucher.

Các thay đổi đã triển khai:
- Trong `Commerce.Application/Services/Order/OrderResponses.cs`, bổ sung vào `OrderResponse`:
  - `TotalItemsAmount`: Tổng tiền hàng gốc của tất cả các shop trước khi giảm trừ.
  - `TotalShippingFeeAmount`: Tổng cước vận chuyển GHN của tất cả các shop.
  - `TotalDiscountAmount`: Tổng số tiền giảm giá từ toàn bộ voucher (Shop, Sản phẩm, Sàn).
- Trong `Commerce.Application/Services/Order/OrderService.cs` (`GetOrderDetailAsync`):
  - Tính toán động qua LINQ aggregation trên `order.SubOrders`:
    $$\text{TotalAmount} = \text{TotalItemsAmount} + \text{TotalShippingFeeAmount} - \text{TotalDiscountAmount}$$
  - Đảm bảo không cần migration database, triệt tiêu nguy cơ bất đồng bộ số liệu và giữ trọn vẹn $O(N)$ thời gian xử lý.
- Cập nhật tài liệu API: `docs/api/Orders/GET_ORDERS_DETAIL.md`.

## 3. Minh bạch tài chính quyết toán cho Shop trong chi tiết SubOrder (Spec 039 - US2)

Khắc phục phản hồi demo: *"Sai trầm trọng tính toán tiền đơn hàng"* (ví dụ: Khách thanh toán 582.000 đ, voucher sàn giảm 50.000 đ, nhưng Shop bị hiểu lầm là chịu giảm giá). Nguyên nhân do `SubOrderDetailResponse` trước đây thiếu thông tin quyết toán, khiến Frontend phải tự suy đoán công thức dẫn đến hiển thị sai lệch.

Các thay đổi đã triển khai:
- Trong `Commerce.Application/Services/Order/OrderResponses.cs`, bổ sung vào `SubOrderDetailResponse`:
  - `SellerReceiveAmount`: Số tiền shop thực nhận vào ví sau khi trừ phí hoa hồng sàn.
  - `PlatformFeeAmount`: Số tiền phí hoa hồng nền tảng Nexus trích thu (5%).
  - `PlatformFeePercent`: Tỷ lệ phần trăm hoa hồng sàn đã chốt (5.0%).
- Trong `Commerce.Application/Services/Order/OrderService.cs`:
  - Ánh xạ trực tiếp từ entity `SubOrder` vào `SubOrderDetailResponse` trong cả `GetOrderDetailAsync` (danh sách sub-orders của đơn cha) và `GetSubOrderDetailAsync`.
  - Giúp Frontend Seller Portal phân tách rõ ràng 2 khối giao diện độc lập:
    - **Khối 1 (Khách thanh toán)**: Tiền hàng (600k) + Phí ship (32k) - Giảm giá (50k) = Tổng khách trả (582k).
    - **Khối 2 (Shop thực nhận)**: Tiền hàng (600k) - Giảm giá shop (0k) - Phí sàn 5% (30k) = Thực nhận ví Shop (570k). Khoản voucher sàn 50k do Nexus tài trợ, không trừ vào tiền của Shop.
- Cập nhật tài liệu API: `docs/api/Orders/GET_SUB_ORDERS_DETAIL.md`.

## 4. Chuẩn hóa cấu hình dự phòng Phí sàn (Spec 039 - US3)

Cấu hình fallback `PlatformFee:DefaultPercent` đã được chuẩn hóa ở mức 5.0% trong `appsettings.json`, `Commerce.Api/appsettings.json`, và `Commerce.Api/appsettings.example.json` để bảo đảm tính ổn định hệ thống.

## 5. Kết quả kiểm chứng tự động

1. **Bộ kiểm thử tự động mới**:
   - Bổ sung `tests/Commerce.UnitTests/Application/OrderFinancialAggregationTests.cs` (4 test cases) kiểm thử toàn diện tính toán tổng tài chính, kiểm tra đẳng thức kế toán bất biến, và bảo toàn doanh thu người bán khi có voucher sàn.
2. **Lệnh kiểm chứng Release**:
   ```bash
   dotnet build Commerce.sln -c Release
   dotnet test tests/Commerce.UnitTests/Commerce.UnitTests.csproj -c Release
   ```
3. **Kết quả**:
   - `dotnet build Commerce.sln -c Release`: **0 Warning(s), 0 Error(s)**.
   - `dotnet test tests/Commerce.UnitTests/Commerce.UnitTests.csproj -c Release`: **727 Passed, 0 Failed, 13 Skipped (100% Pass Rate)**.
