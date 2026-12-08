# Kiểm tra thông báo Nexus Phase 1, 30/11/2026

## Kết quả hiện tại

Notification local đã lưu và hiển thị một cảnh báo vượt giá thật trên quả chuông FE. Notification Render đang Live ở commit `6468db0`; `/health`, `/health/ready` và Swagger trả 200. Swagger có 83 path, gồm `auction-outbids`, `shipment-events` và `wallet-topups`. Chưa thể kết luận luồng Auction trên server đạt: outbox Auction vẫn có event bị HTTP 401 và cần gửi lại có kiểm soát sau khi sửa xác thực.

Đợt này đã fetch `origin/dev` cho Auction, Catalog, Commerce, Fulfillment, Gateway, FE, Log, Notification, User, Wallet và repo root. Các merge local giữ thay đổi chưa push của từng repo; không sửa code của service khác. Notification `dev` sạch và trùng `origin/dev` tại `6468db0`.

## Bằng chứng kiểm tra

| Phạm vi | Kết quả | Trạng thái |
| --- | --- | --- |
| Notification build Release | 0 lỗi, 0 cảnh báo | PASS |
| Notification test mặc định | 275 pass; 656 bỏ qua vì thiếu DB test | PASS cho unit, chưa đủ integration |
| Năm nhóm integration quan trọng trên PostgreSQL fixture | 139 pass, 0 fail: Auction outbid, order payment, shipment, wallet top-up, seller decision | PASS cho hợp đồng Notification |
| FE sau merge `dev` | `npm run build` thành công | PASS build |
| Commerce sau merge `dev` và ghép sửa local | Build thành công; 26 test chọn lọc pass, 11 DB test bỏ qua | PASS build, chưa nghiệm thu luồng |
| Auction local đến Notification local đến quả chuông | Một event `1ba76d49-672d-c470-312f-835a4c426275` đã Sent, Notification lưu bản ghi và người dùng xác nhận thấy trên FE | PASS cho ca local này |
| Auction trên DB chung | Một event vượt giá khác lúc 09:16 UTC vẫn `NeedsAttention`, `HTTP 401`; trước đó 158 event ở trạng thái cần xử lý | FAIL server/shared outbox |
| Render Notification | `/health` và `/health/ready` 200; Swagger có ba route nêu trên | PASS API/readiness; chưa xác nhận email và người nhận |
| Notification local sau build lại resolver | `/health/ready` trả 503 vì Neon local còn migration `20261128114437_AllowAuctionWinnerReplacementNotifications` | BLOCKED schema; không tự migration DB chung |

`Sent` của outbox chỉ chứng minh Notification nhận request. Email phải đối chiếu provider và hộp thư; realtime phải quan sát khi Buyer đang ở trang khác.

## Chính sách kênh và người nhận

| Nguồn | Sự kiện chính | Người nhận | Kênh dự kiến |
| --- | --- | --- | --- |
| User | OTP đăng ký, quên mật khẩu, đăng ký Seller | Chủ email | Email OTP |
| User | Đổi/reset mật khẩu, duyệt/từ chối Seller, ban/unban có lý do | Chủ tài khoản | Email + in-app |
| Catalog | Sản phẩm bị từ chối/ẩn/khóa do vi phạm | Seller | Email + in-app |
| Catalog | Đánh giá mới, báo cáo sản phẩm được xử lý | Seller hoặc người báo cáo tương ứng | In-app |
| Commerce | Thanh toán, từ chối đơn, hoàn tiền, hoàn tất, cộng ví Seller, hủy/hết hạn quan trọng | Buyer và/hoặc Seller theo từng trạng thái | Email + in-app |
| Commerce/Fulfillment | Đang vận chuyển/đang giao | Buyer và Seller cần biết | In-app |
| Fulfillment | Giao thất bại, hoàn hàng, giao thành công | Buyer và Seller liên quan | Email + in-app theo trạng thái đã chốt |
| Wallet | Nạp ví thành công, rút ví, giao dịch tiền cần hành động | Chủ ví | Email + in-app |
| Auction | Đặt cọc/hoàn cọc, thắng, hủy, cần thanh toán, quá hạn, kết quả Seller | Người tham gia hoặc Seller liên quan | Email + in-app |
| Auction | Bị vượt giá, giá phiên, nhắc bắt đầu | Buyer liên quan | In-app; vượt giá cần realtime khi đang kết nối |

`NotificationChannelPlanner` trong Notification hiện tự thêm delivery in-app và email cho loại quan trọng, giữ nội dung chuông dạng văn bản và HTML riêng cho email. Loại thông thường được giới hạn in-app. Push chưa được nghiệm thu, không tính là kênh đã hoạt động. Bảng trên là mục tiêu nghiệp vụ; từng caller và thư thật vẫn phải kiểm chứng.

## Vấn đề cần xử lý theo chủ sở hữu

### Auction

Local Auction và Notification dùng cùng fingerprint khóa, và một ca vượt giá đã tới FE. Auction và Notification Render chưa có bằng chứng fingerprint khóa hiệu lực trùng nhau. Log Render ghi lỗi `IDX10503` khi xác thực JWT Auction; outbox có HTTP 401. Auction local và server đang dùng chung Neon outbox, nên hai worker có thể nhận event của nhau. Đã tạm dừng **chỉ** container `nexus-auction-service` local trong lúc kiểm tra server.

Auction cần ghi fingerprint SHA-256 rút gọn và độ dài khóa hiệu lực lúc khởi động, so với Notification Render cùng môi trường; không ghi giá trị khóa/JWT. Sau khi xác thực thành công, requeue từng nhóm `NeedsAttention` do 401 bằng cùng event ID, đối chiếu Notification và quả chuông. Không thay đổi bản ghi `Sent` hoặc replay hàng loạt. Xem thêm `docs/integrations/AUCTION_RENDER_401_AND_RUNNER_UP_20261130.md` trong repo Notification.

### Commerce

Checkout local đã có caller/outbox cho thanh toán, quyết định đơn, hoàn tiền, hoàn tất, settlement và trạng thái vận chuyển. Build và test chọn lọc đạt, nhưng container Commerce vẫn là bản 16 giờ trước và `NOTIFICATION_SERVICE_URL` trong container trỏ Render. FE local đọc Notification local nên ca Commerce local không thể được chấm PASS end-to-end. Commerce cần chốt một môi trường test duy nhất, build lại bản đã merge, kiểm tra từng outbox/recipient sau commit và replay webhook. Không sửa `.env` của Commerce trong đợt kiểm tra này.

### Fulfillment

Container đang dùng `NOTIFICATION_SERVICE_URL=http://localhost:8007`; trong container địa chỉ này không phải Notification. Code có client typed `shipment-events` nhưng GHN webhook và ShipmentService đang gọi generic `in-app` không có `sourceEventId` ổn định. Fulfillment cần cấu hình URL cùng mạng Docker, chọn một caller typed sau commit và tách `Delivered` của GHN khỏi `OrderCompleted` của Commerce.

### Gateway và FE

Gateway có route REST Notification, chưa thấy route `/hubs/notifications` ở cấu hình dev. Notification đã có hub và phát `NotificationCreated` sau khi lưu outbid, nhưng FE bell chỉ polling khoảng 30 giây khi tab hiện và không kết nối hub này. Gateway cần proxy WebSocket/negotiate với JWT đúng. FE cần kết nối theo user, refresh chuông và hiện cảnh báo vượt giá, rồi lấy bù qua REST sau reconnect; giữ polling dự phòng. Admin hiện có trang lịch sử quản trị, chưa thấy quả chuông cá nhân trên shell Admin.

### User, Catalog, Wallet

Caller User dev khớp các route OTP, Seller, ban/unban và mật khẩu. Đợt đối soát phát hiện resolver email của Notification gọi một route User không tồn tại. Đã sửa Notification sang `POST /api/v1/internal/users/contact-info` với `X-Internal-Service-Key`, trùng contract User local và Swagger User Render; 8 test resolver đạt. Notification local đã đổi `USER_SERVICE_URL` từ User Render về `http://user-service:8001` trong `.env` riêng và build lại Docker. Chưa có event email mới để xác nhận hộp thư.

Trong 7 ngày, DB Notification local có 72 delivery email thất bại: 45 `RECIPIENT_NOT_FOUND`, 21 `EMAIL_PROVIDER_ERROR`, còn lại timeout/lỗi SMTP. Các row `Failed` không được worker tự quét lại; cần đối soát và gửi lại có kiểm soát sau khi sửa provider. Catalog dùng `/api/v1/internal/notifications/in-app` có receiver tương ứng. Wallet gọi `wallet-topups` và `withdrawal-events`; route top-up hiện đã xuất hiện trên Render. Cả ba vẫn cần test từ FE với DB nguồn, receipt Notification, đúng người nhận và email thật. Wallet không nên phát lại sự kiện cọc mà Auction đã sở hữu.

### Render email và DB

Render `/health/ready` không chứng minh worker email đang bật. Chưa đọc được cờ worker/provider hiệu lực vì cửa sổ dashboard bị thu nhỏ. Chưa có ca email server mới được xác nhận trong đợt này. Local Neon còn migration đổi unique index Auction winner/seller result sang nonunique; đây không phải migration cộng thêm thuần túy. Giữ migration tự động tắt, sao lưu và dry-run trên bản sao trước khi xin phép áp vào DB chung. Xác minh provider HTTPS, tên miền gửi và hộp thư thử trước khi đánh dấu email PASS.

## Checklist nghiệm thu tiếp

- [x] Fetch `dev` và giữ lại thay đổi local của 11 repo.
- [x] Build Notification, FE và Commerce; chạy 139 integration test Notification trên PostgreSQL fixture.
- [x] Một ca vượt giá local lưu DB và hiển thị ở quả chuông.
- [x] Render Notification Live, health/readiness 200, Swagger có route mới.
- [x] Sửa resolver email Notification theo contract User `dev`; 8 test contract đạt, Docker local đã build lại.
- [ ] Xử lý migration local đang chờ trên bản sao rồi mới xem xét DB chung; readiness local hiện 503.
- [ ] Auction Render và Notification Render ghi cùng fingerprint khóa hiệu lực; event mới outbox `Sent` và có bản ghi đúng Buyer trên DB Notification server.
- [ ] Đối soát và requeue có kiểm soát các event Auction `NeedsAttention` do 401.
- [ ] Commerce, Fulfillment dùng đúng Notification của cùng môi trường; build container mới và thử event thật.
- [ ] User OTP, Seller, ban/unban; Catalog moderation; Wallet top-up; Commerce order; Fulfillment GHN có bằng chứng DB nguồn, Notification, FE và email khi cần.
- [ ] Gateway chuyển `/hubs/notifications`; FE hiện outbid tức thời và lấy bù sau reconnect.
- [ ] Email Render có delivery thành công và thư tới hộp thư thử; xác minh giới hạn provider.
- [ ] Tạo event email mới sau bản sửa resolver, đối chiếu delivery/recipient và hộp thư; xử lý riêng 72 email `Failed` cũ.

Chỉ đánh dấu toàn bộ luồng PASS khi mỗi sự kiện có trace/sourceEventId, trạng thái nghiệp vụ ở DB nguồn, bản ghi Notification đúng người nhận và kết quả hiển thị trên FE. Không lưu OTP, JWT, khóa hoặc mật khẩu trong bằng chứng.
