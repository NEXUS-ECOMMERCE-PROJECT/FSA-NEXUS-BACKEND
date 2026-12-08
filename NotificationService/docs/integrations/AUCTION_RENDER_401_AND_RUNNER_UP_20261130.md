# Đối soát Auction và Notification, 30/11/2026

## Kết luận có bằng chứng

| Môi trường | Kết quả |
| --- | --- |
| Docker local | Auction và Notification đang dùng cùng fingerprint khóa JWT; một event vượt giá `1ba76d49-672d-c470-312f-835a4c426275` đã được gửi, lưu và người dùng thấy ở quả chuông FE. Auction local hiện tạm dừng để không tranh outbox chung trong bài test server. |
| Notification Render | Live commit `6468db0`, health/readiness 200. Log trước đó có `IDX10503` khi nhận JWT Auction; nguồn khóa hiệu lực là `AuctionNotificationAuth:SigningKey`, dài 65 byte UTF-8, fingerprint rút gọn `5CD9EFAD81090653`. |
| Auction Neon outbox | Có event vượt giá lúc 09:16:01 UTC vào `NeedsAttention`, `HTTP 401`; event khác lúc 09:16:21 UTC được local worker gửi thành công. Trước ca này đã có 158 row cần xử lý, đa số do 401. |

Một lượt test local đạt không xác nhận Auction Render. Chưa có fingerprint khóa hiệu lực của Auction Render hoặc trace event mới từ server sau khi chỉ còn một worker xử lý outbox. Kết luận phù hợp nhất hiện tại là hai môi trường đang dùng chung DB nhưng cấu hình caller/receiver khác nhau. Cần lấy bằng chứng runtime của Auction Render trước khi chỉnh khóa.

## Auction cần xử lý

1. Ghi **chỉ** độ dài UTF-8 và fingerprint SHA-256 rút gọn của `AUCTION_NOTIFICATION_SIGNING_KEY` hiệu lực tại khởi động Auction Render. So với Notification Render của cùng môi trường. Kiểm tra dấu cách/xuống dòng ở đầu hoặc cuối và thứ tự ưu tiên biến; không in khóa hay JWT. Kiểm tra `Notification__BaseUrl`, service user ID và bản deploy Live.
2. Tạo event cọc hoặc vượt giá mới trên server. Đối chiếu `EventId`, path, thời điểm, HTTP status trong Auction outbox; log xác thực ở Notification; bản ghi `SourceEventId` và `UserId` trong Notification; quả chuông đúng Buyer trên FE server. Không dùng request giả để đánh dấu nghiệp vụ PASS.
3. Sau khi event mới đạt, thống kê row `NeedsAttention` do 401. Requeue từng nhóm thử với cùng `EventId`/payload, ghi audit và kiểm tra người nhận trước khi mở rộng. `NotificationDispatcher` chỉ quét `Pending` và `AwaitingData`, nên đổi khóa không tự xử lý các row cũ.

## Người về nhì và tiền cọc

Auction phải gửi sự kiện riêng cho hạng 2 nếu cọc thực sự đang giữ, với trạng thái `OnHold` và nội dung nêu rõ thời hạn/cơ hội mua lại. Hạng 3+ chỉ nhận trạng thái `Lost` khi cọc đã hoàn hoặc nguồn xác nhận sẽ hoàn. Notification đã cho phép cặp `AuctionDeposit/buyer/OnHold` qua route in-app, nhưng không thể suy ra thứ hạng từ event `Lost` cũ. Mỗi người nhận và mỗi chuyển trạng thái cần `sourceEventId` ổn định. Không replay thông báo cũ sai nội dung.

## Điều kiện nghiệm thu

Event mới từ Auction Render phải có outbox `Sent`, Notification lưu đúng một bản ghi cho đúng Buyer, FE server hiển thị, replay cùng ID không thêm bản ghi. Người về nhì và hạng 3+ nhận nội dung đúng trạng thái cọc trong DB Wallet/Auction. Cảnh báo tức thời ngoài trang phiên còn phụ thuộc Gateway và FE nối hub cá nhân; sau mất kết nối phải lấy bù bằng REST.
