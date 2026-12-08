# Bàn giao Wallet: thông báo giao dịch ví

Wallet `dev` gọi `POST /api/v1/notifications/wallet-topups` và `POST /api/v1/notifications/withdrawal-events`. Notification Render hiện có route `wallet-topups` trong Swagger; endpoint không còn thiếu. Cờ `Services:Notification:SendAuctionDepositEvents` mặc định tắt để Auction sở hữu thông báo cọc.

## Việc cần xử lý ở Wallet

1. Top-up chỉ phát sau webhook đã xác thực và số dư đã commit. Dùng `sourceEventId` ổn định từ topup/transaction; webhook lặp không thêm bản ghi. Không đưa chi tiết thẻ vào payload.
2. Rút ví và giao dịch quan trọng cần đúng chủ ví, số tiền VND, kết quả và link lịch sử; Notification áp dụng email + in-app. Cọc đấu giá phải có một owner phát event, không gửi trùng với Auction.
3. Kiểm tra cấu hình URL và quyền gọi Notification ở bản container/server đang chạy. Audit/outbox chưa dispatch cần retry và cảnh báo, đặc biệt khi Notification tạm ngừng.

## Kiểm chứng

Nạp tiền Stripe test thật, đối chiếu số dư và giao dịch DB Wallet, một notification ở đúng Buyer, email nhận thật. Test fail/cancel không phát thông báo thành công; webhook lặp vẫn một thông báo.
