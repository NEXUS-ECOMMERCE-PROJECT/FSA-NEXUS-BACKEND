namespace Catalog.Application.Services.Review;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Catalog.Domain.Exceptions;
using Catalog.Application.Common.Extensions;
using Catalog.Application.Common.Models;
using Catalog.Application.Interfaces;
using Catalog.Domain.Entities;
using Catalog.Domain.Enums;

public sealed class ProductReviewService : IProductReviewService
{
    public const int MaxReviewPeriodDays = 30;

    private readonly ICatalogDbContext _dbContext;
    private readonly IImageStorageService _imageStorageService;
    private readonly IUserClient _userClient;
    private readonly INotificationClient _notificationClient;
    private readonly ILogger<ProductReviewService> _logger;

    public ProductReviewService(
        ICatalogDbContext dbContext,
        IImageStorageService imageStorageService,
        IUserClient userClient,
        INotificationClient notificationClient,
        ILogger<ProductReviewService> logger)
    {
        _dbContext = dbContext;
        _imageStorageService = imageStorageService;
        _userClient = userClient;
        _notificationClient = notificationClient;
        _logger = logger;
    }

    public async Task<ProductRatingSummaryDto> GetRatingSummaryAsync(
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        var productExists = await _dbContext.Products
            .AnyAsync(p => p.Id == productId && !p.IsDeleted, cancellationToken);

        if (!productExists)
        {
            throw new EntityNotFoundException("PRODUCT_NOT_FOUND", "Product", productId);
        }

        var stats = await _dbContext.ProductRatingStats
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.ProductId == productId && !s.IsDeleted, cancellationToken);

        var starCounts = await _dbContext.ProductReviews
            .AsNoTracking()
            .Where(r => r.ProductId == productId && r.Status == ReviewStatus.Published && !r.IsDeleted)
            .GroupBy(r => r.Rating)
            .Select(g => new { Rating = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        int star5 = starCounts.FirstOrDefault(x => x.Rating == 5)?.Count ?? 0;
        int star4 = starCounts.FirstOrDefault(x => x.Rating == 4)?.Count ?? 0;
        int star3 = starCounts.FirstOrDefault(x => x.Rating == 3)?.Count ?? 0;
        int star2 = starCounts.FirstOrDefault(x => x.Rating == 2)?.Count ?? 0;
        int star1 = starCounts.FirstOrDefault(x => x.Rating == 1)?.Count ?? 0;

        return new ProductRatingSummaryDto(
            productId,
            stats?.AvgRating,
            stats?.ReviewCount ?? 0,
            stats?.StarSum ?? 0,
            new StarDistributionDto(star5, star4, star3, star2, star1));
    }

    public async Task<PagedData<ProductReviewDto>> GetProductReviewsAsync(
        Guid productId,
        ReviewListQuery query,
        CancellationToken cancellationToken = default)
    {
        var productExists = await _dbContext.Products
            .AnyAsync(p => p.Id == productId && !p.IsDeleted, cancellationToken);

        if (!productExists)
        {
            throw new EntityNotFoundException("PRODUCT_NOT_FOUND", "Product", productId);
        }

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 10 : (query.PageSize > 50 ? 50 : query.PageSize);

        if (query.Rating.HasValue && (query.Rating.Value < 1 || query.Rating.Value > 5))
        {
            throw new BusinessRuleValidationException("VAL_INVALID_RATING", "Rating filter must be between 1 and 5.");
        }

        var dbQuery = _dbContext.ProductReviews
            .AsNoTracking()
            .Where(r => r.ProductId == productId && r.Status == ReviewStatus.Published && !r.IsDeleted);

        if (query.Rating.HasValue)
        {
            dbQuery = dbQuery.Where(r => r.Rating == query.Rating.Value);
        }

        dbQuery = (query.SortBy?.ToLowerInvariant()) switch
        {
            "highest_rating" => dbQuery.OrderByDescending(r => r.Rating).ThenByDescending(r => r.CreatedAt),
            "lowest_rating" => dbQuery.OrderBy(r => r.Rating).ThenByDescending(r => r.CreatedAt),
            _ => dbQuery.OrderByDescending(r => r.CreatedAt)
        };

        var totalItems = await dbQuery.CountAsync(cancellationToken);
        var reviews = await dbQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var items = reviews.Select(r => new ProductReviewDto(
            r.Id,
            r.ProductId,
            r.BuyerId,
            r.Rating,
            r.Comment,
            DeserializeImages(r.ReviewImages),
            r.Status.ToString(),
            r.CreatedAt,
            r.UpdatedAt)).ToList();

        return new PagedData<ProductReviewDto>(items, PaginationMetadata.Create(page, pageSize, totalItems));
    }

    public async Task<ProductReviewEligibilityDto> GetEligibilityAsync(
        Guid productId,
        Guid orderId,
        Guid buyerId,
        CancellationToken cancellationToken = default)
    {
        var product = await _dbContext.Products
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == productId && !p.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException("PRODUCT_NOT_FOUND", "Product", productId);

        var purchase = await _dbContext.PurchaseRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.BuyerId == buyerId && p.ProductId == productId && p.OrderId == orderId && !p.IsDeleted,
                cancellationToken);

        if (purchase is null)
        {
            return new ProductReviewEligibilityDto(false, false, "PURCHASE_NOT_FOUND", null, null);
        }

        var existing = await _dbContext.ProductReviews
            .AsNoTracking()
            .Where(r => r.PurchaseRecordId == purchase.Id && !r.IsDeleted)
            .Select(r => (Guid?)r.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var expiresAt = purchase.CompletedAt.AddDays(MaxReviewPeriodDays);
        string? reason = existing is not null ? "ALREADY_REVIEWED"
            : product.Status == ProductStatus.Banned ? "PRODUCT_BANNED"
            : DateTimeOffset.UtcNow > expiresAt ? "REVIEW_WINDOW_EXPIRED"
            : null;

        return new ProductReviewEligibilityDto(reason is null, existing is not null, reason, existing, expiresAt);
    }

    public async Task<IReadOnlyList<MyProductReviewDto>> GetMyReviewsAsync(
        Guid productId,
        Guid buyerId,
        CancellationToken cancellationToken = default)
    {
        var rows = await _dbContext.ProductReviews
            .AsNoTracking()
            .Include(r => r.PurchaseRecord)
            .Where(r => r.ProductId == productId && r.BuyerId == buyerId && !r.IsDeleted)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(cancellationToken);

        return rows.Select(r => new MyProductReviewDto(
            r.Id,
            r.ProductId,
            r.PurchaseRecord?.OrderId ?? Guid.Empty,
            r.Rating,
            r.Comment,
            DeserializeImages(r.ReviewImages),
            r.Status.ToString(),
            r.CreatedAt,
            r.UpdatedAt)).ToList();
    }

    public async Task<ProductReviewDto> CreateReviewAsync(
        Guid productId,
        CreateProductReviewRequest request,
        Guid currentUserId,
        IReadOnlyList<FileUploadModel>? reviewImages = null,
        CancellationToken cancellationToken = default)
    {
        if (request.Rating < 1 || request.Rating > 5)
        {
            throw new BusinessRuleValidationException("VAL_INVALID_INPUT", "Rating must be between 1 and 5 stars.");
        }

        var product = await _dbContext.Products
            .FirstOrDefaultAsync(p => p.Id == productId && !p.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException("PRODUCT_NOT_FOUND", "Product", productId);

        if (product.Status == ProductStatus.Banned)
        {
            throw new BusinessRuleValidationException("PRODUCT_BANNED", "Cannot review a banned product.", 400);
        }

        var purchase = await _dbContext.PurchaseRecords
            .FirstOrDefaultAsync(p => p.BuyerId == currentUserId
                                   && p.ProductId == productId
                                   && p.OrderId == request.OrderId
                                   && !p.IsDeleted, cancellationToken);

        if (purchase == null)
        {
            throw new BusinessRuleValidationException(
                "PURCHASE_NOT_FOUND",
                "You can only review products from your completed purchases.",
                403);
        }

        var now = DateTimeOffset.UtcNow;
        if ((now - purchase.CompletedAt) > TimeSpan.FromDays(MaxReviewPeriodDays))
        {
            throw new BusinessRuleValidationException(
                "REVIEW_WINDOW_EXPIRED",
                "The review period for this purchase has expired. Reviews must be submitted within 30 days of completion.",
                400);
        }

        var alreadyReviewed = await _dbContext.ProductReviews
            .AnyAsync(r => r.PurchaseRecordId == purchase.Id && !r.IsDeleted, cancellationToken);

        if (alreadyReviewed)
        {
            throw new BusinessRuleValidationException(
                "ALREADY_REVIEWED",
                "This purchase has already been reviewed.",
                409);
        }

        // Upload review images if provided
        List<string>? imageUrls = null;
        if (reviewImages != null && reviewImages.Count > 0)
        {
            imageUrls = new List<string>();
            foreach (var file in reviewImages)
            {
                var uploadResult = await _imageStorageService.UploadAsync(
                    file.Stream,
                    file.FileName,
                    folder: "reviews",
                    cancellationToken: cancellationToken);

                if (!string.IsNullOrWhiteSpace(uploadResult?.Url))
                {
                    imageUrls.Add(uploadResult.Url);
                }
            }
        }

        var review = new ProductReview
        {
            Id = Guid.NewGuid(),
            PurchaseRecordId = purchase.Id,
            ProductId = productId,
            BuyerId = currentUserId,
            Rating = request.Rating,
            Comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim(),
            ReviewImages = imageUrls != null && imageUrls.Count > 0 ? JsonSerializer.Serialize(imageUrls) : null,
            Status = ReviewStatus.Published,
            CreatedAt = now,
            UpdatedAt = now,
            IsDeleted = false
        };

        _dbContext.ProductReviews.Add(review);

        var stats = await _dbContext.ProductRatingStats
            .FirstOrDefaultAsync(s => s.ProductId == productId && !s.IsDeleted, cancellationToken);

        if (stats == null)
        {
            stats = new ProductRatingStats
            {
                Id = Guid.NewGuid(),
                ProductId = productId,
                StarSum = request.Rating,
                ReviewCount = 1,
                AvgRating = request.Rating,
                CreatedAt = now,
                UpdatedAt = now,
                IsDeleted = false
            };
            _dbContext.ProductRatingStats.Add(stats);
        }
        else
        {
            stats.StarSum += request.Rating;
            stats.ReviewCount += 1;
            stats.AvgRating = Math.Round((decimal)stats.StarSum / stats.ReviewCount, 2);
            stats.UpdatedAt = now;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "[ProductReviewService] Created review '{ReviewId}' for product '{ProductId}' by buyer '{BuyerId}'. Rating: {Rating}, New Avg: {AvgRating}",
            review.Id, productId, currentUserId, request.Rating, stats.AvgRating);

        // Adjust reputation of Seller based on review rating via UserService
        if (product.SellerId != Guid.Empty)
        {
            await _userClient.SyncProductReviewReputationAsync(
                product.SellerId,
                currentUserId,
                productId,
                request.OrderId,
                review.Id,
                request.Rating,
                "Published",
                cancellationToken);

            // Send In-App notification to Seller regarding the new review (1★ to 5★)
            string title;
            string body;
            var commentSnippet = string.IsNullOrWhiteSpace(request.Comment) ? "Không có nhận xét" : request.Comment.Trim();

            if (request.Rating >= 4)
            {
                title = $"Sản phẩm nhận được đánh giá mới ({request.Rating} sao) ⭐";
                body = $"Khách hàng vừa đánh giá {request.Rating} sao cho sản phẩm '{product.Name}'. Nhận xét: '{commentSnippet}'. Cảm ơn bạn đã cung cấp dịch vụ tốt!";
            }
            else if (request.Rating == 3)
            {
                title = "Sản phẩm nhận được đánh giá 3 sao";
                body = $"Khách hàng vừa đánh giá 3 sao cho sản phẩm '{product.Name}'. Nhận xét: '{commentSnippet}'.";
            }
            else
            {
                title = $"Cảnh báo: Sản phẩm nhận đánh giá tiêu cực ({request.Rating} sao)";
                body = $"Khách hàng vừa đánh giá {request.Rating} sao cho sản phẩm '{product.Name}'. Nhận xét: '{commentSnippet}'. Đánh giá này có thể làm giảm điểm uy tín Shop, bạn nên kiểm tra và chủ động hỗ trợ khách hàng.";
            }

            await _notificationClient.SendInAppNotificationAsync(
                product.SellerId,
                title,
                body,
                "NEW_PRODUCT_REVIEW",
                $"{{\"productId\":\"{productId}\",\"reviewId\":\"{review.Id}\",\"rating\":{request.Rating},\"orderId\":\"{request.OrderId}\"}}",
                cancellationToken);
        }

        return new ProductReviewDto(
            review.Id,
            review.ProductId,
            review.BuyerId,
            review.Rating,
            review.Comment,
            imageUrls,
            review.Status.ToString(),
            review.CreatedAt,
            null);
    }

    public async Task<ProductReviewDto> UpdateReviewAsync(
        Guid reviewId,
        UpdateProductReviewRequest request,
        Guid currentUserId,
        IReadOnlyList<FileUploadModel>? reviewImages = null,
        CancellationToken cancellationToken = default)
    {
        if (request.Rating < 1 || request.Rating > 5)
        {
            throw new BusinessRuleValidationException("VAL_INVALID_INPUT", "Rating must be between 1 and 5 stars.");
        }

        var review = await _dbContext.ProductReviews
            .Include(r => r.PurchaseRecord)
            .Include(r => r.Product)
            .FirstOrDefaultAsync(r => r.Id == reviewId && !r.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException("REVIEW_NOT_FOUND", "ProductReview", reviewId);

        if (review.BuyerId != currentUserId)
        {
            throw new BusinessRuleValidationException("FORBIDDEN", "You can only edit your own reviews.", 403);
        }

        if (review.Status == ReviewStatus.Hidden)
        {
            throw new BusinessRuleValidationException("REVIEW_HIDDEN", "Cannot edit a review that has been hidden by moderators.", 400);
        }

        var now = DateTimeOffset.UtcNow;
        if ((now - review.CreatedAt) > TimeSpan.FromDays(MaxReviewPeriodDays))
        {
            throw new BusinessRuleValidationException(
                "REVIEW_UPDATE_EXPIRED",
                "You can only edit your review within 30 days of posting.",
                400);
        }

        var oldRating = review.Rating;
        review.Rating = request.Rating;
        review.Comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
        review.UpdatedAt = now;

        // Upload new review images if provided
        List<string>? updatedImages = null;
        if (reviewImages != null && reviewImages.Count > 0)
        {
            updatedImages = new List<string>();
            foreach (var file in reviewImages)
            {
                var uploadResult = await _imageStorageService.UploadAsync(
                    file.Stream,
                    file.FileName,
                    folder: "reviews",
                    cancellationToken: cancellationToken);

                if (!string.IsNullOrWhiteSpace(uploadResult?.Url))
                {
                    updatedImages.Add(uploadResult.Url);
                }
            }
            review.ReviewImages = JsonSerializer.Serialize(updatedImages);
        }
        else
        {
            updatedImages = DeserializeImages(review.ReviewImages);
        }

        if (oldRating != request.Rating)
        {
            var stats = await _dbContext.ProductRatingStats
                .FirstOrDefaultAsync(s => s.ProductId == review.ProductId && !s.IsDeleted, cancellationToken);

            if (stats != null && stats.ReviewCount > 0)
            {
                stats.StarSum = stats.StarSum - oldRating + request.Rating;
                stats.AvgRating = Math.Round((decimal)stats.StarSum / stats.ReviewCount, 2);
                stats.UpdatedAt = now;
            }
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        if (oldRating != request.Rating && review.Status == ReviewStatus.Published)
        {
            var sellerId = review.Product?.SellerId ?? Guid.Empty;
            var orderId = review.PurchaseRecord?.OrderId ?? Guid.Empty;
            if (sellerId != Guid.Empty)
            {
                await _userClient.SyncProductReviewReputationAsync(
                    sellerId,
                    review.BuyerId,
                    review.ProductId,
                    orderId,
                    review.Id,
                    request.Rating,
                    "Published",
                    cancellationToken);
            }
        }

        _logger.LogInformation(
            "[ProductReviewService] Updated review '{ReviewId}' by buyer '{BuyerId}'. Rating changed: {OldRating} -> {NewRating}",
            review.Id, currentUserId, oldRating, request.Rating);

        return new ProductReviewDto(
            review.Id,
            review.ProductId,
            review.BuyerId,
            review.Rating,
            review.Comment,
            updatedImages,
            review.Status.ToString(),
            review.CreatedAt,
            review.UpdatedAt);
    }

    public async Task DeleteReviewAsync(
        Guid reviewId,
        Guid currentUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default)
    {
        var review = await _dbContext.ProductReviews
            .Include(r => r.Product)
            .Include(r => r.PurchaseRecord)
            .FirstOrDefaultAsync(r => r.Id == reviewId && !r.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException("REVIEW_NOT_FOUND", "ProductReview", reviewId);

        if (!isAdmin && review.BuyerId != currentUserId)
        {
            throw new BusinessRuleValidationException("FORBIDDEN", "You can only delete your own reviews.", 403);
        }

        var now = DateTimeOffset.UtcNow;
        var wasPublished = review.Status == ReviewStatus.Published;
        review.IsDeleted = true;
        review.DeletedAt = now;

        if (wasPublished)
        {
            var stats = await _dbContext.ProductRatingStats
                .FirstOrDefaultAsync(s => s.ProductId == review.ProductId && !s.IsDeleted, cancellationToken);

            if (stats != null && stats.ReviewCount > 0)
            {
                stats.StarSum -= review.Rating;
                stats.ReviewCount -= 1;
                stats.AvgRating = stats.ReviewCount > 0
                    ? Math.Round((decimal)stats.StarSum / stats.ReviewCount, 2)
                    : null;
                stats.UpdatedAt = now;
            }
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        var sellerId = review.Product?.SellerId ?? Guid.Empty;
        if (wasPublished && sellerId != Guid.Empty)
        {
            await _userClient.SyncProductReviewReputationAsync(
                sellerId,
                review.BuyerId,
                review.ProductId,
                review.PurchaseRecord?.OrderId ?? Guid.Empty,
                review.Id,
                review.Rating,
                "Deleted",
                cancellationToken);
        }

        _logger.LogInformation(
            "[ProductReviewService] Soft deleted review '{ReviewId}' by user '{UserId}' (IsAdmin: {IsAdmin})",
            review.Id, currentUserId, isAdmin);
    }

    public async Task<ProductReviewDto> ModerateReviewAsync(
        Guid reviewId,
        ModerateReviewRequest request,
        Guid adminId,
        CancellationToken cancellationToken = default)
    {
        var review = await _dbContext.ProductReviews
            .Include(r => r.Product)
            .Include(r => r.PurchaseRecord)
            .FirstOrDefaultAsync(r => r.Id == reviewId && !r.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException("REVIEW_NOT_FOUND", "ProductReview", reviewId);

        var action = request.Action?.Trim().ToUpperInvariant();
        var now = DateTimeOffset.UtcNow;

        var stats = await _dbContext.ProductRatingStats
            .FirstOrDefaultAsync(s => s.ProductId == review.ProductId && !s.IsDeleted, cancellationToken);

        var oldStatus = review.Status;

        if (action == "HIDE")
        {
            if (review.Status != ReviewStatus.Hidden)
            {
                review.Status = ReviewStatus.Hidden;
                review.UpdatedAt = now;

                if (stats != null && stats.ReviewCount > 0)
                {
                    stats.StarSum -= review.Rating;
                    stats.ReviewCount -= 1;
                    stats.AvgRating = stats.ReviewCount > 0
                        ? Math.Round((decimal)stats.StarSum / stats.ReviewCount, 2)
                        : null;
                    stats.UpdatedAt = now;
                }
            }
        }
        else if (action == "PUBLISH")
        {
            if (review.Status != ReviewStatus.Published)
            {
                review.Status = ReviewStatus.Published;
                review.UpdatedAt = now;

                if (stats == null)
                {
                    stats = new ProductRatingStats
                    {
                        Id = Guid.NewGuid(),
                        ProductId = review.ProductId,
                        StarSum = review.Rating,
                        ReviewCount = 1,
                        AvgRating = review.Rating,
                        CreatedAt = now,
                        UpdatedAt = now,
                        IsDeleted = false
                    };
                    _dbContext.ProductRatingStats.Add(stats);
                }
                else
                {
                    stats.StarSum += review.Rating;
                    stats.ReviewCount += 1;
                    stats.AvgRating = Math.Round((decimal)stats.StarSum / stats.ReviewCount, 2);
                    stats.UpdatedAt = now;
                }
            }
        }
        else
        {
            throw new BusinessRuleValidationException("VAL_INVALID_ACTION", "Action must be either 'HIDE' or 'PUBLISH'.", 400);
        }

        _dbContext.AddAuditLog(
            AuditAction.ReviewModerate,
            "ProductReview",
            review.Id.ToString(),
            oldValues: new { Status = oldStatus.ToString() },
            newValues: new { Status = review.Status.ToString(), Reason = request.Reason },
            userId: adminId.ToString());

        await _dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "[ProductReviewService] Moderated review '{ReviewId}' to status '{Status}' by admin '{AdminId}'",
            review.Id, review.Status, adminId);

        var sellerId = review.Product?.SellerId ?? Guid.Empty;
        if (oldStatus != review.Status && sellerId != Guid.Empty)
        {
            var reviewStatus = review.Status == ReviewStatus.Published ? "Published" : "Hidden";
            await _userClient.SyncProductReviewReputationAsync(
                sellerId,
                review.BuyerId,
                review.ProductId,
                review.PurchaseRecord?.OrderId ?? Guid.Empty,
                review.Id,
                review.Rating,
                reviewStatus,
                cancellationToken);
        }

        // Send In-App notification to Buyer if review is hidden by moderators
        if (action == "HIDE" && review.BuyerId != Guid.Empty)
        {
            var noteReason = string.IsNullOrWhiteSpace(request.Reason) ? "Vi phạm quy chuẩn cộng đồng" : request.Reason.Trim();
            var prodName = review.Product?.Name ?? "sản phẩm";

            await _notificationClient.SendInAppNotificationAsync(
                review.BuyerId,
                "Bài đánh giá của bạn đã bị ẩn",
                $"Bài đánh giá của bạn cho sản phẩm '{prodName}' đã bị ẩn bởi Quản trị viên do vi phạm quy chuẩn cộng đồng. Ghi chú: {noteReason}.",
                "REVIEW_HIDDEN",
                $"{{\"reviewId\":\"{review.Id}\",\"productId\":\"{review.ProductId}\",\"reason\":\"{noteReason}\"}}",
                cancellationToken);
        }

        return new ProductReviewDto(
            review.Id,
            review.ProductId,
            review.BuyerId,
            review.Rating,
            review.Comment,
            DeserializeImages(review.ReviewImages),
            review.Status.ToString(),
            review.CreatedAt,
            review.UpdatedAt);
    }

    public async Task<PurchaseRecordDto> SyncPurchaseRecordAsync(
        SyncPurchaseRecordRequest request,
        CancellationToken cancellationToken = default)
    {
        var productExists = await _dbContext.Products
            .AnyAsync(p => p.Id == request.ProductId && !p.IsDeleted, cancellationToken);

        if (!productExists)
        {
            throw new EntityNotFoundException("PRODUCT_NOT_FOUND", "Product", request.ProductId);
        }

        var existing = await _dbContext.PurchaseRecords
            .FirstOrDefaultAsync(p => p.BuyerId == request.BuyerId
                                   && p.OrderId == request.OrderId
                                   && p.ProductId == request.ProductId
                                   && !p.IsDeleted, cancellationToken);

        if (existing != null)
        {
            return new PurchaseRecordDto(
                existing.Id,
                existing.BuyerId,
                existing.OrderId,
                existing.ProductId,
                existing.CompletedAt,
                existing.CreatedAt);
        }

        var now = DateTimeOffset.UtcNow;
        var purchase = new PurchaseRecord
        {
            Id = Guid.NewGuid(),
            BuyerId = request.BuyerId,
            OrderId = request.OrderId,
            ProductId = request.ProductId,
            CompletedAt = request.CompletedAt ?? now,
            CreatedAt = now,
            UpdatedAt = now,
            IsDeleted = false
        };

        _dbContext.PurchaseRecords.Add(purchase);
        await _dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "[ProductReviewService] Synced purchase record '{PurchaseId}' for buyer '{BuyerId}', order '{OrderId}', product '{ProductId}'",
            purchase.Id, purchase.BuyerId, purchase.OrderId, purchase.ProductId);

        return new PurchaseRecordDto(
            purchase.Id,
            purchase.BuyerId,
            purchase.OrderId,
            purchase.ProductId,
            purchase.CompletedAt,
            purchase.CreatedAt);
    }

    public async Task<PagedData<ProductReviewDto>> GetAdminReviewsAsync(
        AdminReviewListQuery query,
        CancellationToken cancellationToken = default)
    {
        var safePage = query.Page < 1 ? 1 : query.Page;
        var safePageSize = query.PageSize < 1 ? 20 : (query.PageSize > 100 ? 100 : query.PageSize);

        var q = _dbContext.ProductReviews
            .AsNoTracking()
            .Where(r => !r.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Status) && Enum.TryParse<ReviewStatus>(query.Status, true, out var statusEnum))
        {
            q = q.Where(r => r.Status == statusEnum);
        }

        if (query.Rating.HasValue && query.Rating.Value >= 1 && query.Rating.Value <= 5)
        {
            q = q.Where(r => r.Rating == query.Rating.Value);
        }

        if (query.ProductId.HasValue && query.ProductId.Value != Guid.Empty)
        {
            q = q.Where(r => r.ProductId == query.ProductId.Value);
        }

        if (query.BuyerId.HasValue && query.BuyerId.Value != Guid.Empty)
        {
            q = q.Where(r => r.BuyerId == query.BuyerId.Value);
        }

        var totalCount = await q.CountAsync(cancellationToken);

        var isAsc = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        q = (query.SortBy?.ToLowerInvariant()) switch
        {
            "rating" => isAsc ? q.OrderBy(r => r.Rating).ThenByDescending(r => r.CreatedAt) : q.OrderByDescending(r => r.Rating).ThenByDescending(r => r.CreatedAt),
            _ => isAsc ? q.OrderBy(r => r.CreatedAt) : q.OrderByDescending(r => r.CreatedAt)
        };

        var rows = await q
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .ToListAsync(cancellationToken);

        var items = rows.Select(r => new ProductReviewDto(
            r.Id,
            r.ProductId,
            r.BuyerId,
            r.Rating,
            r.Comment,
            DeserializeImages(r.ReviewImages),
            r.Status.ToString(),
            r.CreatedAt,
            r.UpdatedAt
        )).ToList();

        return new PagedData<ProductReviewDto>(
            items,
            PaginationMetadata.Create(safePage, safePageSize, totalCount));
    }

    private static List<string>? DeserializeImages(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json);
        }
        catch
        {
            return null;
        }
    }
}
