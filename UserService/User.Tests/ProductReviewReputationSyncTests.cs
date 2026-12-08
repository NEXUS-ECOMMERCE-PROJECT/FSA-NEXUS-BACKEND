namespace User.Tests;

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using User.Application.Services.Internal;
using User.Domain.Entities;
using User.Domain.Enums;
using User.Domain.Exceptions;
using User.Infrastructure.Persistence;
using Xunit;

public sealed class ProductReviewReputationSyncTests
{
    private static AppDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"product_review_sync_db_{Guid.NewGuid():N}")
            .Options;

        return new AppDbContext(options);
    }

    private static IMemoryCache CreateMemoryCache() => new MemoryCache(new MemoryCacheOptions());

    private static async Task<(Guid SellerId, Guid BuyerId)> SeedSellerAndBuyerAsync(
        AppDbContext dbContext,
        int initialSellerScore = 50)
    {
        var sellerId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();

        dbContext.Users.Add(new User
        {
            Id = sellerId,
            Email = $"seller_{sellerId:N}@nexus.local",
            PasswordHash = "hash",
            FirstName = "Seller",
            LastName = "Test",
            Status = UserStatus.Active
        });

        dbContext.ReputationScores.Add(new ReputationScore
        {
            Id = Guid.NewGuid(),
            UserId = sellerId,
            CurrentScore = 50,
            SellerScore = initialSellerScore
        });

        await dbContext.SaveChangesAsync();
        return (sellerId, buyerId);
    }

    [Fact]
    public async Task SyncProductReviewReputationAsync_CreateEditDeleteAndModerate_CompensatesNetScoreAndCounters()
    {
        using var dbContext = CreateInMemoryDbContext();
        using var cache = CreateMemoryCache();
        var service = new InternalUserService(dbContext, cache, NullLogger<InternalUserService>.Instance);
        var (sellerId, buyerId) = await SeedSellerAndBuyerAsync(dbContext, initialSellerScore: 50);
        var reviewId = Guid.NewGuid();

        // 1. Create 5★ -> +1 (50 -> 51), PositiveReviews = 1
        var created = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = reviewId,
            RatingStar = 5,
            Status = "Published"
        });
        Assert.Equal(51, created.NewScore);
        Assert.Equal(1, created.AppliedDelta);

        var score = await dbContext.ReputationScores.AsNoTracking().FirstAsync(s => s.UserId == sellerId);
        Assert.Equal(1, score.SellerPositiveReviews);
        Assert.Equal(0, score.SellerNegativeReviews);

        // 2. Idempotent repeat with same state -> no-op
        var repeated = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = reviewId,
            RatingStar = 5,
            Status = "Published"
        });
        Assert.Equal(51, repeated.NewScore);
        Assert.Equal(0, repeated.AppliedDelta);
        Assert.Equal(1, await dbContext.ReputationLogs.CountAsync(l => l.UserId == sellerId));

        // 3. Edit 5★ -> 1★ -> net -3 (51 -> 48), Positive = 0, Negative = 1
        var editedTo1 = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = reviewId,
            RatingStar = 1,
            Status = "Published"
        });
        Assert.Equal(48, editedTo1.NewScore);
        Assert.Equal(-3, editedTo1.AppliedDelta);

        score = await dbContext.ReputationScores.AsNoTracking().FirstAsync(s => s.UserId == sellerId);
        Assert.Equal(0, score.SellerPositiveReviews);
        Assert.Equal(1, score.SellerNegativeReviews);

        // 4. Edit 1★ -> 3★ -> net +2 (48 -> 50), Positive = 0, Negative = 0
        var editedTo3 = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = reviewId,
            RatingStar = 3,
            Status = "Published"
        });
        Assert.Equal(50, editedTo3.NewScore);
        Assert.Equal(2, editedTo3.AppliedDelta);

        score = await dbContext.ReputationScores.AsNoTracking().FirstAsync(s => s.UserId == sellerId);
        Assert.Equal(0, score.SellerPositiveReviews);
        Assert.Equal(0, score.SellerNegativeReviews);

        // 5. Edit 3★ -> 5★ (retains +1 since this review already earned +1 previously) -> 51
        var editedBackTo5 = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = reviewId,
            RatingStar = 5,
            Status = "Published"
        });
        Assert.Equal(51, editedBackTo5.NewScore);
        Assert.Equal(1, editedBackTo5.AppliedDelta);

        // 6. Admin HIDE -> reverts +1 (51 -> 50), Positive = 0
        var hidden = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = reviewId,
            RatingStar = 5,
            Status = "Hidden"
        });
        Assert.Equal(50, hidden.NewScore);
        Assert.Equal(-1, hidden.AppliedDelta);

        // 7. Admin PUBLISH -> reapplies +1 (50 -> 51), Positive = 1
        var republished = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = reviewId,
            RatingStar = 5,
            Status = "Published"
        });
        Assert.Equal(51, republished.NewScore);
        Assert.Equal(1, republished.AppliedDelta);

        // 8. Buyer Delete -> reverts +1 (51 -> 50), Positive = 0
        var deleted = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = reviewId,
            RatingStar = 5,
            Status = "Deleted"
        });
        Assert.Equal(50, deleted.NewScore);
        Assert.Equal(-1, deleted.AppliedDelta);

        score = await dbContext.ReputationScores.AsNoTracking().FirstAsync(s => s.UserId == sellerId);
        Assert.Equal(0, score.SellerPositiveReviews);
        Assert.Equal(0, score.SellerNegativeReviews);
    }

    [Fact]
    public async Task SyncProductReviewReputationAsync_WhenClampedAt100_DeleteDoesNotDeductUnappliedPoint()
    {
        using var dbContext = CreateInMemoryDbContext();
        using var cache = CreateMemoryCache();
        var service = new InternalUserService(dbContext, cache, NullLogger<InternalUserService>.Instance);
        var (sellerId, buyerId) = await SeedSellerAndBuyerAsync(dbContext, initialSellerScore: 100);
        var reviewId = Guid.NewGuid();

        var created = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = reviewId,
            RatingStar = 5,
            Status = "Published"
        });
        Assert.Equal(100, created.NewScore);
        Assert.Equal(0, created.AppliedDelta);

        var deleted = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = reviewId,
            RatingStar = 5,
            Status = "Deleted"
        });
        Assert.Equal(100, deleted.NewScore);
        Assert.Equal(0, deleted.AppliedDelta);

        var score = await dbContext.ReputationScores.AsNoTracking().FirstAsync(s => s.UserId == sellerId);
        Assert.Equal(0, score.SellerPositiveReviews);
    }

    [Fact]
    public async Task SyncProductReviewReputationAsync_Cooldown_OrderCompletedDoesNotBlockReview_SecondReviewSuppressedButNegativeApplies()
    {
        using var dbContext = CreateInMemoryDbContext();
        using var cache = CreateMemoryCache();
        var service = new InternalUserService(dbContext, cache, NullLogger<InternalUserService>.Instance);
        var (sellerId, buyerId) = await SeedSellerAndBuyerAsync(dbContext, initialSellerScore: 50);

        // OrderCompleted +1 from same buyer should NOT suppress first 5★ review
        await service.ApplyInternalReputationAdjustAsync(new InternalReputationAdjustRequest
        {
            UserId = sellerId,
            TargetRole = TargetRole.Seller,
            PartnerUserId = buyerId,
            ScoreDelta = 1,
            Reason = ReputationChangeReason.OrderCompleted,
            ReferenceType = ReferenceType.Order,
            ReferenceId = "SUB-001"
        });

        var review1 = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = Guid.NewGuid(),
            RatingStar = 5,
            Status = "Published"
        });
        Assert.False(review1.CooldownSuppressed);
        Assert.Equal(1, review1.AppliedDelta);
        Assert.Equal(52, review1.NewScore);

        // Second 5★ review from same buyer within 7 days -> CooldownSuppressed = true
        var review2Id = Guid.NewGuid();
        var review2 = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = review2Id,
            RatingStar = 5,
            Status = "Published"
        });
        Assert.True(review2.CooldownSuppressed);
        Assert.Equal(0, review2.AppliedDelta);
        Assert.Equal(52, review2.NewScore);

        var score = await dbContext.ReputationScores.AsNoTracking().FirstAsync(s => s.UserId == sellerId);
        Assert.Equal(2, score.SellerPositiveReviews);

        // Editing that cooldown-suppressed 5★ to 1★ still deducts -2
        var review2To1 = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = review2Id,
            RatingStar = 1,
            Status = "Published"
        });
        Assert.Equal(-2, review2To1.AppliedDelta);
        Assert.Equal(50, review2To1.NewScore);

        score = await dbContext.ReputationScores.AsNoTracking().FirstAsync(s => s.UserId == sellerId);
        Assert.Equal(1, score.SellerPositiveReviews);
        Assert.Equal(1, score.SellerNegativeReviews);
    }

    [Fact]
    public async Task SyncProductReviewReputationAsync_BackwardCompatibleWithFallbackAdjustLog()
    {
        using var dbContext = CreateInMemoryDbContext();
        using var cache = CreateMemoryCache();
        var service = new InternalUserService(dbContext, cache, NullLogger<InternalUserService>.Instance);
        var (sellerId, buyerId) = await SeedSellerAndBuyerAsync(dbContext, initialSellerScore: 50);
        var reviewId = Guid.NewGuid();

        // Simulate legacy 404 fallback log created via /reputation-adjust
        await service.ApplyInternalReputationAdjustAsync(new InternalReputationAdjustRequest
        {
            UserId = sellerId,
            TargetRole = TargetRole.Seller,
            PartnerUserId = buyerId,
            ScoreDelta = 1,
            Reason = ReputationChangeReason.PositiveReview,
            ReferenceType = ReferenceType.Order,
            ReferenceId = $"product-review:{reviewId:D}"
        });

        // Now Buyer edits 5★ -> 1★ via new endpoint
        var result = await service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
        {
            SellerId = sellerId,
            BuyerId = buyerId,
            ReviewId = reviewId,
            RatingStar = 1,
            Status = "Published"
        });
        Assert.Equal(51, result.PreviousScore);
        Assert.Equal(48, result.NewScore);
        Assert.Equal(-3, result.AppliedDelta);
    }

    [Fact]
    public async Task SyncProductReviewReputationAsync_InvalidStatus_ThrowsDomainException()
    {
        using var dbContext = CreateInMemoryDbContext();
        using var cache = CreateMemoryCache();
        var service = new InternalUserService(dbContext, cache, NullLogger<InternalUserService>.Instance);
        var (sellerId, buyerId) = await SeedSellerAndBuyerAsync(dbContext, initialSellerScore: 50);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.SyncProductReviewReputationAsync(new SyncProductReviewReputationRequest
            {
                SellerId = sellerId,
                BuyerId = buyerId,
                ReviewId = Guid.NewGuid(),
                RatingStar = 5,
                Status = "InvalidStatus"
            }));

        Assert.Equal("VAL_INVALID_INPUT", ex.ErrorCode);
    }
}
