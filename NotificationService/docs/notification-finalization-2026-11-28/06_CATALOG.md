# Bàn giao Catalog: thông báo sản phẩm

Catalog `dev` gọi `POST /api/v1/internal/notifications/in-app`; Notification `dev` có receiver tương ứng. Các luồng sản phẩm, báo cáo và đánh giá đã có caller, nhưng chưa có ca FE cuối cùng sau lần đồng bộ này.

## Việc cần xử lý ở Catalog

1. Kiểm tra URL Notification và `X-Internal-Service-Key` hiệu lực trong container/server. Sự kiện phải phát sau commit, đúng Seller hoặc người báo cáo và có `sourceEventId` ổn định để retry không tạo trùng.
2. Với sản phẩm bị từ chối, tạm ẩn hoặc khóa vì vi phạm, gửi lý do rõ và link sản phẩm. Notification phân kênh email + in-app. Đánh giá mới và kết quả xử lý báo cáo thông thường dùng in-app.
3. Đối chiếu quyền người nhận của từng trạng thái, không gửi lý do kiểm duyệt cho Buyer khác. Không gửi đồng thời generic email và event typed cho cùng fact.

## Kiểm chứng

Staff duyệt/từ chối sản phẩm và xử lý một báo cáo từ FE; Seller/người báo cáo thấy đúng thông báo, đúng link, không trùng sau replay. Với sự kiện vi phạm, kiểm tra cả thư thật.
