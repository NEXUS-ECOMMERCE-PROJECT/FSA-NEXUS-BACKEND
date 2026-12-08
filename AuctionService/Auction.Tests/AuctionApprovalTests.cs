namespace Auction.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Auction.Application.Common;
using Auction.Application.Common.Models;
using Auction.Application.Interfaces;
using Auction.Application.Services.Auction;
using Auction.Application.Services.Deposit;
using Auction.Domain.Entities;
using Auction.Domain.Enums;
using Auction.Domain.Exceptions;
using Auction.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using Xunit;

public class AuctionApprovalTests
{
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static (AuctionService Service, AppDbContext Db, Mock<ICatalogSync> CatalogSync) CreateSut(
        DateTimeOffset now, DbContextOptions<AppDbContext>? options = null, Mock<ICatalogClient>? catalog = null)
    {
        options ??= new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"auction-approval-{Guid.NewGuid()}")
            .Options;
        var db = new AppDbContext(options);

        catalog ??= new Mock<ICatalogClient>();
        var users = new Mock<IUserClient>();
        users.Setup(client => client.GetPublicInfosAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<Guid> ids, CancellationToken _) =>
                ids.ToDictionary(id => id, id => new UserPublicInfo(id, "N***", false)));
        users.Setup(client => client.GetAuctionDepositProfileAsync(It.IsAny<Guid>(), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, bool _, CancellationToken _) =>
                new UserAuctionDepositProfile(id, "ACTIVE", 75, false, 0, false, null, null, null));
        var wallet = new Mock<IWalletClient>();
        var notifier = new Mock<IAuctionNotifier>();
        var notifications = new Mock<INotificationClient>();
        var catalogSync = new Mock<ICatalogSync>();
        var commerceSync = new Mock<ICommerceSync>();
        var deposits = new Mock<IDepositService>();

        var service = new AuctionService(
            db, catalog.Object, users.Object, wallet.Object, new FixedTimeProvider(now),
            notifier.Object, notifications.Object, catalogSync.Object, commerceSync.Object, deposits.Object);

        return (service, db, catalogSync);
    }

    private static async Task<Auction> SeedPendingAuctionAsync(AppDbContext db, Guid sellerId, DateTimeOffset startAt, DateTimeOffset endAt, DateTimeOffset now)
    {
        var id = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var auction = new Auction
        {
            Id = id,
            ProductId = productId,
            SkuId = Guid.NewGuid(),
            SellerId = sellerId,
            SnapshotProductTitle = "Vintage Watch",
            StartPriceAmount = 1_000_000m,
            BidStepAmount = 100_000m,
            ScheduledStartAt = startAt,
            OriginalEndAt = endAt,
            AntiSnipingExtensionMinutes = 5,
            MaxExtensionCount = 3,
            CreatedBy = sellerId,
            UpdatedBy = sellerId,
            CreatedAt = now.AddHours(-2),
            UpdatedAt = now.AddHours(-2),
            AuctionState = new AuctionState
            {
                Id = Guid.NewGuid(),
                AuctionId = id,
                Status = AuctionStatus.PendingApproval,
                ScheduledEndAt = endAt,
                RowVersion = 1,
                CreatedAt = now.AddHours(-2),
                UpdatedAt = now.AddHours(-2)
            },
            ProductOpenAuction = new ProductOpenAuction
            {
                Id = Guid.NewGuid(),
                ProductId = productId,
                AuctionId = id,
                CreatedAt = now.AddHours(-2),
                UpdatedAt = now.AddHours(-2)
            }
        };

        db.Auctions.Add(auction);
        await db.SaveChangesAsync();
        return auction;
    }

    [Fact]
    public async Task PendingApproval_SellerCanChangePricesAndMinimumButCannotChangeSchedule()
    {
        var now = new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
        var (service, db, _) = CreateSut(now);
        var seller = new ActorContext(Guid.NewGuid(), "trace-2", "127.0.0.1");
        var auction = await SeedPendingAuctionAsync(db, seller.UserId, now.AddMinutes(-10), now.AddHours(2), now);

        var reschedule = () => service.UpdateAsync(seller, auction.Id,
            new UpdateAuctionRequest(null, null, now.AddHours(1), now.AddHours(3)));
        (await reschedule.Should().ThrowAsync<DomainException>()).Which.ErrorCode.Should().Be("AUCTION_SCHEDULE_IMMUTABLE");

        var updated = await service.UpdateAsync(seller, auction.Id,
            new UpdateAuctionRequest(2_000_000, null, null, null, MinReputationToBid: 65));
        updated.Status.Should().Be(AuctionStatus.PendingApproval);
        auction.StartPriceAmount.Should().Be(2_000_000);
        auction.MinReputationToBid.Should().Be(65);
        auction.ScheduledStartAt.Should().Be(now.AddMinutes(-10));
        auction.OriginalEndAt.Should().Be(now.AddHours(2));

        var poorReputation = new UserAuctionDepositProfile(Guid.NewGuid(), "ACTIVE", 64, false, 0, false, null, null, null);
        var join = () => DepositProfileGuard.EnsureCanJoin(poorReputation, auction.MinReputationToBid);
        join.Should().Throw<DomainException>().Which.ErrorCode.Should().Be("BIDDER_REPUTATION_TOO_LOW");
    }

    [Fact]
    public async Task ApprovedAuction_RejectsSellerEditsEvenBeforeStart()
    {
        var now = DateTimeOffset.UtcNow;
        var (service, db, _) = CreateSut(now);
        var seller = new ActorContext(Guid.NewGuid(), "seller-trace", "127.0.0.1");
        var admin = new ActorContext(Guid.NewGuid(), "admin-trace", "127.0.0.1");
        var auction = await SeedPendingAuctionAsync(db, seller.UserId, now.AddHours(1), now.AddHours(3), now);

        await service.ApproveAuctionAsync(admin, auction.Id);
        var update = () => service.UpdateAsync(seller, auction.Id, new UpdateAuctionRequest(2_000_000, null, null, null));

        (await update.Should().ThrowAsync<DomainException>()).Which.ErrorCode.Should().Be("AUCTION_NOT_EDITABLE");
        auction.StartPriceAmount.Should().Be(1_000_000);
    }

    [AuctionWorkspacePostgresFact]
    public async Task SellerEditRacingStaffApproval_RejectsTheStaleWrite()
    {
        var now = DateTimeOffset.UtcNow;
        var connection = Environment.GetEnvironmentVariable("AUCTION_SELLER_WORKSPACE_TEST_DB")
            ?? throw new InvalidOperationException("A disposable PostgreSQL database is required.");
        var builder = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection);

        var (_, db, _) = CreateSut(now, builder.Options);
        await using var disposableDb = db;
        await db.Database.EnsureCreatedAsync();
        var seller = new ActorContext(Guid.NewGuid(), "seller-trace", "127.0.0.1");
        var staff = new ActorContext(Guid.NewGuid(), "staff-trace", "127.0.0.1");
        var auction = await SeedPendingAuctionAsync(db, seller.UserId, now.AddHours(1), now.AddHours(3), now);

        builder.AddInterceptors(new TwoAuctionWrites());
        var (sellerService, sellerDb, _) = CreateSut(now, builder.Options);
        var (staffService, staffDb, _) = CreateSut(now, builder.Options);
        await using var disposableSellerDb = sellerDb;
        await using var disposableStaffDb = staffDb;
        var conflicts = await Task.WhenAll(
            ErrorCode(() => sellerService.UpdateAsync(seller, auction.Id, new UpdateAuctionRequest(2_000_000, null, null, null))),
            ErrorCode(() => staffService.ApproveAuctionAsync(staff, auction.Id)));

        conflicts.Should().ContainSingle(error => error == "CONCURRENT_UPDATE");
        conflicts.Should().ContainSingle(error => error == null);

        db.ChangeTracker.Clear();
        var persisted = await db.Auctions.Include(item => item.AuctionState).SingleAsync(item => item.Id == auction.Id);
        persisted.AuctionState!.Status.Should().Be(conflicts[1] is null ? AuctionStatus.Scheduled : AuctionStatus.PendingApproval);
        persisted.StartPriceAmount.Should().Be(conflicts[0] is null ? 2_000_000m : 1_000_000m);

        static async Task<string?> ErrorCode(Func<Task> write)
        {
            try { await write(); return null; }
            catch (DomainException error) { return error.ErrorCode; }
        }
    }

    private sealed class TwoAuctionWrites : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _arrivals) == 2) _ready.TrySetResult();
            await _ready.Task.WaitAsync(TimeSpan.FromSeconds(8), cancellationToken);
            return result;
        }
    }

    [Fact]
    public async Task SellerWorkspace_RanksAcrossPagesAndFiltersBidsWithoutRevealingUsers()
    {
        var now = DateTimeOffset.UtcNow;
        var connection = Environment.GetEnvironmentVariable("AUCTION_SELLER_WORKSPACE_TEST_DB");
        var options = connection is null ? null : new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
        var (service, db, _) = CreateSut(now, options);
        await using var disposableDb = db;
        if (options is not null) await db.Database.EnsureCreatedAsync();

        var seller = Guid.NewGuid();
        var auction = await SeedPendingAuctionAsync(db, seller, now.AddHours(1), now.AddHours(3), now);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var third = Guid.NewGuid();
        var oldKey = AddBid(first, 1, 1000);
        var runnerUpKey = AddBid(second, 2, 2000);
        AddBid(third, 3, 2000);
        var bestKey = AddBid(first, 4, 3000);
        AddBid(third, 5, 9000, invalidated: true);
        db.AuctionDeposits.Add(new AuctionDeposit
        {
            Id = Guid.NewGuid(), AuctionId = auction.Id, BidderId = second, Amount = 100, RatePercent = 5,
            PolicyVersion = 1, Status = DepositStatus.Authorized
        });
        await db.SaveChangesAsync();

        var rank = await service.ListSellerParticipantsAsync(seller, auction.Id, null, 2, 1, default);
        var secondPlace = rank.Items.Should().ContainSingle().Subject;
        secondPlace.Rank.Should().Be(2);
        secondPlace.BidKey.Should().Be(runnerUpKey);
        secondPlace.DisplayName.Should().Be("N***");
        secondPlace.Reputation.Should().Be(75);
        secondPlace.DepositAmount.Should().Be(100);
        rank.Pagination.TotalCount.Should().Be(3);

        var targeted = await service.ListSellerParticipantsAsync(seller, auction.Id, oldKey, 1, 1, default);
        var leader = targeted.Items.Should().ContainSingle().Subject;
        leader.Rank.Should().Be(1);
        leader.BidKey.Should().Be(bestKey);
        leader.BidCount.Should().Be(2);

        var history = await service.ListSellerWorkspaceBidsAsync(seller, auction.Id, oldKey, true, 1, 20, default);
        history.Items.Select(bid => bid.BidKey).Should().Equal(oldKey, bestKey);
        var forbidden = () => service.ListSellerParticipantsAsync(Guid.NewGuid(), auction.Id, null, 1, 20, default);
        (await forbidden.Should().ThrowAsync<DomainException>()).Which.StatusCode.Should().Be(403);

        Guid AddBid(Guid bidder, int sequence, decimal amount, bool invalidated = false)
        {
            var id = Guid.NewGuid();
            var at = now.AddSeconds(sequence);
            db.Bids.Add(new Bid
            {
                Id = id, AuctionId = auction.Id, BidderId = bidder, BidSeq = sequence, Amount = amount, PlacedAt = at
            });
            db.BidHistories.Add(new BidHistory
            {
                Id = Guid.NewGuid(), AuctionId = auction.Id, BidderId = bidder, BidId = id, SequenceNo = sequence,
                Amount = amount, PlacedAt = at, IsInvalidated = invalidated
            });
            return id;
        }
    }

    [Fact]
    public async Task PublicList_AppliesCategoriesBeforeCountingAndPaging()
    {
        var now = new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
        var catalog = new Mock<ICatalogClient>();
        var (service, db, _) = CreateSut(now, catalog: catalog);
        await using var _db = db;
        var seller = Guid.NewGuid();
        var matched = await SeedPendingAuctionAsync(db, seller, now, now.AddHours(1), now);
        var excluded = await SeedPendingAuctionAsync(db, seller, now.AddMinutes(1), now.AddHours(1), now);
        matched.AuctionState!.Status = AuctionStatus.Running;
        excluded.AuctionState!.Status = AuctionStatus.Running;
        await db.SaveChangesAsync();
        var categories = new[] { Guid.NewGuid(), Guid.NewGuid() };
        catalog.Setup(client => client.MatchAuctionCategoriesAsync(
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 2),
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(categories)),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { matched.ProductId });

        var page = await service.ListActiveAuctionsAsync(1, 1, new AuctionListFilter(Keyword: "watch", CategoryIds: categories));

        page.Pagination.TotalCount.Should().Be(1);
        page.Items.Should().ContainSingle().Which.AuctionId.Should().Be(matched.Id);
    }

    [Fact]
    public async Task SellerStatistics_MatchThePublicShopListAndStatusFilters()
    {
        var now = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var (service, db, _) = CreateSut(now);
        await using var cleanup = db;
        var seller = Guid.NewGuid();
        var statuses = new[] { AuctionStatus.Running, AuctionStatus.Settled, AuctionStatus.Failed,
            AuctionStatus.Scheduled, AuctionStatus.Cancelled, AuctionStatus.Draft, AuctionStatus.PendingApproval };

        foreach (var status in statuses)
        {
            var auction = await SeedPendingAuctionAsync(db, seller, now, now.AddHours(1), now);
            auction.AuctionState!.Status = status;
        }
        var deleted = await SeedPendingAuctionAsync(db, seller, now, now.AddHours(1), now);
        deleted.AuctionState!.Status = AuctionStatus.Running;
        deleted.AuctionState.IsDeleted = true;
        var anotherSeller = await SeedPendingAuctionAsync(db, Guid.NewGuid(), now, now.AddHours(1), now);
        anotherSeller.AuctionState!.Status = AuctionStatus.Running;
        await db.SaveChangesAsync();

        var stats = await service.GetSellerAuctionStatisticsAsync(seller);
        stats.TotalAuctions.Should().Be(5);
        stats.RunningAuctions.Should().Be(1);
        stats.SuccessfulAuctions.Should().Be(1);
        stats.FailedAuctions.Should().Be(1);
        stats.SuccessRate.Should().Be(50m);

        var all = await service.ListActiveAuctionsAsync(1, 20, new AuctionListFilter(SellerId: seller));
        all.Pagination.TotalCount.Should().Be(stats.TotalAuctions);
        all.Items.Should().OnlyContain(item => item.SellerId == seller);
        foreach (var status in new[] { AuctionStatus.Running, AuctionStatus.Settled, AuctionStatus.Failed })
        {
            var list = await service.ListActiveAuctionsAsync(1, 20, new AuctionListFilter(Status: status.ToString(), SellerId: seller));
            list.Items.Should().ContainSingle().Which.Status.Should().Be(status);
        }
    }

    [Fact]
    public async Task PublicList_NeverExposesPendingApproval_EvenWhenExplicitlyFiltered()
    {
        var now = new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
        var (service, db, _) = CreateSut(now);
        var sellerId = Guid.NewGuid();

        await SeedPendingAuctionAsync(db, sellerId, now.AddHours(1), now.AddHours(3), now);

        var publicDefault = await service.ListActiveAuctionsAsync(1, 20, new AuctionListFilter());
        var publicExplicit = await service.ListActiveAuctionsAsync(1, 20, new AuctionListFilter(Status: "PendingApproval"));
        var adminList = await service.ListAdminAuctionsAsync(1, 20, status: "PENDING_APPROVAL");

        publicDefault.Items.Should().BeEmpty();
        publicExplicit.Items.Should().BeEmpty();
        adminList.Items.Should().HaveCount(1);
    }

    [Fact]
    public async Task RejectAuction_RequiresValReason_CancelsAndUnlocksCatalogProduct()
    {
        var now = new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
        var (service, db, catalogSync) = CreateSut(now);
        var sellerId = Guid.NewGuid();
        var adminActor = new ActorContext(Guid.NewGuid(), "trace-3", "127.0.0.1");

        var auction = await SeedPendingAuctionAsync(db, sellerId, now.AddHours(1), now.AddHours(3), now);

        var missingReason = () => service.RejectAuctionAsync(adminActor, auction.Id, new RejectAuctionRequest("   "));
        (await missingReason.Should().ThrowAsync<DomainException>())
            .Which.ErrorCode.Should().Be("VAL_REASON_REQUIRED");

        var rejected = await service.RejectAuctionAsync(adminActor, auction.Id, new RejectAuctionRequest("Giá khởi điểm không hợp lệ"));
        rejected.FromStatus.Should().Be(AuctionStatus.PendingApproval);
        rejected.Status.Should().Be(AuctionStatus.Cancelled);

        (await db.ProductOpenAuctions.AnyAsync(p => p.AuctionId == auction.Id)).Should().BeFalse();
        catalogSync.Verify(c => c.UnlockProduct(auction.ProductId, auction.Id), Times.Once);
    }
}


public sealed class AuctionWorkspacePostgresFactAttribute : FactAttribute
{
    public AuctionWorkspacePostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AUCTION_SELLER_WORKSPACE_TEST_DB")))
            Skip = "Set AUCTION_SELLER_WORKSPACE_TEST_DB to a disposable PostgreSQL database.";
    }
}
