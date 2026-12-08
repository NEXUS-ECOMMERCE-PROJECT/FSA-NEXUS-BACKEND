# Kịch bản Demo Hệ thống Nexus — 2 Luồng Chính (Buôn bán thường & Đấu giá)

Tài liệu này tóm tắt từng bước thao tác thực tế cho buổi demo ngày mai, chia rõ theo 2 luồng chính của hệ thống: **Buôn bán thường (E-Commerce)** và **Đấu giá trực tuyến (Auction)**.

---

## Flow 1: Luồng Buôn bán thường (E-Commerce)

### Bước 1: Đăng ký & Duyệt gian hàng (Seller → Staff)
1. **Seller** đăng ký tài khoản vào hệ thống và nộp đơn đăng ký mở gian hàng (điền thông tin shop, địa chỉ lấy hàng GHN).
2. **Staff** đăng nhập trang quản trị, mở danh sách đơn đăng ký gian hàng, kiểm tra thông tin và bấm **Duyệt**.
3. Tài khoản được kích hoạt quyền Seller để bắt đầu đăng bán sản phẩm.

### Bước 2: Tạo & Duyệt sản phẩm (Seller → Staff)
1. **Seller** vào kênh người bán, tạo sản phẩm mới (thông tin chung, danh mục, hình ảnh, các biến thể SKU và số lượng tồn kho).
2. Seller có thể chọn **Lưu bản nháp** để chỉnh sửa sau hoặc bấm **Gửi duyệt** để chuyển sang hàng chờ của Staff.
3. **Staff** kiểm duyệt sản phẩm và bấm **Duyệt** để sản phẩm hiển thị công khai trên sàn.

### Bước 3: Mua hàng, Áp Voucher & Thanh toán (Buyer)
1. **Buyer** xem chi tiết sản phẩm, chọn biến thể (SKU), số lượng và bấm **Thêm vào giỏ hàng** hoặc **Mua ngay**.
2. Tại màn hình thanh toán (Checkout): Buyer chọn/nhập địa chỉ nhận hàng (tính phí ship GHN), chọn **Voucher** giảm giá (nếu có) và xác nhận thanh toán bằng **Ví Nexus**.
3. Hệ thống trừ tiền trong ví Buyer và tạo đơn hàng ở trạng thái chờ Seller xác nhận.

### Bước 4: Xác nhận giao hàng, GHN vận chuyển & Hoàn thành đơn (Seller → GHN → Buyer)
1. **Seller** vào danh sách đơn bán, bấm **Xác nhận đơn & Tạo vận đơn GHN**.
2. **GHN** tiếp nhận và cập nhật trạng thái giao hàng cho tới khi giao thành công.
3. Đơn hàng chuyển sang **Hoàn thành**: hệ thống đối soát dòng tiền — tiền hàng (sau khi trừ phí hoa hồng sàn về **ví hệ thống**) được giải ngân vào **ví Seller**.

---

## Flow 2: Luồng Đấu giá trực tuyến (Auction)

### Bước 1: Tạo phiên & Kiểm duyệt (Seller → Staff)
1. **Seller** (điểm uy tín $\ge 60$) chọn sản phẩm đấu giá, thiết lập giá khởi điểm, bước giá, giá sàn bí mật / giá mua ngay (tùy chọn) và lịch bắt đầu – kết thúc (tối đa 7 ngày).
2. Sản phẩm bị khóa (`InAuction`), phiên ở trạng thái **Chờ duyệt (`PendingApproval`)**.
3. **Staff** vào mục Giám sát đấu giá kiểm tra và bấm **Duyệt phiên** → phiên chuyển sang **Sắp diễn ra (`Scheduled`)**.

### Bước 2: Đóng cọc & Đặt giá / Mua ngay (Buyer)
1. Khi phiên đang `Scheduled` hoặc `Running`, **Buyer** vào phòng đấu giá, xem bảng tỷ lệ cọc theo điểm uy tín (`5% / 10% / 15% / 20%`, tối thiểu `50.000đ`) và bấm **Đặt cọc để tham gia** (tiền được tạm khóa trong Ví Nexus).
2. Tới giờ mở bán, phiên tự chuyển sang **Đang diễn ra (`Running`)**:
   - **Đặt giá:** Lượt đặt giá đầu tiên tối thiểu bằng **Giá khởi điểm + 1 Bước giá**; các lượt sau tăng ít nhất 1 bước giá. Nếu có người đặt giá trong 5 phút cuối, phiên tự gia hạn thêm 5 phút (tối đa 10 lần).
   - **Mua ngay (Buy Now):** Buyer có thể bấm Mua ngay để khóa đủ tiền hàng và kết thúc phiên ngay lập tức.

### Bước 3: Kết thúc phiên & Xử lý kết quả (`Ended`)
- **Trường hợp đạt giá sàn:** Hệ thống chốt **Hạng 1 (Người thắng)**, giữ lại cọc của **Top 2** (Hạng 1 & Hạng 2) và hoàn cọc ngay cho từ Hạng 3 trở xuống. Tạo đơn hàng cho Hạng 1 với hạn thanh toán **24 giờ**.
- **Trường hợp dưới giá sàn:** Seller có **12 giờ** để chọn **Đồng ý bán** (tạo đơn 24h cho Hạng 1) hoặc **Từ chối** (đóng phiên `Failed`, hoàn cọc Hạng 1; từ chối 3 lần liên tiếp bị khóa đặt giá sàn 14 ngày).

### Bước 4: Thanh toán, Giao hàng & Xử lý bỏ kèo (Second-Chance)
1. **Luồng thành công:**
   - **Buyer Hạng 1** thanh toán phần tiền còn thiếu (đã trừ tiền cọc) + phí ship GHN trong 24h.
   - **Seller** xác nhận giao hàng & lên vận đơn GHN trong 24h → phiên chuyển **Hoàn tất (`Settled`)**, mở khóa hoàn cọc cho Hạng 2. GHN giao xong thì giải ngân 95% cho Seller (5% phí sàn).
2. **Luồng bỏ kèo / Hủy thanh toán (Second-Chance):**
   - Nếu Hạng 1 quá hạn 24h hoặc tự bấm **Hủy thanh toán**: hệ thống **tịch thu 100% cọc** (chia 70% Seller / 30% Sàn), trừ điểm uy tín Hạng 1 và tự động gửi lời mời **Second-Chance** cho **Người về nhì (Hạng 2)** theo đúng mức giá Hạng 2 đã đặt *(nếu giá Hạng 2 dưới giá sàn thì hỏi Seller duyệt trước rồi mới mời)*.
   - **Hạng 2** có 24h để **Đồng ý mua** (tạo đơn 24h mới) hoặc **Từ chối** (không bị phạt, hoàn 100% cọc, đóng phiên `Failed`).

---

## Flow 3: Luồng Ví, Giao dịch, Rút tiền & Vận hành (4 Roles)

### Bước 1: Kiểm tra Ví & Biến động Giao dịch (Buyer → Seller)
1. **Buyer:** Mở Ví Nexus để xem số dư khả dụng, số tiền đang tạm khóa (cọc đấu giá) và lịch sử giao dịch (nạp tiền, thanh toán đơn hàng, giữ/hoàn cọc hoặc nhận hoàn tiền khi đơn bị hủy).
2. **Seller:** Mở ví doanh thu để kiểm tra tiền bán hàng đã giải ngân (95% giá trị đơn) và khoản bồi thường (70% tiền cọc nếu có người mua bỏ kèo).

### Bước 2: Rút tiền & Duyệt rút tiền (Seller → Staff)
1. **Seller** tạo yêu cầu rút tiền từ số dư khả dụng về tài khoản ngân hàng.
2. **Staff** vào mục **Duyệt rút tiền**, kiểm tra thông tin yêu cầu và bấm **Duyệt** (hoặc **Từ chối** kèm lý do); số dư và lịch sử giao dịch của Seller cập nhật tương ứng.

### Bước 3: Kiểm duyệt & Vận hành sàn (Staff → Admin)
1. **Staff** xử lý các đầu việc kiểm duyệt hằng ngày: duyệt đăng ký Seller, duyệt sản phẩm mới, duyệt phiên đấu giá, xử lý **Báo cáo đấu giá / Báo cáo sản phẩm**, **Khiếu nại & Vi phạm** và ẩn các đánh giá (review) vi phạm.
2. **Admin** quản lý tổng thể hệ thống:
   - Theo dõi **Sổ cái hệ thống (Ledger)**, phí hoa hồng sàn (5% đơn hàng, 30% cọc tịch thu) và đối soát ví.
   - Cấu hình **Chính sách cọc & Chống bắn tỉa** (`Cài đặt đấu giá`), quản lý **Người dùng**, **Danh mục**, **Mã giảm giá (Voucher)**, **Đơn vận chuyển GHN** và xử lý các phiên **Cần chú ý** (kẹt đồng bộ).
