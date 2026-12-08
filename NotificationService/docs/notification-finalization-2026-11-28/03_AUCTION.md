# Bàn giao Auction: thông báo đấu giá

Cập nhật theo `dev` ngày 30/11/2026. Auction local đã gửi một cảnh báo vượt giá vào Notification local; người dùng xác nhận thấy trong quả chuông FE. Ca này chưa chứng minh server hoạt động.

## Việc cần xử lý ở Auction

1. Xác minh khóa JWT **hiệu lực trong Auction Render** bằng độ dài UTF-8 và fingerprint SHA-256 rút gọn. So với Notification Render cùng môi trường. Không chụp hoặc ghi giá trị khóa. Notification Render đã ghi `IDX10503` và outbox Auction có HTTP 401; claim `kid` không phải nguyên nhân mặc định của JWT HS256 này.
2. Kiểm tra `Notification__BaseUrl` của Auction Render trỏ đúng Notification Render. Chỉ để một worker Auction xử lý mỗi DB trong cùng môi trường. Auction local và server đang dùng chung Neon outbox; container Auction local đã tạm dừng trong lúc kiểm tra server.
3. Khi một event mới đi tới Notification và xuất hiện trên quả chuông, thống kê các row `NeedsAttention` do 401. Requeue từng nhóm nhỏ bằng cùng `EventId` và payload đã lưu; ghi audit. Worker hiện không tự quét lại trạng thái này. Không replay event `Sent`.
4. Xác nhận cọc chỉ phát sau Wallet xác nhận giữ cọc. Event vượt giá chỉ phát sau bid commit, đúng Buyer bị vượt, có `sourceEventId` ổn định. Đối chiếu thắng/thua, kết quả Seller, hủy, cần thanh toán, quá hạn và hoàn cọc theo cùng quy tắc. Người về nhì cần trạng thái giữ cọc riêng, không gửi nội dung hoàn cọc của người thua thường.

## Kiểm chứng

Tạo hai Buyer thử trên FE server, đặt giá liên tiếp. Đối chiếu bid DB, outbox `Sent`, Notification `sourceEventId`, đúng `userId` và quả chuông Buyer bị vượt. Tắt mạng rồi kết nối lại: thông báo vẫn còn. Ghi độ trễ riêng cho cảnh báo trực tiếp; FE/Gateway còn cần nối hub cá nhân. Không đánh dấu email hoặc Push PASS khi chưa có delivery và thiết bị/hộp thư thật.
