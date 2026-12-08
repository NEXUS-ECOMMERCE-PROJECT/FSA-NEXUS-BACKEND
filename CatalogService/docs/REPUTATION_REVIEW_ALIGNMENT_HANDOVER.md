# Tài liệu Bàn giao Liên dịch vụ: Đồng bộ Uy tín Đánh giá Sản phẩm (Cách 1 — Không sửa Database)

> **Ngày phát hành:** 2026-12-01  
> **Service khởi tạo:** `CatalogService` (Port `8002`)  
> **Đối tượng tiếp nhận:** Team `UserService` (Port `8001`) · Team `Frontend` & `QA`  
> **Nguyên tắc thiết kế:** **0 EF Core Migration / 0 sửa Schema Database** ở mọi service — tận dụng tối đa bảng `ReputationLogs` hiện có của `UserService`.

---

## 1. Tóm tắt Vấn đề Cũ & Cách Giải quyết Mới

### 1.1 Các nguyên nhân gây lệch điểm trước đây
1. **Trùng khóa Idempotency (`IX_ReputationLogs_Idempotency`) giữa Đánh giá Sản phẩm và Đánh giá Shop:**
   - Cả hai luồng đều dùng `ReferenceId = "{orderId/subOrderId}"` và `ReferenceType = ReferenceType.Order` nên khi Buyer vừa đánh giá Shop vừa đánh giá Sản phẩm của cùng đơn hàng, bản ghi thứ hai bị nuốt âm thầm như duplicate (`IsDuplicate = true`).
2. **Đánh giá `3★` gửi nhầm reason `OrderCompleted` (+0):**
   - Trong `CatalogService`, `3★` trước đây gửi `reason = "OrderCompleted"` kèm `scoreDelta = 0`, gây nhiễu lịch sử và có nguy cơ chạm khóa idempotency.
3. **Sửa sao / Xóa / Ẩn (`HIDE`–`PUBLISH`) không bù trừ được điểm cũ:**
   - Endpoint `reputation-adjust` cũ chặn trùng vĩnh viễn theo `(UserId, TargetRole, ReferenceType, ReferenceId, Reason)` và chưa cập nhật `SellerPositiveReviews / SellerNegativeReviews`. Khi Buyer sửa `5★ → 1★`, sửa về `3★`, tự xóa review hoặc Admin `HIDE`, điểm uy tín Seller bị lệch vĩnh viễn.

### 1.2 Kiến trúc Giải pháp Cách 1 (0 Sửa DB — Chính xác 100%)
- **Quy định nghiệp vụ:** Cả **Đánh giá Sản phẩm (`CatalogService`)** và **Đánh giá Shop (`UserService`)** đều tác động vào `SellerScore` (`4★–5★: +1`, `3★: 0`, `2★: -1`, `1★: -2`). Luồng Seller đánh giá Buyer giữ nguyên.
- **Tách không gian `ReferenceId`:** Đánh giá Sản phẩm dùng tiền tố `"product-review:{reviewId:D}"` (tối đa `60` ký tự, tương thích cột `ReferenceId` `MaxLength(100)` của `ReputationLogs`), hoàn toàn không đụng khóa với Đánh giá Shop (`{subOrderId}`).
- **Đồng bộ theo trạng thái đích (State-Sync / Diff Compensation):** Thay vì gửi hiệu số mù từ `CatalogService`, `CatalogService` gửi trạng thái mới nhất của review sang `UserService`. `UserService` truy vấn `SUM(ChangeAmount)` trên các log của `product-review:{reviewId}` để tính chính xác `diff = targetDelta - netApplied`.

---

## 2. Thay đổi đã hoàn tất tại `CatalogService`

`CatalogService` đã cập nhật `IUserClient`, `UserClient` và `ProductReviewService` tại **đủ 4 điểm vòng đời** của bài đánh giá sản phẩm:

| Sự kiện | Điểm kích hoạt trong `ProductReviewService` | Payload `status` gửi sang `UserService` |
| :--- | :--- | :--- |
| Tạo review (`1..5★`) | `CreateReviewAsync` | `"Published"` |
| Sửa sao (`oldRating != request.Rating`, đang `Published`) | `UpdateReviewAsync` | `"Published"` |
| Xóa mềm review (nếu trước khi xóa đang `Published`) | `DeleteReviewAsync` | `"Deleted"` |
| Admin kiểm duyệt đổi trạng thái (`HIDE` / `PUBLISH`) | `ModerateReviewAsync` | `"Hidden"` / `"Published"` |

### Hợp đồng Endpoint mới mà `CatalogService` đang gọi
- **Method & Path:** `POST /api/v1/internal/users/product-review-reputation`
- **Request JSON Payload:**
  ```json
  {
    "sellerId": "11111111-1111-1111-1111-111111111111",
    "buyerId": "22222222-2222-2222-2222-222222222222",
    "productId": "33333333-3333-3333-3333-333333333333",
    "orderId": "44444444-4444-4444-4444-444444444444",
    "reviewId": "55555555-5555-5555-5555-555555555555",
    "ratingStar": 1,
    "status": "Published"
  }
  ```
- **Graceful Fallback trong giai đoạn chuyển tiếp:** Nếu `UserService` chưa deploy route mới (trả `404 NotFound`), với các review đang `"Published"` và khác `3★`, `CatalogService` tự động fallback về `POST /api/v1/internal/users/reputation-adjust` kèm `referenceId = "product-review:{reviewId:D}"` và `partnerUserId = buyerId` (đã bỏ hoàn toàn việc gửi `3★` với reason `OrderCompleted`).

---

## 3. Đặc tả Triển khai cho Team `UserService` (Không cần Migration DB)

> Toàn bộ thiết kế dưới đây khớp sẵn với kiến trúc `InternalUsersController`, `IInternalUserService`, `InternalUserService`, `ReputationScore`, `ReputationLog`, `ReputationRules` và `IX_ReputationLogs_Idempotency` hiện hành của `UserService`.

### 3.1 Thêm Request / Response DTO (`User.Application/Services/Internal/`)

```csharp
public sealed record SyncProductReviewReputationRequest
{
    [Required]
    public Guid SellerId { get; init; }

    public Guid BuyerId { get; init; }
    public Guid ProductId { get; init; }
    public Guid OrderId { get; init; }

    [Required]
    public Guid ReviewId { get; init; }

    [Range(1, 5)]
    public short RatingStar { get; init; }

    /// <summary>"Published" | "Hidden" | "Deleted"</summary>
    [Required]
    public string Status { get; init; } = "Published";
}

public sealed record SyncProductReviewReputationResponse
{
    public Guid SellerId { get; init; }
    public Guid ReviewId { get; init; }
    public int PreviousScore { get; init; }
    public int NewScore { get; init; }
    public int AppliedDelta { get; init; }
    public bool CooldownSuppressed { get; init; }
    public string NewTrustLevel { get; init; } = string.Empty;
}
```

### 3.2 Thêm Action trong `InternalUsersController.cs`

```csharp
[HttpPost("product-review-reputation")]
[ProducesResponseType(StatusCodes.Status200OK, Type = typeof(SyncProductReviewReputationResponse))]
public async Task<ActionResult<SyncProductReviewReputationResponse>> SyncProductReviewReputation(
    [FromBody] SyncProductReviewReputationRequest request,
    CancellationToken cancellationToken = default)
{
    var result = await _internalUserService!.SyncProductReviewReputationAsync(request, cancellationToken);
    return Ok(result);
}
```

### 3.3 Thuật toán chuẩn trong `InternalUserService.cs` (0 Sửa DB)

```csharp
public async Task<SyncProductReviewReputationResponse> SyncProductReviewReputationAsync(
    SyncProductReviewReputationRequest request,
    CancellationToken cancellationToken = default)
{
    await using var transaction = await BeginRelationalTransactionAsync(cancellationToken);
    await _dbContext.LockAuctionPaymentAsync(request.SellerId, Guid.Empty, cancellationToken);

    var user = await _dbContext.Users
        .Include(u => u.ReputationScore)
        .FirstOrDefaultAsync(u => u.Id == request.SellerId, cancellationToken)
        ?? throw new DomainException("USER_NOT_FOUND", "User account was not found for the specified identifier.", 404);

    var repScore = EnsureReputationScore(user);
    var baseRef = $"product-review:{request.ReviewId:D}";
    var seqPrefix = baseRef + ":";

    // Lấy toàn bộ lịch sử log của đúng review này (kể cả log từ fallback /reputation-adjust nếu có)
    var reviewLogs = await _dbContext.ReputationLogs
        .AsNoTracking()
        .Where(l =>
            l.UserId == request.SellerId &&
            l.TargetRole == TargetRole.Seller &&
            l.ReferenceType == ReferenceType.Order &&
            l.ReferenceId != null &&
            (l.ReferenceId == baseRef || l.ReferenceId.StartsWith(seqPrefix)))
        .OrderBy(l => l.CreatedAt)
        .ToListAsync(cancellationToken);

    // 1. Tổng điểm thực tế đã từng cộng/trừ vào SellerScore từ review này
    var netApplied = reviewLogs.Sum(l => l.ChangeAmount);

    // 2. Xác định polarity trước đó để cập nhật SellerPositiveReviews / SellerNegativeReviews chính xác
    var lastLog = reviewLogs.LastOrDefault();
    var prevPolarity = ParsePolarityFromLog(lastLog); // +1 (Positive), -1 (Negative), 0 (Neutral/None)

    var isPublished = string.Equals(request.Status?.Trim(), "Published", StringComparison.OrdinalIgnoreCase);
    var newPolarity = isPublished
        ? (request.RatingStar >= 4 ? 1 : (request.RatingStar <= 2 ? -1 : 0))
        : 0;

    // 3. Tính targetDelta chuẩn xác (kể cả Cooldown 7 ngày cho +1)
    var now = DateTimeOffset.UtcNow;
    var targetDelta = isPublished ? ReputationRules.GetReviewScoreDelta(request.RatingStar) : 0;
    var cooldownSuppressed = false;

    if (targetDelta > 0)
    {
        // Nếu chính review này đã từng nhận +1 trước đó (netApplied > 0), giữ nguyên quyền +1 khi edit 5★ ↔ 4★
        // hoặc admin PUBLISH lại; chỉ check Cooldown 7 ngày nếu review này chưa từng đóng góp điểm dương.
        var alreadyRewardedForThisReview = reviewLogs.Any(l => l.ChangeAmount > 0);
        if (!alreadyRewardedForThisReview && request.BuyerId != Guid.Empty)
        {
            var cooldownDays = await GetThresholdScoreAsync(
                "ANTI_FARMING_COOLDOWN_DAYS",
                ReputationRules.AntiFarmingCooldownDays,
                cancellationToken);
            var cutoff = now.AddDays(-cooldownDays);

            var recentlyRewardedFromBuyer = await _dbContext.ReputationLogs
                .AsNoTracking()
                .AnyAsync(l =>
                    l.UserId == request.SellerId &&
                    l.TargetRole == TargetRole.Seller &&
                    l.PartnerUserId == request.BuyerId &&
                    l.ChangeAmount > 0 &&
                    l.CreatedAt >= cutoff,
                    cancellationToken);

            if (recentlyRewardedFromBuyer)
            {
                targetDelta = 0;
                cooldownSuppressed = true;
            }
        }
    }

    var diff = targetDelta - netApplied;

    // 4. Không có bất kỳ thay đổi nào về điểm lẫn bộ đếm polarity -> idempotent no-op
    if (diff == 0 && prevPolarity == newPolarity && reviewLogs.Count > 0)
    {
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return new SyncProductReviewReputationResponse
        {
            SellerId = request.SellerId,
            ReviewId = request.ReviewId,
            PreviousScore = repScore.SellerScore,
            NewScore = repScore.SellerScore,
            AppliedDelta = 0,
            CooldownSuppressed = cooldownSuppressed,
            NewTrustLevel = repScore.SellerTrustLevel.ToEnumString()
        };
    }

    // 5. Cập nhật SellerScore (kẹp 0..100) + đồng bộ bộ đếm Positive/Negative
    var (oldScore, newScore, appliedDelta) = repScore.ApplyScoreChange(TargetRole.Seller, diff);

    var positiveDiff = (newPolarity == 1 ? 1 : 0) - (prevPolarity == 1 ? 1 : 0);
    var negativeDiff = (newPolarity == -1 ? 1 : 0) - (prevPolarity == -1 ? 1 : 0);
    repScore.SellerPositiveReviews = Math.Max(0, repScore.SellerPositiveReviews + positiveDiff);
    repScore.SellerNegativeReviews = Math.Max(0, repScore.SellerNegativeReviews + negativeDiff);

    // 6. Ghi log sequence mới: đảm bảo không bao giờ đụng IX_ReputationLogs_Idempotency
    var nextSeq = reviewLogs.Count + 1;
    var reason = diff > 0
        ? ReputationChangeReason.PositiveReview
        : (diff < 0 ? ReputationChangeReason.NegativeReview : ReputationChangeReason.ManualAdjustment);

    _dbContext.ReputationLogs.Add(new ReputationLog
    {
        Id = Guid.NewGuid(),
        UserId = request.SellerId,
        TargetRole = TargetRole.Seller,
        ChangeAmount = appliedDelta,
        ScoreAfter = newScore,
        Reason = reason,
        ReferenceType = ReferenceType.Order,
        ReferenceId = $"{baseRef}:seq:{nextSeq}", // Độ dài 59-61 ký tự <= MaxLength(100)
        PartnerUserId = request.BuyerId != Guid.Empty ? request.BuyerId : null,
        Note = $"ProductReview|status={request.Status}|rating={request.RatingStar}|pol={newPolarity}",
        CreatedAt = now,
        UpdatedAt = now
    });

    await _dbContext.SaveChangesAsync(cancellationToken);
    if (transaction is not null) await transaction.CommitAsync(cancellationToken);

    return new SyncProductReviewReputationResponse
    {
        SellerId = request.SellerId,
        ReviewId = request.ReviewId,
        PreviousScore = oldScore,
        NewScore = newScore,
        AppliedDelta = appliedDelta,
        CooldownSuppressed = cooldownSuppressed,
        NewTrustLevel = repScore.SellerTrustLevel.ToEnumString()
    };
}

private static int ParsePolarityFromLog(ReputationLog? log)
{
    if (log is null) return 0;
    if (!string.IsNullOrEmpty(log.Note))
    {
        if (log.Note.Contains("|pol=1", StringComparison.Ordinal)) return 1;
        if (log.Note.Contains("|pol=-1", StringComparison.Ordinal)) return -1;
        if (log.Note.Contains("|pol=0", StringComparison.Ordinal)) return 0;
    }

    // Hỗ trợ ngược nếu bản ghi đầu tiên được tạo qua route fallback /reputation-adjust
    return log.Reason == ReputationChangeReason.PositiveReview ? 1
         : log.Reason == ReputationChangeReason.NegativeReview ? -1
         : 0;
}
```

### 3.4 Giải thích các trường hợp biên đã được xử lý triệt để
- **Chạm đáy `0` hoặc đỉnh `100`:** `netApplied = SUM(ChangeAmount)` lấy đúng số điểm *đã thực sự thay đổi*, nên nếu Seller đang ở `100` nhận `5★` (`ChangeAmount = 0`) rồi Buyer xóa review, `diff = 0 - 0 = 0`, không bị trừ oan `1` điểm.
- **Lần đầu `5★` bị Cooldown 7 ngày (`ChangeAmount = 0`) rồi Buyer sửa thành `1★`:** `netApplied = 0`, `targetDelta = -2` $\implies$ `diff = -2` (điểm tiêu cực luôn áp dụng ngay, đúng quy tắc chống cày điểm).
- **Lần đầu `5★` bị Cooldown 7 ngày (`ChangeAmount = 0`) rồi Buyer xóa hoặc đổi về `3★`:** `targetDelta = 0` $\implies$ `diff = 0`, điểm giữ nguyên chuẩn xác, nhưng `SellerPositiveReviews` vẫn trừ `-1` về đúng thực tế.
- **Song song hai request (`LockAuctionPaymentAsync`):** Dùng lock theo `SellerId` giống hệt luồng `RevokeBuyerRefusalPenaltyAsync` trong `InternalUserService.cs` để tránh race condition khi tính `netApplied`.

---

## 4. Hướng dẫn cho Team `Frontend` & `QA`

### 4.1 Team Frontend (`team111_front`)
- **Không cần sửa mã nguồn UI.** Điểm trung bình sao sản phẩm (`ProductRatingStats`) và các API review ở Frontend hoạt động bình thường; việc đồng bộ uy tín diễn ra hoàn toàn ở tầng backend `CatalogService` $\leftrightarrow$ `UserService`.

### 4.2 Checklist Kiểm thử cho QA (sau khi cả 2 service deploy)
1. **Đánh giá cả Shop & Sản phẩm cùng 1 đơn hàng:** Cả 2 luồng đều ghi nhận uy tín Seller độc lập, không nuốt nhau.
2. **Đánh giá `3★`:** Không làm thay đổi `SellerScore` và không sinh log `OrderCompleted` thừa.
3. **Đổi sao ngược chiều (`5★` $\to$ `1★`):** `SellerScore` đổi từ `+1` thành `-2` (giảm ròng `3` điểm), `SellerPositiveReviews` `-1`, `SellerNegativeReviews` `+1`.
4. **Đổi sang `3★` hoặc Buyer tự xóa review (`DELETE /api/v1/reviews/{id}`):** Hoàn tác đúng phần điểm đã áp dụng trước đó (`0`).
5. **Admin `HIDE` $\to$ `PUBLISH` (`PATCH /api/v1/admin/reviews/{id}/moderate`):** Khi `HIDE` hoàn tác điểm; khi `PUBLISH` áp dụng lại đúng theo số sao (và giữ `+1` nếu review này đã qua Cooldown trước đó).
6. **Cooldown 7 ngày giữa cùng Buyer–Seller:** Đơn thứ 2 trong vòng 7 ngày đánh giá `5★` không cộng `+1`, nhưng đánh giá `1★` vẫn trừ `-2`; nếu xóa review `5★` bị cooldown đó thì không bị trừ oan `1` điểm.
