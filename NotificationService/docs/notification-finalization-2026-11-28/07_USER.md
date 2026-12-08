# Bàn giao User: email và thông báo tài khoản

User `dev` đã có caller cho OTP đăng ký/quên mật khẩu/đăng ký Seller, xác nhận đổi/reset mật khẩu, quyết định Seller và ban/unban. Route Notification tương ứng hiện có; checkout User đã đồng bộ `origin/dev`. Các ca email local từng được người dùng xác nhận trước đây, cần kiểm chứng lại server sau lần đổi cấu hình.

Notification trước đây gọi route tra email không tồn tại nên nhiều email nghiệp vụ lỗi `RECIPIENT_NOT_FOUND`. Notification đã sửa sang `POST /api/v1/internal/users/contact-info` với `X-Internal-Service-Key`, đúng route, DTO và header User `dev`; Swagger User Render cũng có route này. User team cần giữ contract đó khi deploy và không cung cấp email của tài khoản khác cho browser.

## Việc cần xử lý ở User

1. OTP chỉ phát cho request còn hiệu lực; resend tạo request mới theo chính sách và vô hiệu mã cũ. Retry cùng request giữ ID. FE không tiết lộ email có tài khoản hay không khi quên mật khẩu.
2. Sau khi duyệt/từ chối Seller hoặc ban/unban đã commit, gửi một event ID ổn định với đúng email người nhận và lý do. Lỗi Notification phải có audit/retry, không đảo ngược quyết định nghiệp vụ đã lưu.
3. Đổi/reset mật khẩu không đưa OTP hoặc mật khẩu vào email xác nhận hay log. Kiểm tra phiên/token cũ theo chính sách User.
4. Phân quyền Admin/Staff trên FE và Gateway phải đúng để có thể thao tác nghiệp vụ và quan sát kết quả.

## Kiểm chứng

Đăng ký, gửi lại OTP, xác minh, quên mật khẩu/reset, duyệt/từ chối Seller, ban/unban qua FE. Đối chiếu DB User, receipt Notification, quả chuông và từng thư thật. Email provider accepted chưa đủ để kết luận đã đến hộp thư.
