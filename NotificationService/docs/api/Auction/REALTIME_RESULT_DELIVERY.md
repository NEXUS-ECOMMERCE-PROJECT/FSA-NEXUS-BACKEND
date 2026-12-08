# Thông báo kết quả đấu giá qua SignalR

`POST /api/v1/notifications/auction-winners`, `POST /api/v1/notifications/in-app` và `POST /api/v1/notifications/auction-winner-offers` tiếp tục dùng request, response và phân quyền hiện có. Notification lưu bản ghi trước khi phát `NotificationCreated` đến chính người nhận qua `/hubs/notifications`. Sự kiện chứa `notificationId`, `type` và `createdAt`. Client đối soát với hộp thư cá nhân khi kết nối lại.

Scope JWT của Auction bổ sung payload `AuctionDeposit` dành cho `buyer` với status `SellerClosed`. Mọi ràng buộc nguồn, người nhận, UUID phiên và mã lỗi hiện có tiếp tục được áp dụng.
