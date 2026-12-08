# Bàn giao Gateway: route Notification và WebSocket

Gateway `dev` có route REST `/api/v1/notifications/{**catch-all}` và route admin; chưa thấy route `/hubs/notifications` trong cấu hình runtime. Notification đã map hub cá nhân tại `/hubs/notifications` và phát `NotificationCreated` sau outbid được lưu.

## Việc cần xử lý ở Gateway

1. Thêm proxy cho `/hubs/notifications` gồm negotiate và WebSocket upgrade tới Notification cùng môi trường. Giữ JWT user, CORS origin FE và quyền user room; thử kết nối qua domain HTTPS/WSS thật.
2. Chặn browser gọi route phát email/event nghiệp vụ. `GET /notifications/me`, unread count và read/unread phải lấy danh tính JWT của chính user; 401/403/502 cần rõ để FE xử lý.
3. Kiểm tra cluster Notification ở chế độ Real, URL đúng với FE và các service nguồn. Không trộn Notification local và Render trong cùng bài test. Chuyển trace ID giữa các hop.

## Kiểm chứng

Buyer đọc chuông qua Gateway, không đọc được tài khoản khác; WebSocket nhận `NotificationCreated` khi đang ở trang khác; mất kết nối rồi gọi REST lấy bù. Request giả mạo quyền phát OTP hoặc thông báo phải bị từ chối.
