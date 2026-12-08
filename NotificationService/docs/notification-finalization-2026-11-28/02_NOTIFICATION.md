# NotificationService: phạm vi đã kiểm chứng

Ngày 30/11/2026, Notification `dev` ở commit `6468db0`; Render `nexus-notification-api` đang Live cùng commit. `/health` và `/health/ready` trả 200. Swagger có 83 path, gồm `auction-outbids`, `shipment-events`, `wallet-topups`. Build Release sạch; 139 integration test quan trọng chạy trên PostgreSQL fixture đều pass. Một cảnh báo vượt giá từ Auction local đã được lưu và hiển thị trên FE local.

Notification nhận REST event đã commit, giữ `sourceEventId`, lưu notification/delivery và phục vụ quả chuông theo JWT user. `NotificationChannelPlanner` tự thêm in-app và email cho loại quan trọng; loại thông thường chỉ in-app. Nội dung email HTML và nội dung chuông văn bản được tách trong lúc lưu. Outbid còn phát `NotificationCreated` qua hub cá nhân sau khi lưu DB. OTP, email và Push là các delivery riêng; trạng thái API 2xx không chứng minh thư đã đến.

Resolver email đã được sửa theo route `POST /api/v1/internal/users/contact-info` của User `dev`. Tám test contract đạt và Docker local đã build lại. Trong DB local, 45 email 7 ngày qua bị `RECIPIENT_NOT_FOUND` do route cũ; 21 email khác có `EMAIL_PROVIDER_ERROR`. Các row `Failed` không tự được worker gửi lại. Một event mới và hộp thư thật vẫn cần kiểm tra sau bản sửa.

## Chưa nghiệm thu

- Auction server còn event HTTP 401. Cần so fingerprint khóa hiệu lực Auction Render với Notification Render; row `NeedsAttention` không tự retry.
- FE và Gateway chưa nối `/hubs/notifications`, nên cảnh báo realtime ngoài trang phiên chưa đạt.
- Commerce local gửi tới Render, Fulfillment local trỏ `localhost` trong container. Không thể dùng stack local hỗn hợp này để kết luận đủ luồng.
- Chưa có bằng chứng email thật từ Render sau đợt cấu hình mới; cần kiểm tra worker/provider, delivery và hộp thư.
- Notification local `/health/ready` hiện 503 do migration đổi index Auction winner/seller result còn chờ trên Neon. Chỉ thử migration trên bản sao và sao lưu trước khi xem xét DB chung.
- Admin chưa có quả chuông cá nhân trên FE; trang lịch sử quản trị không thay thế thông báo cho Admin.
- Push chưa có kiểm chứng thiết bị thật. Render Free có thể ngủ, nên cần lấy bù từ DB sau reconnect.

## Điều kiện phát hành tiếp

Giữ auto-migration tắt và DB per service. Test từng caller thật với DB nguồn, outbox/audit, receipt Notification, đúng người nhận trên FE; email cần đối chiếu hộp thư. Không đổi khóa hoặc replay outbox hàng loạt chỉ vì một bài test local thành công. Báo cáo tổng hợp ở `docs/repo/notification-phase1-status-2026-11-30.md`.
