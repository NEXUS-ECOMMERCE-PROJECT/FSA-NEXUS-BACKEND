# POST /api/v1/notifications/in-app

Tạo một bản ghi thông báo in-app cho người nhận xác định. Caller đã được xác thực mới được dùng API; trình duyệt Buyer không được gọi route này để tự phát thông báo.

## Xác thực

- Backend key `X-Internal-Service-Key` hợp lệ hoặc vai trò `service`, `admin`, `staff` theo cơ chế hiện có.
- Auction scoped JWT HS256: `iss=auction-service`, `aud=nexus-auction-notifications`, `sub` là service user ID đã cấu hình, `scope=auction.notifications.write`. JWT Auction chỉ được gửi sáu trạng thái: `AuctionStarted/PendingApproval|Scheduled` cho Seller, `AuctionWon/AwaitingSellerApproval` cho Buyer, `AuctionDeposit/Failed|Lost|OnHold` cho Buyer. Payload phải có `auctionId`, `type`, `audience`, `status` tương ứng.
- Thiếu/sai token: 401; danh tính header giả không được tin trong Production. Không nới quyền cho token Auction sang email OTP, tài khoản hoặc ví.

## Request

```json
{
  "sourceEventId": "3f4637a8-152f-4353-ad40-adb765add545",
  "userId": "22222222-2222-2222-2222-222222222222",
  "title": "Phiên đấu giá đang chờ duyệt",
  "body": "Phiên đấu giá đã tạo và đang chờ nhân viên phê duyệt.",
  "notificationType": "AuctionStarted",
  "payload": "{\"type\":\"AuctionStarted\",\"auctionId\":\"11111111-1111-1111-1111-111111111111\",\"audience\":\"seller\",\"status\":\"PendingApproval\"}"
}
```

`payload` là chuỗi JSON được lưu vào cột `jsonb`; FE đọc lại và parse JSON. PostgreSQL có thể chuẩn hóa khoảng trắng/thứ tự khóa, nên hợp đồng giữ **giá trị JSON**, không bảo đảm byte-for-byte giống request. `sourceEventId` của Auction phải là GUID khác rỗng. `AuctionWon/AwaitingSellerApproval` chỉ báo đang chờ Seller; `AuctionDeposit/Failed` chỉ gửi sau khi nguồn xác nhận hoàn cọc; `AuctionDeposit/Lost` báo sẽ hoàn theo quy định; `AuctionDeposit/OnHold` dành cho người về nhì khi cọc đang tạm giữ và còn cơ hội mua lại. Notification lưu `title` và `body` do Auction gửi, không tự xác định thứ hạng hoặc tình trạng cọc.

## Response, replay và lưu trữ

- `200 OK`: `InAppNotificationItemResponse` gồm `id`, `userId`, `title`, `body`, `payload`, `isRead`, `readAt`, `notificationType`, `status`, `createdAt`.
- Lặp cùng `sourceEventId` và `userId` trả `200` với bản ghi gốc, kể cả khi bản ghi bị ẩn; không thêm delivery. PostgreSQL advisory lock chặn hai request đồng thời tạo bản ghi trùng.
- Nếu kênh in-app hoặc preference tự chọn bị tắt, có thể trả `204 No Content`; với sự kiện quan trọng chính sách mandatory vẫn áp dụng.
- Chỉ tạo delivery InApp, không tự gửi email/Push từ endpoint này. Owner đọc lại qua `GET /api/v1/notifications/me` và đổi trạng thái đọc theo API sở hữu.

Chạy migration chỉ mục cho winner/seller-result không ảnh hưởng schema route này. Chi tiết toàn luồng Auction và yêu cầu Gateway/FE: [`AUCTION_NOTIFICATION_2026-11-28.md`](../../integrations/AUCTION_NOTIFICATION_2026-11-28.md).
