namespace Auction.Tests;

using Auction.Application.Common;
using Auction.Application.Common.Models;
using Auction.Application.Interfaces;
using Auction.Application.Services.Auction;
using Auction.Application.Services.AuctionLifecycle;
using Auction.Application.Services.Deposit;
using Auction.Domain.Entities;
using Auction.Domain.Enums;
using Auction.Domain.Exceptions;
using Auction.Domain.Rules;
using Auction.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

public sealed class SecondChanceLifecycleTests
{
    [Theory]
    [InlineData("seller")]
    [InlineData("none")]
    [InlineData("paid")]
    [InlineData("decline-active-offer")]
    [InlineData("reserve-above")]
    [InlineData("reserve-equal")]
    [InlineData("reserve-approve")]
    [InlineData("reserve-timeout")]
    [InlineData("reserve-reject")]
    public async Task HoldsOnlyTopTwoAndRequiresAnOpenOfferBeforeTheRunnerUpCanRespond(string earlyDecision)
    {
        var now = new DateTimeOffset(2026, 12, 2, 11, 0, 0, TimeSpan.Zero);
        var clock = new FixedClock(now);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var notifier = Mock.Of<IAuctionNotifier>();
        var notifications = new Mock<INotificationClient>();
        var catalogSync = Mock.Of<ICatalogSync>();
        var commerce = Mock.Of<ICommerceSync>();
        var deposits = Mock.Of<IDepositService>();
        var catalog = new Mock<ICatalogClient>();
        catalog.Setup(x => x.CheckProductAuctionEligibilityAsync(It.IsAny<Guid>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, bool _, CancellationToken _) => new CatalogProductEligibility(id, true, "InAuction", null));
        var users = new Mock<IUserClient>();
        users.Setup(x => x.GetAuctionDepositProfileAsync(It.IsAny<Guid>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, bool _, CancellationToken _) => new UserAuctionDepositProfile(id, "ACTIVE", 80, false, 0, false, null, null, null));
        var lifecycle = new AuctionLifecycleService(db, clock, notifier, notifications.Object, catalogSync, catalog.Object, commerce, users.Object, deposits);
        var wallet = new Mock<IWalletClient>();
        var depositWorker = new DepositService(db, users.Object, wallet.Object, notifications.Object,
            DepositOptions.Default, clock, NullLogger<DepositService>.Instance);
        var service = new AuctionService(db, catalog.Object, users.Object, wallet.Object, clock,
            notifier, notifications.Object, catalogSync, commerce, deposits);

        var auctionId = Guid.NewGuid();
        var seller = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var third = Guid.NewGuid();
        var state = new AuctionState { Id = Guid.NewGuid(), AuctionId = auctionId, Status = AuctionStatus.Running, ScheduledEndAt = now, RowVersion = 1 };
        decimal? reserve = earlyDecision switch
        {
            "reserve-above" => 110m,
            "reserve-equal" => 120m,
            "reserve-approve" or "reserve-reject" or "reserve-timeout" => 130m,
            _ => null
        };
        db.Auctions.Add(new Auction
        {
            Id = auctionId, ProductId = Guid.NewGuid(), SellerId = seller, SnapshotProductTitle = "Watch",
            StartPriceAmount = 100m, BidStepAmount = 10m, ScheduledStartAt = now.AddHours(-1), OriginalEndAt = now,
            AuctionState = state, ReservePriceAmount = reserve
        });
        AddBid(third, 1, 110m);
        AddBid(second, 2, 120m);
        AddBid(first, 3, 130m);
        AddBid(first, 4, 140m);
        var firstDeposit = AddDeposit(first);
        var secondDeposit = AddDeposit(second);
        var thirdDeposit = AddDeposit(third);
        await db.SaveChangesAsync();

        Assert.True(await lifecycle.EndAuctionAsync(auctionId));
        var offer = await db.AuctionWinnerOffers.SingleAsync();
        Assert.Equal(second, offer.BidderId);
        Assert.Equal(120m, offer.Amount);
        Assert.Equal(AuctionWinnerOfferStatus.WaitingForWinner, offer.Status);
        Assert.Equal(now.AddHours(24), (await db.AuctionSettlements.SingleAsync()).PaymentDeadlineAt);
        Assert.Equal(DepositStatus.Authorized, firstDeposit.Status);
        Assert.Equal(DepositStatus.Authorized, secondDeposit.Status);
        Assert.Equal(DepositStatus.Released, thirdDeposit.Status);
        notifications.Verify(x => x.NotifyAuctionLosers(It.Is<AuctionLosersNotification>(n =>
            n.LoserUserIds.Count == 1 && n.LoserUserIds.Contains(third))), Times.Once);

        var runner = new ActorContext(second);
        var rejection = await Assert.ThrowsAsync<DomainException>(() =>
            service.AcceptSecondChanceOfferAsync(runner, auctionId, Guid.NewGuid().ToString(), new(120m)));
        Assert.Equal("OFFER_ALREADY_RESOLVED", rejection.ErrorCode);

        var earlyDecline = await Assert.ThrowsAsync<DomainException>(() =>
            service.DeclineSecondChanceOfferAsync(runner, auctionId, Guid.NewGuid().ToString(), new(null)));
        Assert.Equal("OFFER_ALREADY_RESOLVED", earlyDecline.ErrorCode);
        Assert.Equal(AuctionWinnerOfferStatus.WaitingForWinner, offer.Status);
        Assert.Equal(DepositStatus.Authorized, secondDeposit.Status);

        if (earlyDecision == "seller")
        {
            await service.DeclineSecondChanceOfferAsync(new ActorContext(seller), auctionId, Guid.NewGuid().ToString(), new(null));
            Assert.Equal(AuctionStatus.Ended, state.Status);
            Assert.Equal(DepositStatus.Authorized, firstDeposit.Status);
            Assert.Equal(DepositStatus.Released, secondDeposit.Status);
            notifications.Verify(x => x.NotifyRunnerUpDepositHeld(It.Is<RunnerUpDepositHeldNotification>(n =>
                n.RunnerUpUserId == second && n.SellerClosed)), Times.Once);
        }

        if (earlyDecision == "paid")
        {
            await service.HandlePaymentStatusAsync(auctionId,
                new(Guid.NewGuid(), first, SettlementPaymentStatus.Paid, 140m, now, "first-paid"));
            Assert.Equal(AuctionWinnerOfferStatus.Expired, offer.Status);
            Assert.Equal(DepositPendingAction.Release, secondDeposit.PendingAction);
            Assert.Equal("OrderPayment", firstDeposit.PendingPurpose);
            return;
        }

        var firstOutcome = earlyDecision == "reserve-timeout"
            ? SettlementPaymentStatus.PaymentTimedOut : SettlementPaymentStatus.Failed;
        if (firstOutcome == SettlementPaymentStatus.PaymentTimedOut)
            clock.Current = now.AddHours(24).AddMinutes(1);
        await service.HandlePaymentStatusAsync(auctionId,
            new(Guid.NewGuid(), first, firstOutcome, 140m, null, "first-unpaid"));
        Assert.Equal("Forfeit", firstDeposit.PendingPurpose);

        if (earlyDecision == "seller")
        {
            Assert.Equal(AuctionStatus.Failed, state.Status);
            Assert.Equal(DepositPendingAction.Release, secondDeposit.PendingAction);
            return;
        }

        Assert.Equal(AuctionStatus.Ended, state.Status);
        Assert.Equal(AuctionWinnerOfferStatus.Pending, offer.Status);
        if (earlyDecision is "reserve-approve" or "reserve-reject" or "reserve-timeout")
        {
            Assert.Equal(AuctionSettlementStatus.AwaitingSellerApproval, (await db.AuctionSettlements.SingleAsync()).Status);
            var runnerResult = await service.GetResultAsync(auctionId, second);
            Assert.Equal("ApprovalPending", runnerResult.SecondChance?.Status);
            var ownOffer = await service.GetMySecondChanceOfferAsync(auctionId, second);
            Assert.Equal("ApprovalPending", ownOffer.Status);
            Assert.Null(ownOffer.OrderId);
            Assert.Null(ownOffer.PaymentDeadlineAt);
            Assert.Empty((await service.ListMyWinnerOffersAsync(second)).Items);
            notifications.Verify(x => x.NotifyReserveApprovalNeeded(It.Is<ReserveApprovalNeededNotification>(notice =>
                notice.SellerUserId == seller && notice.HighestBidAmount == 120m && notice.ReservePriceAmount == 130m)), Times.Once);
            notifications.Verify(x => x.NotifyReplacementWinnerOffer(It.IsAny<ReplacementWinnerOfferNotification>()), Times.Never);
            var prematureResponse = await Assert.ThrowsAsync<DomainException>(() =>
                service.DeclineSecondChanceOfferAsync(runner, auctionId, Guid.NewGuid().ToString(), new(null)));
            Assert.Equal("OFFER_AWAITING_SELLER_APPROVAL", prematureResponse.ErrorCode);

            if (earlyDecision == "reserve-reject")
            {
                await service.RejectBelowReserveAsync(new ActorContext(seller), auctionId, null);
                Assert.Equal(AuctionStatus.Failed, state.Status);
                Assert.Equal(AuctionWinnerOfferStatus.Expired, offer.Status);
                Assert.Equal(DepositPendingAction.Release, secondDeposit.PendingAction);
                Assert.Equal("Forfeit", firstDeposit.PendingPurpose);
                notifications.Verify(x => x.NotifyReplacementWinnerOffer(It.IsAny<ReplacementWinnerOfferNotification>()), Times.Never);
                return;
            }

            await service.ApproveBelowReserveAsync(new ActorContext(seller), auctionId);
            Assert.Equal("Offered", (await service.GetResultAsync(auctionId, second)).SecondChance?.Status);
            Assert.Equal("Offered", (await service.GetMySecondChanceOfferAsync(auctionId, second)).Status);
            Assert.Single((await service.ListMyWinnerOffersAsync(second)).Items);
        }
        else
        {
            notifications.Verify(x => x.NotifyReserveApprovalNeeded(It.IsAny<ReserveApprovalNeededNotification>()), Times.Never);
        }

        notifications.Verify(x => x.NotifyReplacementWinnerOffer(It.Is<ReplacementWinnerOfferNotification>(n =>
            n.OfferId == offer.Id && n.BidderUserId == second && n.Amount == 120m)), Times.Once);
        await depositWorker.ProcessDueDepositRetriesAsync(10);
        wallet.Verify(x => x.CaptureDepositHoldAsync(It.IsAny<string>(), It.IsAny<CaptureDepositHoldCommand>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(DepositStatus.Authorized, secondDeposit.Status);
        if (earlyDecision == "decline-active-offer")
        {
            await service.DeclineSecondChanceOfferAsync(runner, auctionId, Guid.NewGuid().ToString(), new(null));
            Assert.Equal(AuctionStatus.Failed, state.Status);
            Assert.Equal(DepositPendingAction.Release, secondDeposit.PendingAction);
            Assert.Equal("Forfeit", firstDeposit.PendingPurpose);
            return;
        }
        var accepted = await service.AcceptSecondChanceOfferAsync(runner, auctionId, Guid.NewGuid().ToString(), new(120m));
        Assert.Equal(120m, (await db.AuctionResults.SingleAsync()).FinalPriceAmount);
        Assert.Equal(clock.Current.AddHours(24), accepted.PaymentDeadlineAt);
        Assert.Equal(100m, accepted.AmountToPay);
        await service.HandlePaymentStatusAsync(auctionId,
            new(Guid.NewGuid(), second, SettlementPaymentStatus.Failed, 120m, null, "runner-up-declines", "SECOND_CHANCE"));
        Assert.Equal(AuctionStatus.Failed, state.Status);
        Assert.Equal("Forfeit", firstDeposit.PendingPurpose);
        Assert.Equal("Forfeit", secondDeposit.PendingPurpose);
        await depositWorker.ProcessDueDepositRetriesAsync(10);
        await depositWorker.ProcessDueDepositRetriesAsync(10);
        var sellerShare = 20m * DepositRules.DefaultPolicy.SellerPercent / 100m;
        wallet.Verify(x => x.CaptureDepositHoldAsync(It.IsAny<string>(), It.Is<CaptureDepositHoldCommand>(command =>
            command.Purpose == "Forfeit" && command.TotalAmount == 20m && command.OrderId == null &&
            command.Transfers.Any(part => part.DestinationUserId == seller && part.Amount == sellerShare) &&
            command.Transfers.Any(part => part.DestinationType == "PLATFORM" && part.Amount == 20m - sellerShare)),
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));

        void AddBid(Guid bidder, int index, decimal price)
        {
            var bidId = Guid.NewGuid();
            db.Bids.Add(new Bid { Id = bidId, AuctionId = auctionId, BidderId = bidder, BidSeq = index, Amount = price, PlacedAt = now.AddMinutes(-1) });
            db.BidHistories.Add(new BidHistory
            {
                Id = Guid.NewGuid(), AuctionId = auctionId, BidderId = bidder, BidId = bidId,
                SequenceNo = index, Amount = price, PlacedAt = now.AddMinutes(-1)
            });
        }

        AuctionDeposit AddDeposit(Guid bidder)
        {
            var deposit = new AuctionDeposit
            {
                Id = Guid.NewGuid(), AuctionId = auctionId, BidderId = bidder, Amount = 20m,
                RatePercent = 10m, PolicyVersion = 1, Status = DepositStatus.Authorized, GatewayReference = bidder.ToString()
            };
            db.AuctionDeposits.Add(deposit);
            return deposit;
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Current;
    }
}
