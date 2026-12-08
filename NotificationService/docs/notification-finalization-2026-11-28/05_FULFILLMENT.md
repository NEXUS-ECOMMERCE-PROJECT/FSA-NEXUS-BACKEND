# Bàn giao Fulfillment: thông báo giao vận

Cập nhật theo `dev` ngày 30/11/2026. Container local đang dùng `NOTIFICATION_SERVICE_URL=http://localhost:8007`; địa chỉ này trỏ về container Fulfillment nên không tới Notification. Code có `SendShipmentEventAsync` cho route typed `/api/v1/notifications/shipment-events`, nhưng GHN webhook và ShipmentService hiện gọi `SendDeliveryAlertAsync` qua route generic `in-app` và không truyền `sourceEventId` ổn định.

## Việc cần xử lý ở Fulfillment

1. Đổi URL runtime theo môi trường: trong cùng Docker network dùng `http://notification-service:8007`; trên server dùng URL Notification của môi trường server. Kiểm tra từ **bên trong container**, sau đó tạo event thật.
2. Chọn một đường phát cho mỗi trạng thái GHN. Ưu tiên `shipment-events` typed sau khi trạng thái đã commit, mang `shipmentId`, `orderId`, Buyer/Seller ID, trạng thái chuẩn hóa, `sourceEventId` và trace. Dừng đường generic tương ứng để không tạo hai chuông.
3. Webhook GHN lặp/out-of-order phải giữ một thông báo logic và không làm trạng thái lùi. `Delivered` là hãng giao báo giao xong; `OrderCompleted` là kết luận của Commerce theo chính sách. Không gán hai ý nghĩa này cùng một event.
4. Giao thất bại, hoàn hàng hoặc cần Seller xử lý là sự kiện cần email + in-app. Trạng thái đang chuyển hàng là in-app. Thông báo chỉ gửi cho người liên quan.

## Kiểm chứng

Chạy GHN sandbox hoặc mô phỏng callback hợp lệ, đối chiếu DB Fulfillment, một receipt Notification cho mỗi trạng thái, quả chuông Buyer/Seller và email quan trọng. Gửi lại cùng webhook không được tạo thông báo mới.
