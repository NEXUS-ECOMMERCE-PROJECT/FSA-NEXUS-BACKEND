# Bàn giao Commerce: thông báo đơn hàng

Cập nhật theo `dev` ngày 30/11/2026. Checkout Commerce local đã ghép caller/outbox cho thanh toán, Seller quyết định đơn, hoàn tiền, hoàn tất, settlement, hủy và trạng thái vận chuyển. Build Release và 26 test chọn lọc đạt; 11 test cần DB chưa chạy. Container đang chạy vẫn là bản trước khi merge và `NOTIFICATION_SERVICE_URL` trỏ Notification Render, trong khi FE local đọc Notification local.

## Việc cần xử lý ở Commerce

1. Chọn một môi trường thử duy nhất cho Commerce, Notification, Gateway và FE. Build lại container từ checkout đã ghép; kiểm tra URL và service auth hiệu lực mà không in khóa.
2. Sau khi thanh toán commit, phát hai thông báo đúng Buyer và Seller qua `order-payments`. Payment fail/cancel không được phát thành công. Webhook lặp giữ cùng `sourceEventId`.
3. Kiểm chứng `order-decisions` sau Seller chấp nhận/từ chối hoặc hết hạn, `order-refunds` chỉ sau ví hoàn tiền, `order-settlements` chỉ sau ví cộng tiền Seller, `order-completions` sau điều kiện hoàn tất. Đối chiếu tên route/DTO của bản container thực tế, không dựa vào tên class.
4. Chốt owner cho event vận chuyển với Fulfillment để một chuyển trạng thái chỉ tạo một thông báo logic. Dispatcher cần giữ event trong outbox khi Notification ngừng, retry lỗi tạm thời và báo lỗi hợp đồng 4xx để đối soát.

## Kiểm chứng

Từ FE tạo đơn thử, thanh toán, Seller xác nhận hoặc từ chối, giao và hoàn tất. Mỗi bước ghi trạng thái DB Commerce, outbox, receipt Notification, người nhận ở chuông và email khi chính sách yêu cầu. Không coi build thành công hoặc HTTP 2xx là toàn luồng PASS.
