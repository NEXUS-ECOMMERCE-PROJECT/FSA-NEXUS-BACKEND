# Auction → Notification: hợp đồng và nghiệm thu 28/11/2026

Hai yêu cầu đầu vào: `09_YEU_CAU_BO_SUNG_NOTIFICATION_SERVICE.md` và `13_BO_SUNG_NOTIFICATION_CHO_TEAM_NOTIFICATION.md`. Đây là hợp đồng của Notification; việc cấu hình Gateway/Auction được bàn giao, không sửa code các repo đó.

## Xác thực và lỗi 401

Auction gửi JWT HS256 ngắn hạn với `iss=auction-service`, `aud=nexus-auction-notifications`, `sub=AuctionNotificationAuth:ServiceUserId`, `scope=auction.notifications.write`. Notification kiểm tra chữ ký bằng `AuctionNotificationAuth:SigningKey` (Compose: `AUCTION_NOTIFICATION_SIGNING_KEY`) và kiểm tra cả `sub`/`scope`. Các route Auction chuyên biệt và `POST /api/v1/notifications/in-app` nhận JWT này. `in-app` vẫn giữ quyền Admin/Staff/service và backend key đã có cho các caller khác.

Trên Render, đối chiếu **giá trị bằng fingerprint an toàn, không in key** giữa Auction, Gateway và Notification: signing key phải giống nhau, dài ít nhất 32 byte UTF-8; service user ID phải cùng GUID. Kiểm tra issuer/audience/scope, đồng hồ máy, route Gateway không bỏ `Authorization`. Không dùng JWT Buyer làm service token. Sau khi sửa cấu hình và deploy commit này, gọi một event thử qua Gateway rồi mới cho Auction gửi lại outbox cũ. Auction hiện coi HTTP 401 là lỗi vĩnh viễn và có thể chuyển item sang `NeedsAttention`; các item đó cần phía Auction rà và kích hoạt gửi lại với **cùng** `sourceEventId`, không tạo event mới.

## Route và nội dung

| Route | Người nhận | Kênh / payload chính |
|---|---|---|
| `POST /api/v1/notifications/in-app` | Seller khi chờ duyệt/đã duyệt; Buyer hạng 1 dưới giá sàn; Buyer bị từ chối; Buyer không thắng | In-app, giữ nguyên `notificationType`, JSON `payload.type`, `auctionId`, `audience`, `status` |
| `POST /api/v1/notifications/auction-starts` | Seller khi phiên Active | In-app và Push theo tùy chọn; `type=AuctionStarted`, `audience=seller`, `auctionId` |
| `POST /api/v1/notifications/auction-winners` | Winner đầu hoặc winner thay thế | In-app, Email và Push theo chính sách; snapshot kết quả và hạn thanh toán |
| `POST /api/v1/notifications/auction-seller-results` | Seller sau từng kết quả winner | In-app và Push theo tùy chọn |
| `POST /api/v1/notifications/auction-payment-timeouts` | Buyer quá hạn | In-app và Email theo chính sách, dùng `winnerEmail` caller cung cấp |
| `POST /api/v1/notifications/auction-seller-payment-timeouts` | Seller sau Buyer quá hạn | In-app và Push theo tùy chọn |

`in-app` với Auction JWT chỉ chấp nhận `sourceEventId` khác GUID rỗng, `userId` hợp lệ, `auctionId` hợp lệ, `type` trùng notificationType và sáu cặp type/audience/status: `AuctionStarted/seller/PendingApproval`, `AuctionStarted/seller/Scheduled`, `AuctionWon/buyer/AwaitingSellerApproval`, `AuctionDeposit/buyer/Failed`, `AuctionDeposit/buyer/Lost`, `AuctionDeposit/buyer/OnHold`. Body được lưu từ caller; Notification không tự suy diễn thứ hạng hoặc tiền cọc đã hoàn tất. `OnHold` dành cho Buyer hạng 2 khi cọc đang tạm giữ; `Lost` dành cho Buyer hạng 3+ và nói **sẽ được hoàn lại**; `Failed` chỉ gửi sau khi nguồn xác nhận tiền cọc đã hoàn.

`sourceEventId` là khóa replay. Gửi lại cùng ID và người nhận trả 200 cùng thông báo cũ; không tạo delivery mới. Winner thay thế có `sourceEventId` mới nên được lưu thêm dù trùng `auctionId`/`resultId`; bản cũ và bản mới đều còn trong lịch sử. Không dùng `(auctionId,resultId)` làm unique key. Cùng ID nhưng snapshot khác ở các API chuyên biệt vẫn trả 409. Migration `AllowAuctionWinnerReplacementNotifications` đổi unique index của hai bảng dispatch thành index tra cứu thường; **chưa áp lên Neon**.

## Gateway và FE cần nối

- Gateway mở đúng sáu route ở bảng trên, forward nguyên Bearer JWT và body, không biến 401 thành lỗi khác. Route `auction-cancelled`, `auction-watchlist-bids`, `auction-report-resolved`, `auction-reserve-approval-needed`, `auction-order-payments`, `auction-winner-offers` cũng cần cùng policy Auction.
- FE nhận `notificationType` và parse `payload` như JSON string, lấy `auctionId` để mở phiên; render title/body an toàn. Phân biệt `AwaitingSellerApproval`, `Failed`, `Lost`, `OnHold`, `Scheduled`, `PendingApproval`, `Active`; không hiển thị "đã hoàn cọc" cho trạng thái `Lost` hoặc `OnHold`.
- FE gọi lại `GET /api/v1/notifications/me` sau reconnect để bù thông báo; sự kiện realtime chỉ là tín hiệu, DB là nguồn lịch sử. Hợp đồng WebSocket nằm ở [`NOTIFICATION_REALTIME_HANDOFF.md`](NOTIFICATION_REALTIME_HANDOFF.md).

## Điều kiện nghiệm thu server

1. Deploy code Notification kèm migration sau backup/dry-run trên bản sao và xác nhận riêng cho DB Neon. Giữ auto-migration tắt lúc runtime. Sau khi đã có hai winner cùng auction/result, không tự chạy `Down` để tạo lại unique index; rollback code riêng và giữ dữ liệu, hoặc lập phương án dữ liệu được duyệt.
2. Gửi JWT đúng/sai scope qua Gateway và trực tiếp Notification: đúng nhận 200 hoặc 400 validation, sai nhận 401; không có key/role giả tạo được in-app.
3. Gửi lại cùng sự kiện, chuyển winner sang người về nhì, kiểm tra đúng số bản ghi/recipient và email thực tế khi worker/provider đã bật.
4. Đối soát `NotificationOutbox` bên Auction (Pending/NeedsAttention/Sent) với `sourceEventId` ở Notification; gửi lại an toàn từng nhóm. Không kết luận toàn luồng đạt chỉ bằng HTTP 200.
