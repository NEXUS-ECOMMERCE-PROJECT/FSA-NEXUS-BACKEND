# Kết quả và cơ hội mua dành cho người về nhì

## Định tuyến và quyền

- `GET /api/v1/auctions/{id}/result` trả thông tin lời mời riêng cho người về nhì, seller sở hữu phiên và nhân viên có quyền.
- `POST /api/v1/auctions/{id}/second-chance/decline` dùng `DeclineWinnerOfferRequest` và `Idempotency-Key` hiện có. Người về nhì chỉ được từ chối sau khi lời mời mở. Seller sở hữu phiên có thể tắt chuyển lượt trong thời gian chờ người thắng.
- `POST /api/v1/auctions/{id}/second-chance/accept` dùng `AcceptSecondChanceRequest` hiện có. Chỉ người về nhì được xác nhận giá bid của chính họ, sau khi lời mời được kích hoạt.

- `GET /api/v1/auctions/{id}/second-chance/me` trả `ApprovalPending` trong vòng chờ seller duyệt.
- `GET /api/v1/me/auction-offers` chưa liệt kê lời mời đang chờ seller duyệt. Lời mời sẽ vào danh sách sau khi seller đồng ý.

## Đầu vào và DTO

`id` là UUID phiên. `reason` là chuỗi tùy chọn, tối đa 1000 ký tự theo quy tắc hiện có. `acceptedPrice` phải dương và bằng giá lưu trong lời mời. Phản hồi là `AuctionResultDto`, `SecondChanceDeclineResponse` hoặc `SecondChanceAcceptResponse` tùy thao tác. `secondChance.status` bổ sung `WaitingForWinner` (4) và `SellerClosed` (5). Enum lưu số nguyên trên cột hiện có. `ApprovalPending` là trạng thái đọc khi lời mời dưới giá sàn đang chờ seller duyệt. `myDeposit.forfeited` cho biết cọc đã được xác định mất, kể cả khi Wallet còn chờ phân bổ. `amountToPay` bằng giá bid của người về nhì trừ cọc của chính họ, chưa gồm phí giao hàng.

## Lỗi

| HTTP | Mã | Điều kiện |
| --- | --- | --- |
| 403 | NOT_SECOND_CHANCE_BIDDER | Người gọi không được phản hồi lời mời. |
| 404 | OFFER_NOT_FOUND | Phiên không có lời mời. |
| 409 | OFFER_ALREADY_RESOLVED | Lời mời đã đóng hoặc chưa mở để phản hồi. |
| 409 | OFFER_AWAITING_SELLER_APPROVAL | Lời mời đang chờ seller duyệt giá dưới sàn. |
| 409 | OFFER_EXPIRED | Hạn phản hồi đã qua. |
| 422 | PRICE_MISMATCH | Giá gửi khác giá đã lưu trong lời mời. |

## Kế hoạch thực thi

1. Chốt hạng 2 theo giá hợp lệ cao nhất của từng người, dùng thứ tự lượt bid để phân hạng khi bằng giá.
2. Giữ cọc hai người đầu. Hạng 2 chờ kết quả thanh toán và nhận giải thích về khoản cọc. Seller có thể tắt chuyển lượt và hoàn cọc hạng 2.
3. Khi hạng 1 bỏ lượt, kích hoạt đúng lời mời đang chờ. Người về nhì nhận thông báo riêng và có thể xác nhận để tạo đơn với hạn thanh toán 24 giờ hoặc từ chối để hoàn cọc.
4. Nếu giá hạng 2 thấp hơn giá sàn, seller quyết định trước. Seller đồng ý thì gửi lời mời hạng 2. Seller từ chối thì kết thúc phiên và hoàn cọc hạng 2. Giá hạng 2 bằng hoặc cao hơn giá sàn đi thẳng tới lời mời.
5. Cọc mất chờ tới trạng thái cuối để chia theo chính sách cọc đã lưu.
6. Chạy build Release, test Auction và kiểm tra tương thích FE.
