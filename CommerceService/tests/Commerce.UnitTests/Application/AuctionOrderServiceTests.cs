namespace Commerce.UnitTests.Application;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using Commerce.Application.Interfaces;
using Commerce.Application.Services.AuctionOrder;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;
using Commerce.Domain.Exceptions;
using Commerce.UnitTests.Common;

public class AuctionOrderServiceTests
{
    private readonly TestCommerceDbContext _dbContext;
    private readonly Mock<IWalletClient> _walletClientMock = new();
    private readonly Mock<IFulfillmentClient> _fulfillmentClientMock = FulfillmentMocks.WithConfirmedLocations();
    private readonly Mock<IAuctionClient> _auctionClientMock = new();
    private readonly Mock<ICatalogClient> _catalogClientMock = new();
    private readonly Mock<IUserClient> _userClientMock = new();
    private readonly Mock<ILogger<AuctionOrderService>> _loggerMock = new();
    private readonly AuctionOrderService _service;

    public AuctionOrderServiceTests()
    {
        _dbContext = TestDbContextFactory.CreateInMemoryDbContext();
        _service = new AuctionOrderService(
            _dbContext,
            _walletClientMock.Object,
            _fulfillmentClientMock.Object,
            _auctionClientMock.Object,
            _catalogClientMock.Object,
            _userClientMock.Object,
            _loggerMock.Object);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_ShouldRoundTheFeeToWholeVnd_SoTheIdentityStaysExact()
    {
        var request = new AuctionSettlementRequest(
            AuctionId: Guid.NewGuid(), WinnerId: Guid.NewGuid(), SellerId: Guid.NewGuid(), WinningBidId: Guid.NewGuid(), ProductId: Guid.NewGuid(),
            SkuId: null, ProductName: "Odd price", ProductImageUrl: "https://example.com/x.png", SkuAttributes: "{}",
            WinningAmount: 1000010m, // 5% = 50,000.5 -> 50,001 (halves away from zero)
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24));

        var result = await _service.ReceiveSettlementAsync(request);

        var order = await _dbContext.AuctionOrders.FindAsync(result.Response.OrderId);
        order!.PlatformFeeAmount.Should().Be(50001m);
        order.SellerReceiveAmount.Should().Be(950009m);
        (order.PlatformFeeAmount + order.SellerReceiveAmount).Should().Be(order.WinningAmount);
        order.PlatformFeePercent.Should().Be(5m);
        order.PlatformFeeAmount.Should().Be(decimal.Round(order.PlatformFeeAmount, 0));
    }

    [Fact]
    public async Task ReceiveSettlementAsync_ValidRequest_CreatesAuctionOrderWithAOOrderNoAndPendingPaymentStatus()
    {
        // Arrange
        var auctionId = Guid.NewGuid();
        var winnerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var winningBidId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var deadline = DateTimeOffset.UtcNow.AddHours(24);

        var request = new AuctionSettlementRequest(
            AuctionId: auctionId,
            WinnerId: winnerId,
            SellerId: sellerId,
            WinningBidId: winningBidId,
            ProductId: productId,
            SkuId: null,
            ProductName: "Vintage Mechanical Watch",
            ProductImageUrl: "https://example.com/watch.png",
            SkuAttributes: "{\"color\":\"gold\"}",
            WinningAmount: 2000000m,
            PaymentDeadlineAt: deadline
        );

        // Act
        var result = await _service.ReceiveSettlementAsync(request);

        // Assert
        result.Should().NotBeNull();
        result.IsNewlyCreated.Should().BeTrue();
        result.Response.AuctionId.Should().Be(auctionId);
        result.Response.WinnerId.Should().Be(winnerId);
        result.Response.OrderNo.Should().StartWith("AO-");
        result.Response.Status.Should().Be("PendingPayment");
        result.Response.PaymentDeadlineAt.Should().Be(deadline);

        var savedOrder = await _dbContext.AuctionOrders.FindAsync(result.Response.OrderId);
        savedOrder.Should().NotBeNull();
        savedOrder!.WinningAmount.Should().Be(2000000m);
        savedOrder.DepositAmount.Should().Be(0m);
        savedOrder.RemainingAmount.Should().Be(2000000m);
        savedOrder.OrderSource.Should().Be(AuctionOrderSource.Winner);
        savedOrder.PlatformFeeAmount.Should().Be(100000m); // 5% of 2,000,000
        savedOrder.PlatformFeePercent.Should().Be(5m);
        savedOrder.SellerReceiveAmount.Should().Be(1900000m); // 2,000,000 - 100,000
        savedOrder.TotalAmount.Should().BeNull(); // awaiting shipping quote
        savedOrder.Status.Should().Be(SubOrderStatus.PendingPayment);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_BuyNow_CreatesAPendingOrderWhereTheGoodsAreFullyCovered_AndNothingIsLeftButShipping()
    {
        // Arrange: Auction sends the total it holds (deposit plus goods hold) as DepositAmount for a Buy Now.
        var request = new AuctionSettlementRequest(
            AuctionId: Guid.NewGuid(),
            WinnerId: Guid.NewGuid(),
            SellerId: Guid.NewGuid(),
            WinningBidId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(),
            SkuId: null,
            ProductName: "Buy Now Item",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 5000000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24),
            DepositAmount: 5000000m,
            Source: "BUY_NOW");

        // Act
        var result = await _service.ReceiveSettlementAsync(request);

        // Assert
        result.IsNewlyCreated.Should().BeTrue();
        result.Response.Status.Should().Be("PendingPayment");
        var order = await _dbContext.AuctionOrders.FindAsync(result.Response.OrderId);
        order!.OrderSource.Should().Be(AuctionOrderSource.BuyNow);
        order.DepositAmount.Should().Be(5000000m);
        order.RemainingAmount.Should().Be(0m);
        order.Status.Should().Be(SubOrderStatus.PendingPayment);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_BuyNow_WhenSentAgain_ReturnsTheSameOrderInsteadOfASecondOne()
    {
        var request = new AuctionSettlementRequest(
            AuctionId: Guid.NewGuid(),
            WinnerId: Guid.NewGuid(),
            SellerId: Guid.NewGuid(),
            WinningBidId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(),
            SkuId: null,
            ProductName: "Buy Now Item",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 3000000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24),
            DepositAmount: 3000000m,
            Source: "BUY_NOW");

        var first = await _service.ReceiveSettlementAsync(request);
        var second = await _service.ReceiveSettlementAsync(request);

        second.IsNewlyCreated.Should().BeFalse();
        second.Response.OrderId.Should().Be(first.Response.OrderId);
        _dbContext.AuctionOrders.Local.Count.Should().Be(1);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_UnknownSource_IsStillRejected()
    {
        var request = new AuctionSettlementRequest(
            AuctionId: Guid.NewGuid(),
            WinnerId: Guid.NewGuid(),
            SellerId: Guid.NewGuid(),
            WinningBidId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(),
            SkuId: null,
            ProductName: "Item",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 1000000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24),
            Source: "MYSTERY");

        var act = () => _service.ReceiveSettlementAsync(request);

        (await act.Should().ThrowAsync<CommerceDomainException>()).Which.ErrorCode.Should().Be("VAL_INVALID_SETTLEMENT");
    }

    [Fact]
    public async Task ReceiveSettlementAsync_WhenSkuIdProvided_CallsMarkVariantsOrderedAsync()
    {
        // Arrange
        var skuId = Guid.NewGuid();
        var request = new AuctionSettlementRequest(
            AuctionId: Guid.NewGuid(),
            WinnerId: Guid.NewGuid(),
            SellerId: Guid.NewGuid(),
            WinningBidId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(),
            SkuId: skuId,
            ProductName: "Vintage Watch",
            ProductImageUrl: "https://example.com/watch.png",
            SkuAttributes: "{}",
            WinningAmount: 1000000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24)
        );

        _catalogClientMock
            .Setup(c => c.MarkVariantsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        var result = await _service.ReceiveSettlementAsync(request);

        // Assert
        result.Should().NotBeNull();
        result.IsNewlyCreated.Should().BeTrue();
        _catalogClientMock.Verify(c => c.MarkVariantsOrderedAsync(
            It.Is<IEnumerable<Guid>>(ids => ids.Contains(skuId)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_WhenMarkVariantsOrderedFails_StillCreatesAuctionOrder()
    {
        // Arrange
        var skuId = Guid.NewGuid();
        var request = new AuctionSettlementRequest(
            AuctionId: Guid.NewGuid(),
            WinnerId: Guid.NewGuid(),
            SellerId: Guid.NewGuid(),
            WinningBidId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(),
            SkuId: skuId,
            ProductName: "Vintage Watch",
            ProductImageUrl: "https://example.com/watch.png",
            SkuAttributes: "{}",
            WinningAmount: 1000000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24)
        );

        _catalogClientMock
            .Setup(c => c.MarkVariantsOrderedAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new System.Net.Http.HttpRequestException("Catalog service unavailable"));

        // Act
        var result = await _service.ReceiveSettlementAsync(request);

        // Assert: Order creation succeeds despite Catalog error
        result.Should().NotBeNull();
        result.IsNewlyCreated.Should().BeTrue();
        result.Response.OrderId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task ReceiveSettlementAsync_DuplicateAuctionIdAndWinnerId_ReturnsExistingOrderWithoutDuplicates()
    {
        // Arrange
        var auctionId = Guid.NewGuid();
        var winnerId = Guid.NewGuid();
        var request = new AuctionSettlementRequest(
            AuctionId: auctionId,
            WinnerId: winnerId,
            SellerId: Guid.NewGuid(),
            WinningBidId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(),
            SkuId: null,
            ProductName: "Vintage Mechanical Watch",
            ProductImageUrl: null,
            SkuAttributes: "{}",
            WinningAmount: 1500000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24)
        );

        // Act 1: Initial creation
        var firstResult = await _service.ReceiveSettlementAsync(request);
        firstResult.IsNewlyCreated.Should().BeTrue();

        // Act 2: Duplicate call
        var secondResult = await _service.ReceiveSettlementAsync(request);

        // Assert
        secondResult.IsNewlyCreated.Should().BeFalse();
        secondResult.Response.OrderId.Should().Be(firstResult.Response.OrderId);
        secondResult.Response.OrderNo.Should().Be(firstResult.Response.OrderNo);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_SameAuctionIdWithDifferentWinner_WhenOriginalCancelled_CreatesNewOrder()
    {
        // Arrange: Original order defaulted and was cancelled
        var auctionId = Guid.NewGuid();
        var originalWinnerId = Guid.NewGuid();
        var runnerUpWinnerId = Guid.NewGuid();

        var originalOrder = new AuctionOrder
        {
            Id = Guid.NewGuid(),
            OrderNo = "AO-20261111-00001",
            AuctionId = auctionId,
            BuyerId = originalWinnerId,
            SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Vintage Watch",
            WinningAmount = 2000000m,
            SellerReceiveAmount = 1900000m,
            PlatformFeeAmount = 100000m,
            Status = SubOrderStatus.Cancelled,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(-1),
            CancelledAt = DateTimeOffset.UtcNow
        };
        _dbContext.AuctionOrders.Add(originalOrder);
        await _dbContext.SaveChangesAsync();

        var runnerUpRequest = new AuctionSettlementRequest(
            AuctionId: auctionId,
            WinnerId: runnerUpWinnerId,
            SellerId: originalOrder.SellerId,
            WinningBidId: Guid.NewGuid(),
            ProductId: originalOrder.ProductId,
            SkuId: null,
            ProductName: "Vintage Watch",
            ProductImageUrl: null,
            SkuAttributes: "{}",
            WinningAmount: 1900000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24)
        );

        // Act
        var result = await _service.ReceiveSettlementAsync(runnerUpRequest);

        // Assert
        result.IsNewlyCreated.Should().BeTrue();
        result.Response.AuctionId.Should().Be(auctionId);
        result.Response.WinnerId.Should().Be(runnerUpWinnerId);
        result.Response.OrderId.Should().NotBe(originalOrder.Id);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_SameAuctionIdWithDifferentWinner_WhenOriginalActive_ThrowsConflictException()
    {
        // Arrange: Original order is still active (PendingPayment)
        var auctionId = Guid.NewGuid();
        var originalWinnerId = Guid.NewGuid();
        var anotherWinnerId = Guid.NewGuid();

        var activeOrder = new AuctionOrder
        {
            Id = Guid.NewGuid(),
            OrderNo = "AO-20261111-00001",
            AuctionId = auctionId,
            BuyerId = originalWinnerId,
            SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Vintage Watch",
            WinningAmount = 2000000m,
            SellerReceiveAmount = 1900000m,
            PlatformFeeAmount = 100000m,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(12)
        };
        _dbContext.AuctionOrders.Add(activeOrder);
        await _dbContext.SaveChangesAsync();

        var conflictingRequest = new AuctionSettlementRequest(
            AuctionId: auctionId,
            WinnerId: anotherWinnerId,
            SellerId: activeOrder.SellerId,
            WinningBidId: Guid.NewGuid(),
            ProductId: activeOrder.ProductId,
            SkuId: null,
            ProductName: "Vintage Watch",
            ProductImageUrl: null,
            SkuAttributes: "{}",
            WinningAmount: 1900000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24)
        );

        // Act & Assert
        var act = async () => await _service.ReceiveSettlementAsync(conflictingRequest);
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "SETTLEMENT_CONFLICT" && e.StatusCode == 409);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_WhenDepositExceedsWinningAmount_Throws422DepositExceedsWinningAmount()
    {
        // Arrange
        var request = new AuctionSettlementRequest(
            AuctionId: Guid.NewGuid(),
            WinnerId: Guid.NewGuid(),
            SellerId: Guid.NewGuid(),
            WinningBidId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(),
            SkuId: null,
            ProductName: "Expensive Painting",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 1000000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24),
            DepositAmount: 1500000m, // Deposit exceeds winning amount
            Source: "WINNER"
        );

        // Act & Assert
        var act = async () => await _service.ReceiveSettlementAsync(request);
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "DEPOSIT_EXCEEDS_WINNING_AMOUNT" && e.StatusCode == 422);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_WhenWinningAmountIsZeroOrNegative_Throws422InvalidAmount()
    {
        // Arrange
        var request = new AuctionSettlementRequest(
            AuctionId: Guid.NewGuid(),
            WinnerId: Guid.NewGuid(),
            SellerId: Guid.NewGuid(),
            WinningBidId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(),
            SkuId: null,
            ProductName: "Free Item",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 0m, // Invalid amount <= 0
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24),
            DepositAmount: 0m,
            Source: "WINNER"
        );

        // Act & Assert
        var act = async () => await _service.ReceiveSettlementAsync(request);
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "INVALID_AMOUNT" && e.StatusCode == 422);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_WhenDepositIsNegative_Throws422InvalidAmount()
    {
        // Arrange
        var request = new AuctionSettlementRequest(
            AuctionId: Guid.NewGuid(),
            WinnerId: Guid.NewGuid(),
            SellerId: Guid.NewGuid(),
            WinningBidId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(),
            SkuId: null,
            ProductName: "Negative Deposit Item",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 1000000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24),
            DepositAmount: -50000m,
            Source: "WINNER"
        );

        // Act & Assert
        var act = async () => await _service.ReceiveSettlementAsync(request);
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "INVALID_AMOUNT" && e.StatusCode == 422);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_WithValidDeposit_ComputesRemainingAmountCorrectly()
    {
        // Arrange
        var auctionId = Guid.NewGuid();
        var winnerId = Guid.NewGuid();
        var request = new AuctionSettlementRequest(
            AuctionId: auctionId,
            WinnerId: winnerId,
            SellerId: Guid.NewGuid(),
            WinningBidId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(),
            SkuId: null,
            ProductName: "Jeweled Ring",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 5000000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24),
            DepositAmount: 1000000m,
            Source: "WINNER"
        );

        // Act
        var result = await _service.ReceiveSettlementAsync(request);

        // Assert
        result.IsNewlyCreated.Should().BeTrue();
        var order = await _dbContext.AuctionOrders.FindAsync(result.Response.OrderId);
        order.Should().NotBeNull();
        order!.WinningAmount.Should().Be(5000000m);
        order.DepositAmount.Should().Be(1000000m);
        order.RemainingAmount.Should().Be(4000000m); // 5,000,000 - 1,000,000
        order.PlatformFeeAmount.Should().Be(250000m); // 5% of 5,000,000
        order.SellerReceiveAmount.Should().Be(4750000m); // 95% of 5,000,000
        order.OrderSource.Should().Be(AuctionOrderSource.Winner);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_WhenRunnerUpHasDeposit_CreatesOrderWithDepositAndCalculatesRemainingAmount()
    {
        // Arrange
        var request = new AuctionSettlementRequest(
            AuctionId: Guid.NewGuid(),
            WinnerId: Guid.NewGuid(),
            SellerId: Guid.NewGuid(),
            WinningBidId: Guid.NewGuid(),
            ProductId: Guid.NewGuid(),
            SkuId: null,
            ProductName: "Second Chance Item",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 2000000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24),
            DepositAmount: 200000m, // Runner-up now has deposit from hold
            Source: "SECOND_CHANCE"
        );

        // Act
        var result = await _service.ReceiveSettlementAsync(request);

        // Assert
        result.IsNewlyCreated.Should().BeTrue();
        var order = await _dbContext.AuctionOrders.FindAsync(result.Response.OrderId);
        order.Should().NotBeNull();
        order!.DepositAmount.Should().Be(200000m);
        order.RemainingAmount.Should().Be(1800000m);
        order.OrderSource.Should().Be(AuctionOrderSource.SecondChance);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_RunnerUpSecondChance_WhenOriginalCancelled_CreatesOrderWithZeroDepositAndSecondChanceSource()
    {
        // Arrange
        var auctionId = Guid.NewGuid();
        var originalWinnerId = Guid.NewGuid();
        var runnerUpWinnerId = Guid.NewGuid();

        var originalOrder = new AuctionOrder
        {
            Id = Guid.NewGuid(),
            OrderNo = "AO-20261111-00001",
            AuctionId = auctionId,
            BuyerId = originalWinnerId,
            SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Vintage Watch",
            WinningAmount = 2000000m,
            DepositAmount = 200000m,
            RemainingAmount = 1800000m,
            SellerReceiveAmount = 1900000m,
            PlatformFeeAmount = 100000m,
            OrderSource = AuctionOrderSource.Winner,
            Status = SubOrderStatus.Cancelled,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(-1),
            CancelledAt = DateTimeOffset.UtcNow
        };
        _dbContext.AuctionOrders.Add(originalOrder);
        await _dbContext.SaveChangesAsync();

        var runnerUpRequest = new AuctionSettlementRequest(
            AuctionId: auctionId,
            WinnerId: runnerUpWinnerId,
            SellerId: originalOrder.SellerId,
            WinningBidId: Guid.NewGuid(),
            ProductId: originalOrder.ProductId,
            SkuId: null,
            ProductName: "Vintage Watch",
            ProductImageUrl: null,
            SkuAttributes: "{}",
            WinningAmount: 1800000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24),
            DepositAmount: 0m,
            Source: "SECOND_CHANCE"
        );

        // Act
        var result = await _service.ReceiveSettlementAsync(runnerUpRequest);

        // Assert
        result.IsNewlyCreated.Should().BeTrue();
        result.Response.AuctionId.Should().Be(auctionId);
        result.Response.WinnerId.Should().Be(runnerUpWinnerId);

        var runnerUpOrder = await _dbContext.AuctionOrders.FindAsync(result.Response.OrderId);
        runnerUpOrder.Should().NotBeNull();
        runnerUpOrder!.OrderSource.Should().Be(AuctionOrderSource.SecondChance);
        runnerUpOrder.DepositAmount.Should().Be(0m);
        runnerUpOrder.RemainingAmount.Should().Be(1800000m);
    }

    [Fact]
    public async Task SubmitShippingAsync_ValidBuyerWithinDeadline_CalculatesFeeAndFinalizesTotal()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var skuId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = productId,
            SkuId = skuId,
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            DepositAmount = 0m,
            RemainingAmount = 5000000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(20)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _catalogClientMock
            .Setup(c => c.GetSkuDetailsAsync(skuId, default))
            .ReturnsAsync(new CatalogProductCheckResult(
                skuId,
                productId,
                sellerId,
                "Rare Painting",
                5000000m,
                true,
                StockQuantity: 1,
                ErrorReason: null,
                WeightGrams: 750));

        _fulfillmentClientMock
            .Setup(f => f.CalculateShopShippingFeeAsync(It.IsAny<ShopShippingQuoteRequest>(), default))
            .ReturnsAsync(45000m);

        var request = new SubmitAuctionShippingRequest(
            ShippingAddress: new ShippingAddressDto(
                FullName: "Nguyen Van A",
                PhoneNumber: "0901234567",
                AddressLine: "123 Le Loi",
                ProvinceName: "Ho Chi Minh",
                DistrictName: "District 1",
                WardName: "Ben Nghe",
                GhnDistrictId: 1442,
                GhnWardCode: "20101", ProvinceId: 202
            ),
            ContactPhone: "0901234567"
        );

        // Act
        var response = await _service.SubmitShippingAsync(orderId, buyerId, request);

        // Assert
        response.Should().NotBeNull();
        response.ShippingFeeAmount.Should().Be(45000m);
        response.TotalAmount.Should().Be(5045000m); // 5,000,000 + 45,000
        response.ContactPhone.Should().Be("0901234567");

        var updatedOrder = await _dbContext.AuctionOrders.FindAsync(orderId);
        updatedOrder!.TotalAmount.Should().Be(5045000m);
        updatedOrder.ShippingFeeAmount.Should().Be(45000m);
    }

    [Fact]
    public async Task SubmitShippingAsync_WhenCarrierCalculationFails_FallsBackToDefault31k()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var skuId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00099",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = productId,
            SkuId = skuId,
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 1000000m,
            DepositAmount = 0m,
            RemainingAmount = 1000000m,
            SellerReceiveAmount = 950000m,
            PlatformFeeAmount = 50000m,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(20)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _catalogClientMock
            .Setup(c => c.GetSkuDetailsAsync(skuId, default))
            .ReturnsAsync(new CatalogProductCheckResult(
                skuId,
                productId,
                sellerId,
                "Rare Painting",
                1000000m,
                true,
                StockQuantity: 1,
                ErrorReason: null,
                WeightGrams: 500));

        _fulfillmentClientMock
            .Setup(f => f.CalculateShopShippingFeeAsync(It.IsAny<ShopShippingQuoteRequest>(), default))
            .ThrowsAsync(new HttpRequestException("Carrier timeout"));

        var request = new SubmitAuctionShippingRequest(
            ShippingAddress: new ShippingAddressDto(
                FullName: "Nguyen Van A",
                PhoneNumber: "0901234567",
                AddressLine: "123 Le Loi",
                ProvinceName: "Ho Chi Minh",
                DistrictName: "District 1",
                WardName: "Ben Nghe",
                GhnDistrictId: 1442,
                GhnWardCode: "20101",
                ProvinceId: 202
            ),
            ContactPhone: "0901234567"
        );

        // Act
        var response = await _service.SubmitShippingAsync(orderId, buyerId, request);

        // Assert: fallback to 31,000 VND
        response.Should().NotBeNull();
        response.ShippingFeeAmount.Should().Be(31000m);
        response.TotalAmount.Should().Be(1031000m); // 1,000,000 + 31,000
    }

    [Fact]
    public async Task SubmitShippingAsync_WithDeposit_CalculatesFeeAndTotalAmountFromRemainingAmount()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var skuId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00002",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = productId,
            SkuId = skuId,
            ProductNameSnapshot = "Rare Sculpture",
            WinningAmount = 10000000m,
            DepositAmount = 2000000m,
            RemainingAmount = 8000000m, // 10,000,000 - 2,000,000
            SellerReceiveAmount = 9500000m,
            PlatformFeeAmount = 500000m,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(20)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        // Shipping is quoted for the real SKU weight, so the SKU must be known.
        _catalogClientMock
            .Setup(c => c.GetSkuDetailsAsync(skuId, default))
            .ReturnsAsync(new CatalogProductCheckResult(
                skuId, productId, sellerId, "Rare Sculpture", 10000000m, true,
                StockQuantity: 1, ErrorReason: null, WeightGrams: 750));

        _fulfillmentClientMock
            .Setup(f => f.CalculateShopShippingFeeAsync(It.IsAny<ShopShippingQuoteRequest>(), default))
            .ReturnsAsync(50000m);

        var request = new SubmitAuctionShippingRequest(
            ShippingAddress: new ShippingAddressDto(
                FullName: "Le Van B",
                PhoneNumber: "0912345678",
                AddressLine: "456 Tran Hung Dao",
                ProvinceName: "Da Nang",
                DistrictName: "Hai Chau",
                WardName: "Thach Thang",
                GhnDistrictId: 1500,
                GhnWardCode: "30101", ProvinceId: 202
            ),
            ContactPhone: "0912345678"
        );

        // Act
        var response = await _service.SubmitShippingAsync(orderId, buyerId, request);

        // Assert
        response.Should().NotBeNull();
        response.ShippingFeeAmount.Should().Be(50000m);
        response.TotalAmount.Should().Be(8050000m); // RemainingAmount (8,000,000) + ShippingFee (50,000)

        var updatedOrder = await _dbContext.AuctionOrders.FindAsync(orderId);
        updatedOrder!.TotalAmount.Should().Be(8050000m);
        updatedOrder.RemainingAmount.Should().Be(8000000m);
        updatedOrder.DepositAmount.Should().Be(2000000m);
    }

    [Fact]
    public async Task SubmitShippingAsync_WhenDeadlineExpired_ThrowsPaymentDeadlineExpiredException()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var expiredOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(-1)
        };
        _dbContext.AuctionOrders.Add(expiredOrder);
        await _dbContext.SaveChangesAsync();

        var request = new SubmitAuctionShippingRequest(
            ShippingAddress: new ShippingAddressDto(
                FullName: "Nguyen Van A",
                PhoneNumber: "0901234567",
                AddressLine: "123 Le Loi",
                ProvinceName: "Ho Chi Minh",
                DistrictName: "District 1",
                WardName: "Ben Nghe",
                GhnDistrictId: 1442,
                GhnWardCode: "20101", ProvinceId: 202
            ),
            ContactPhone: "0901234567"
        );

        // Act & Assert
        var act = async () => await _service.SubmitShippingAsync(orderId, buyerId, request);
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "PAYMENT_DEADLINE_EXPIRED" && e.StatusCode == 400);
    }

    [Fact]
    public async Task SubmitShippingAsync_WhenNotBuyer_ThrowsForbiddenException()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var strangerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(10)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        var request = new SubmitAuctionShippingRequest(
            ShippingAddress: new ShippingAddressDto(
                FullName: "Nguyen Van A",
                PhoneNumber: "0901234567",
                AddressLine: "123 Le Loi",
                ProvinceName: "Ho Chi Minh",
                DistrictName: "District 1",
                WardName: "Ben Nghe",
                GhnDistrictId: 1442,
                GhnWardCode: "20101", ProvinceId: 202
            ),
            ContactPhone: "0901234567"
        );

        // Act & Assert
        var act = async () => await _service.SubmitShippingAsync(orderId, strangerId, request);
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "FORBIDDEN" && e.StatusCode == 403);
    }

    [Fact]
    public async Task PayAuctionOrderAsync_ValidOrderWithinDeadline_DebitsWalletSetsPaidAndDispatchesPaidCallback()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var auctionId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = auctionId,
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            ShippingAddress = "{\"fullName\":\"Nguyen Van A\"}",
            ShippingFeeAmount = 50000m,
            TotalAmount = 5050000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(12)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _walletClientMock
            .Setup(w => w.PayOrderAsync(orderId, buyerId, 5050000m, null, default))
            .ReturnsAsync(WalletPaymentResult.Success(transactionId.ToString()));

        _auctionClientMock
            .Setup(a => a.NotifyPaymentStatusAsync(auctionId, It.Is<AuctionPaymentStatusCallbackRequest>(r =>
                r.OrderId == orderId &&
                r.WinnerId == buyerId &&
                r.Status == "Paid" &&
                r.Amount == 5000000m &&
                r.OrderSource == "WINNER" &&
                r.PaidAt.HasValue &&
                r.EventId.HasValue), default))
            .ReturnsAsync(true);

        // Act
        var response = await _service.PayAuctionOrderAsync(orderId, buyerId);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Paid");
        response.WalletTransactionId.Should().Be(transactionId);
        response.SellerRespondDeadlineAt.Should().BeCloseTo(DateTimeOffset.UtcNow.AddHours(24), TimeSpan.FromSeconds(5));

        var updatedOrder = await _dbContext.AuctionOrders.FindAsync(orderId);
        updatedOrder!.Status.Should().Be(SubOrderStatus.Paid);
        updatedOrder.PaidAt.Should().NotBeNull();
        updatedOrder.SellerRespondDeadlineAt.Should().NotBeNull();

        _auctionClientMock.Verify(a => a.NotifyPaymentStatusAsync(auctionId, It.IsAny<AuctionPaymentStatusCallbackRequest>(), default), Times.Once);
    }

    [Fact]
    public async Task PayAuctionOrderAsync_WithoutShippingAddressOrTotal_ThrowsShippingAddressRequiredException()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            ShippingAddress = null,
            ShippingFeeAmount = null,
            TotalAmount = null, // Not quoted yet
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(12)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        // Act & Assert
        var act = async () => await _service.PayAuctionOrderAsync(orderId, buyerId);
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "SHIPPING_ADDRESS_REQUIRED" && e.StatusCode == 400);
    }

    [Fact]
    public async Task StripeCheckout_ChargesTheOutstandingAmount_AndMarksPaidOnlyAfterWalletConfirmation()
    {
        var buyerId = Guid.NewGuid();
        var order = new AuctionOrder
        {
            Id = Guid.NewGuid(),
            OrderNo = "AO-STRIPE-TEST",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Auction product",
            ShippingAddress = "{}",
            TotalAmount = 90000m,
            DepositAmount = 20000m,
            WinningAmount = 100000m,
            SellerReceiveAmount = 95000m,
            PlatformFeeAmount = 5000m,
            PaymentMethod = PaymentMethod.Wallet,
            Status = SubOrderStatus.PendingPayment,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(1)
        };
        _dbContext.AuctionOrders.Add(order);
        await _dbContext.SaveChangesAsync();

        _walletClientMock.Setup(w => w.InitiateDirectPaymentAsync(order.Id, buyerId, 90000m, default))
            .ReturnsAsync(new WalletDirectPaymentResult(true, null, "https://checkout.stripe.com/test"));

        var checkout = await _service.PayAuctionOrderAsync(order.Id, buyerId, paymentMethod: PaymentMethod.Stripe);
        checkout.Status.Should().Be("PendingPayment");
        checkout.PaymentUrl.Should().Be("https://checkout.stripe.com/test");
        checkout.PaidAt.Should().BeNull();
        _auctionClientMock.Verify(c => c.NotifyPaymentStatusAsync(It.IsAny<Guid>(), It.IsAny<AuctionPaymentStatusCallbackRequest>(), default), Times.Never);

        var transactionId = Guid.NewGuid();
        _walletClientMock.Setup(w => w.GetDirectPaymentStatusAsync(order.Id, buyerId, default))
            .ReturnsAsync(new WalletDirectPaymentStatusResult(true, transactionId.ToString(), "Success", 89000m));
        (await _service.GetOrderDetailAsync(order.Id, buyerId)).Status.Should().Be("PendingPayment");

        _walletClientMock.Setup(w => w.GetDirectPaymentStatusAsync(order.Id, buyerId, default))
            .ReturnsAsync(new WalletDirectPaymentStatusResult(true, transactionId.ToString(), "Success", 90000m));
        (await _service.GetOrderDetailAsync(order.Id, buyerId)).Status.Should().Be("Paid");
        (await _service.GetOrderDetailAsync(order.Id, buyerId)).Status.Should().Be("Paid");
        order.WalletTransactionId.Should().Be(transactionId);
        _walletClientMock.Verify(w => w.PayOrderAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(), default), Times.Never);
        _auctionClientMock.Verify(c => c.NotifyPaymentStatusAsync(order.AuctionId, It.IsAny<AuctionPaymentStatusCallbackRequest>(), default), Times.Once);
    }

    [Fact]
    public async Task PayAuctionOrderAsync_WhenDeadlineExpired_ThrowsPaymentDeadlineExpiredException()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            ShippingAddress = "{}",
            ShippingFeeAmount = 30000m,
            TotalAmount = 5030000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(-1)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        // Act & Assert
        var act = async () => await _service.PayAuctionOrderAsync(orderId, buyerId);
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "PAYMENT_DEADLINE_EXPIRED" && e.StatusCode == 400);
    }

    [Fact]
    public async Task SellerAcceptAsync_ValidSellerWithinDeadline_SetsConfirmedCreatesShipmentAndDispatchesSellerAcceptedCallback()
    {
        // Arrange
        var sellerId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();
        var auctionId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = auctionId,
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            ShippingAddress = "{}",
            ShippingFeeAmount = 50000m,
            TotalAmount = 5050000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.Paid,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(20),
            PaidAt = DateTimeOffset.UtcNow.AddMinutes(-10),
            SellerRespondDeadlineAt = DateTimeOffset.UtcNow.AddHours(23)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _fulfillmentClientMock
            .Setup(f => f.CreateShipmentAsync(It.Is<ShipmentCreationRequest>(r => r.SubOrderId == orderId), default))
            .ReturnsAsync(new ShipmentCreationResult("GHN-TRACK-001", "GHN", "https://print.ghn.vn/label"));

        _auctionClientMock
            .Setup(a => a.NotifyPaymentStatusAsync(auctionId, It.Is<AuctionPaymentStatusCallbackRequest>(r =>
                r.OrderId == orderId &&
                r.WinnerId == buyerId &&
                r.Status == "SellerAccepted" &&
                r.OrderSource == "WINNER" &&
                r.EventId.HasValue), default))
            .ReturnsAsync(true);

        // Act
        var response = await _service.SellerAcceptAsync(orderId, sellerId, new SellerAcceptAuctionOrderRequest("Accepted quickly"));

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Confirmed");
        response.Action.Should().Be("Accepted");
        response.TrackingCode.Should().Be("GHN-TRACK-001");

        var updatedOrder = await _dbContext.AuctionOrders.FindAsync(orderId);
        updatedOrder!.Status.Should().Be(SubOrderStatus.Confirmed);
        updatedOrder.SellerAcceptedAt.Should().NotBeNull();
        // The tracking details must stay on the order, or the buyer and seller can never see the shipment.
        updatedOrder.TrackingCode.Should().Be("GHN-TRACK-001");
        updatedOrder.CarrierCode.Should().Be("GHN");
        updatedOrder.LabelPrintUrl.Should().Be("https://print.ghn.vn/label");

        _auctionClientMock.Verify(a => a.NotifyPaymentStatusAsync(auctionId, It.IsAny<AuctionPaymentStatusCallbackRequest>(), default), Times.Once);
    }

    [Fact]
    public async Task SellerAcceptAsync_WhenDeadlineExpired_ThrowsSellerRespondTimeoutException()
    {
        // Arrange
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = Guid.NewGuid(),
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.Paid,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(10),
            PaidAt = DateTimeOffset.UtcNow.AddHours(-25),
            SellerRespondDeadlineAt = DateTimeOffset.UtcNow.AddHours(-1) // Expired
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        // Act & Assert
        var act = async () => await _service.SellerAcceptAsync(orderId, sellerId, new SellerAcceptAuctionOrderRequest());
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "SELLER_RESPOND_TIMEOUT" && e.StatusCode == 400);
    }

    [Fact]
    public async Task SellerAcceptAsync_WhenNotSeller_ThrowsForbiddenException()
    {
        // Arrange
        var sellerId = Guid.NewGuid();
        var strangerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = Guid.NewGuid(),
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.Paid,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(10),
            PaidAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            SellerRespondDeadlineAt = DateTimeOffset.UtcNow.AddHours(23)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        // Act & Assert
        var act = async () => await _service.SellerAcceptAsync(orderId, strangerId, new SellerAcceptAuctionOrderRequest());
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "FORBIDDEN" && e.StatusCode == 403);
    }

    [Fact]
    public async Task SellerRejectAsync_ValidSellerPaidOrder_RefundsBuyerCancelsOrderAndDispatchesSellerRejectedCallback()
    {
        // Arrange
        var sellerId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();
        var auctionId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = auctionId,
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            ShippingAddress = "{}",
            ShippingFeeAmount = 50000m,
            TotalAmount = 5050000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.Paid,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(20),
            PaidAt = DateTimeOffset.UtcNow.AddMinutes(-30),
            SellerRespondDeadlineAt = DateTimeOffset.UtcNow.AddHours(23)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _walletClientMock
            .Setup(w => w.RefundOrderPaymentAsync(orderId, buyerId.ToString(), 5050000m, It.IsAny<string>(), null, default))
            .ReturnsAsync(true);

        _auctionClientMock
            .Setup(a => a.NotifyPaymentStatusAsync(auctionId, It.Is<AuctionPaymentStatusCallbackRequest>(r =>
                r.OrderId == orderId &&
                r.WinnerId == buyerId &&
                r.Status == "SellerRejected" &&
                r.OrderSource == "WINNER" &&
                r.EventId.HasValue), default))
            .ReturnsAsync(true);

        var request = new SellerRejectAuctionOrderRequest(ReasonNote: "Item damaged during storage inspection.");

        // Act
        var response = await _service.SellerRejectAsync(orderId, sellerId, request);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Cancelled");
        response.Action.Should().Be("Rejected");
        response.RefundAmount.Should().Be(5050000m);

        var updatedOrder = await _dbContext.AuctionOrders.FindAsync(orderId);
        updatedOrder!.Status.Should().Be(SubOrderStatus.Cancelled);
        updatedOrder.CancelledAt.Should().NotBeNull();

        _walletClientMock.Verify(w => w.RefundOrderPaymentAsync(orderId, buyerId.ToString(), 5050000m, It.IsAny<string>(), null, default), Times.Once);
        _auctionClientMock.Verify(a => a.NotifyPaymentStatusAsync(auctionId, It.IsAny<AuctionPaymentStatusCallbackRequest>(), default), Times.Once);
        _userClientMock.Verify(u => u.CreatePenaltyAsync(It.Is<UserPenaltyRequest>(p =>
            p.UserId == sellerId &&
            p.TargetRole == "Seller" &&
            p.ViolationType == UserPenaltyViolationTypes.SellerRejectedPaidOrder &&
            p.ReferenceType == "AuctionOrder" &&
            p.ReferenceId == "AO-20261111-00001" &&
            p.CustomScoreDeduction == 5 &&
            p.PolicyClauseCode == "POLICY-AUC-SELLER-REJECT"), default), Times.Once);
    }

    [Fact]
    public async Task SellerRejectAsync_WhenAuctionOrderHasDeposit_RefundsOnlyTotalAmountPaidByBuyerAndExcludesDeposit()
    {
        // Arrange
        var sellerId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();
        var auctionId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00009",
            AuctionId = auctionId,
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Sculpture",
            WinningAmount = 10000000m,
            DepositAmount = 2000000m,
            RemainingAmount = 8000000m,
            ShippingAddress = "{}",
            ShippingFeeAmount = 50000m,
            TotalAmount = 8050000m, // Buyer only paid RemainingAmount (8M) + Shipping (50k) through Commerce
            SellerReceiveAmount = 9500000m,
            PlatformFeeAmount = 500000m,
            OrderSource = AuctionOrderSource.Winner,
            Status = SubOrderStatus.Paid,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(20),
            PaidAt = DateTimeOffset.UtcNow.AddMinutes(-30),
            SellerRespondDeadlineAt = DateTimeOffset.UtcNow.AddHours(23)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _walletClientMock
            .Setup(w => w.RefundOrderPaymentAsync(orderId, buyerId.ToString(), 8050000m, It.IsAny<string>(), null, default))
            .ReturnsAsync(true);

        _auctionClientMock
            .Setup(a => a.NotifyPaymentStatusAsync(auctionId, It.Is<AuctionPaymentStatusCallbackRequest>(r =>
                r.OrderId == orderId &&
                r.WinnerId == buyerId &&
                r.Status == "SellerRejected" &&
                r.OrderSource == "WINNER" &&
                r.EventId.HasValue), default))
            .ReturnsAsync(true);

        var request = new SellerRejectAuctionOrderRequest(ReasonNote: "Out of stock.");

        // Act
        var response = await _service.SellerRejectAsync(orderId, sellerId, request);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Cancelled");
        response.RefundAmount.Should().Be(8050000m); // Strictly TotalAmount paid through Commerce, NOT WinningAmount

        // Verify Wallet refund was called with TotalAmount (8,050,000), NEVER including the 2,000,000 deposit
        _walletClientMock.Verify(w => w.RefundOrderPaymentAsync(orderId, buyerId.ToString(), 8050000m, It.IsAny<string>(), null, default), Times.Once);
        _walletClientMock.Verify(w => w.RefundOrderPaymentAsync(orderId, buyerId.ToString(), 10050000m, It.IsAny<string>(), null, default), Times.Never);
    }

    [Fact]
    public async Task SellerRejectAsync_BeforeTheBuyerPaid_IsRefusedAndNothingChanges()
    {
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        _dbContext.AuctionOrders.Add(new AuctionOrder
        {
            Id = orderId, OrderNo = "AO-20261120-00001", AuctionId = Guid.NewGuid(), BuyerId = Guid.NewGuid(), SellerId = sellerId,
            WinningBidId = Guid.NewGuid(), ProductId = Guid.NewGuid(), ProductNameSnapshot = "Camera", WinningAmount = 2000000m,
            DepositAmount = 2000000m, RemainingAmount = 0m, ShippingAddress = "{}", ShippingFeeAmount = 30000m, TotalAmount = 30000m,
            SellerReceiveAmount = 1900000m, PlatformFeeAmount = 100000m, OrderSource = AuctionOrderSource.Winner,
            Status = SubOrderStatus.PendingPayment, PaymentMethod = PaymentMethod.Wallet, PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(20)
        });
        await _dbContext.SaveChangesAsync();

        var act = () => _service.SellerRejectAsync(orderId, sellerId, new SellerRejectAuctionOrderRequest(ReasonNote: "No stock"));

        (await act.Should().ThrowAsync<CommerceDomainException>()).Which.ErrorCode.Should().Be("ORDER_NOT_PAID");
        (await _dbContext.AuctionOrders.FindAsync(orderId))!.Status.Should().Be(SubOrderStatus.PendingPayment);
        _auctionClientMock.Verify(a => a.NotifyPaymentStatusAsync(It.IsAny<Guid>(), It.IsAny<AuctionPaymentStatusCallbackRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SellerRejectAsync_WhenUserClientPenaltyFails_DoesNotRollbackRefundAndSucceeds()
    {
        // Arrange
        var sellerId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();
        var auctionId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = auctionId,
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            ShippingAddress = "{}",
            ShippingFeeAmount = 50000m,
            TotalAmount = 5050000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.Paid,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(20),
            PaidAt = DateTimeOffset.UtcNow.AddMinutes(-30),
            SellerRespondDeadlineAt = DateTimeOffset.UtcNow.AddHours(23)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _walletClientMock
            .Setup(w => w.RefundOrderPaymentAsync(orderId, buyerId.ToString(), 5050000m, It.IsAny<string>(), null, default))
            .ReturnsAsync(true);

        _userClientMock
            .Setup(u => u.CreatePenaltyAsync(It.IsAny<UserPenaltyRequest>(), default))
            .ThrowsAsync(new Exception("User service unreachable"));

        var request = new SellerRejectAuctionOrderRequest(ReasonNote: "Cannot ship item.");

        // Act
        var response = await _service.SellerRejectAsync(orderId, sellerId, request);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Cancelled");
        response.RefundAmount.Should().Be(5050000m);

        var updatedOrder = await _dbContext.AuctionOrders.FindAsync(orderId);
        updatedOrder!.Status.Should().Be(SubOrderStatus.Cancelled);
    }

    [Fact]
    public async Task SellerRejectAsync_WhenAuctionClientFails_DoesNotRollbackRefundAndSucceeds()
    {
        // Arrange
        var sellerId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();
        var auctionId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = auctionId,
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            ShippingAddress = "{}",
            ShippingFeeAmount = 50000m,
            TotalAmount = 5050000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.Paid,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(20),
            PaidAt = DateTimeOffset.UtcNow.AddMinutes(-30),
            SellerRespondDeadlineAt = DateTimeOffset.UtcNow.AddHours(23)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _walletClientMock
            .Setup(w => w.RefundOrderPaymentAsync(orderId, buyerId.ToString(), 5050000m, It.IsAny<string>(), null, default))
            .ReturnsAsync(true);

        // Fail-safe: Auction callback fails due to network outage
        _auctionClientMock
            .Setup(a => a.NotifyPaymentStatusAsync(auctionId, It.IsAny<AuctionPaymentStatusCallbackRequest>(), default))
            .ReturnsAsync(false);

        var request = new SellerRejectAuctionOrderRequest(ReasonNote: "Item damaged.");

        // Act
        var response = await _service.SellerRejectAsync(orderId, sellerId, request);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Cancelled");

        var updatedOrder = await _dbContext.AuctionOrders.FindAsync(orderId);
        updatedOrder!.Status.Should().Be(SubOrderStatus.Cancelled);
    }

    [Fact]
    public async Task SellerRejectAsync_WhenOrderAlreadyShipped_ThrowsInvalidStatusException()
    {
        // Arrange
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = Guid.NewGuid(),
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.Shipped, // Already shipped
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(10)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        var request = new SellerRejectAuctionOrderRequest(ReasonNote: "Cannot fulfill.");

        // Act & Assert
        var act = async () => await _service.SellerRejectAsync(orderId, sellerId, request);
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "INVALID_STATUS" && e.StatusCode == 400);
    }

    [Fact]
    public async Task ConfirmReceiptAsync_ValidBuyerDeliveredOrder_CompletesOrderAndSettlesSellerEscrow()
    {
        // Arrange
        var sellerId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            TotalAmount = 5050000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.Delivered,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddDays(-2),
            PaidAt = DateTimeOffset.UtcNow.AddDays(-2),
            DeliveredAt = DateTimeOffset.UtcNow.AddHours(-1)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _walletClientMock
            .Setup(w => w.SettleSellerSubOrderAsync(orderId, sellerId, 4750000m, null, default))
            .ReturnsAsync(true);

        // Act
        var response = await _service.ConfirmReceiptAsync(orderId, buyerId);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Completed");

        var updatedOrder = await _dbContext.AuctionOrders.FindAsync(orderId);
        updatedOrder!.Status.Should().Be(SubOrderStatus.Completed);
        updatedOrder.CompletedAt.Should().NotBeNull();

        _walletClientMock.Verify(w => w.SettleSellerSubOrderAsync(orderId, sellerId, 4750000m, null, default), Times.Once);

        _catalogClientMock.Verify(c => c.SyncPurchaseRecordAsync(
            It.Is<CatalogPurchaseSyncRequest>(r => r.BuyerId == buyerId && r.OrderId == orderId && r.ProductId == auctionOrder.ProductId),
            It.IsAny<System.Threading.CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConfirmReceiptAsync_WhenCatalogSyncThrowsException_StillCompletesOrderAndSettlesEscrow()
    {
        // Arrange
        var sellerId = Guid.NewGuid();
        var buyerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00002",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Sculpture",
            WinningAmount = 1000000m,
            TotalAmount = 1030000m,
            SellerReceiveAmount = 950000m,
            PlatformFeeAmount = 50000m,
            Status = SubOrderStatus.Delivered,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddDays(-1),
            PaidAt = DateTimeOffset.UtcNow.AddDays(-1),
            DeliveredAt = DateTimeOffset.UtcNow.AddHours(-1)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _walletClientMock
            .Setup(w => w.SettleSellerSubOrderAsync(orderId, sellerId, 950000m, null, default))
            .ReturnsAsync(true);

        _catalogClientMock
            .Setup(c => c.SyncPurchaseRecordAsync(It.IsAny<CatalogPurchaseSyncRequest>(), It.IsAny<System.Threading.CancellationToken>()))
            .ThrowsAsync(new System.Net.Http.HttpRequestException("Catalog connection timeout"));

        // Act
        var response = await _service.ConfirmReceiptAsync(orderId, buyerId);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Completed");

        var updatedOrder = await _dbContext.AuctionOrders.FindAsync(orderId);
        updatedOrder!.Status.Should().Be(SubOrderStatus.Completed);
        updatedOrder.CompletedAt.Should().NotBeNull();

        _walletClientMock.Verify(w => w.SettleSellerSubOrderAsync(orderId, sellerId, 950000m, null, default), Times.Once);
    }

    [Fact]
    public async Task ConfirmReceiptAsync_WhenStatusNotDeliveredOrShipped_ThrowsInvalidStatusException()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(10)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        // Act & Assert
        var act = async () => await _service.ConfirmReceiptAsync(orderId, buyerId);
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "INVALID_STATUS" && e.StatusCode == 400);
    }

    [Fact]
    public async Task ConfirmReceiptAsync_WhenNotBuyer_ThrowsForbiddenException()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var strangerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.Delivered,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddDays(-2)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        // Act & Assert
        var act = async () => await _service.ConfirmReceiptAsync(orderId, strangerId);
        await act.Should().ThrowAsync<CommerceDomainException>()
            .Where(e => e.ErrorCode == "FORBIDDEN" && e.StatusCode == 403);
    }

    [Fact]
    public async Task GetOrderDetailAsync_ForAnotherUser_IsForbidden_ButAdminOrStaffMayRead()
    {
        var orderId = Guid.NewGuid();
        _dbContext.AuctionOrders.Add(new AuctionOrder
        {
            Id = orderId, OrderNo = "AO-20261111-00099", AuctionId = Guid.NewGuid(), BuyerId = Guid.NewGuid(), SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(), ProductId = Guid.NewGuid(), ProductNameSnapshot = "Rare Painting",
            WinningAmount = 1000000m, SellerReceiveAmount = 950000m, PlatformFeeAmount = 50000m,
            Status = SubOrderStatus.PendingPayment, PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(10)
        });
        await _dbContext.SaveChangesAsync();
        var stranger = Guid.NewGuid();

        var denied = await Assert.ThrowsAsync<CommerceDomainException>(() => _service.GetOrderDetailAsync(orderId, stranger));
        denied.ErrorCode.Should().Be("FORBIDDEN");

        // The controller lets admin and staff in, so the service must too.
        var response = await _service.GetOrderDetailAsync(orderId, stranger, isAdminOrStaff: true);
        response.Id.Should().Be(orderId);
    }

    [Fact]
    public async Task GetOrderDetailAsync_WhenAuthorized_ReturnsDetailResponse()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-20261111-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m,
            DepositAmount = 500000m,
            RemainingAmount = 4500000m,
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            OrderSource = AuctionOrderSource.Winner,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(10)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        // Act
        var response = await _service.GetOrderDetailAsync(orderId, buyerId);

        // Assert
        response.Should().NotBeNull();
        response.Id.Should().Be(orderId);
        response.ProductName.Should().Be("Rare Painting");
        response.WinningAmount.Should().Be(5000000m);
        response.DepositAmount.Should().Be(500000m);
        response.RemainingAmount.Should().Be(4500000m);
        response.OrderSource.Should().Be("Winner");
    }

    [Fact]
    public async Task ListSellerOrdersAsync_ReturnsPaginatedList()
    {
        // Arrange
        var sellerId = Guid.NewGuid();

        for (int i = 0; i < 3; i++)
        {
            _dbContext.AuctionOrders.Add(new AuctionOrder
            {
                Id = Guid.NewGuid(),
                OrderNo = $"AO-20261111-{i:D5}",
                AuctionId = Guid.NewGuid(),
                BuyerId = Guid.NewGuid(),
                SellerId = sellerId,
                WinningBidId = Guid.NewGuid(),
                ProductId = Guid.NewGuid(),
                ProductNameSnapshot = $"Product {i}",
                WinningAmount = 1000000m * (i + 1),
                SellerReceiveAmount = 950000m * (i + 1),
                PlatformFeeAmount = 50000m * (i + 1),
                Status = SubOrderStatus.PendingPayment,
                PaymentMethod = PaymentMethod.Wallet,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(10)
            });
        }
        await _dbContext.SaveChangesAsync();

        // Act
        var response = await _service.ListSellerOrdersAsync(sellerId, 1, 2);

        // Assert
        response.Should().NotBeNull();
        response.TotalCount.Should().Be(3);
        response.TotalPages.Should().Be(2);
        response.Items.Should().HaveCount(2);
        response.HasNextPage.Should().BeTrue();
    }

    [Fact]
    public async Task AdminAuctionOrders_PageAcrossSellersAndShowReplacementOrders()
    {
        var auctionId = Guid.NewGuid();
        var first = Order(Guid.NewGuid(), auctionId, SubOrderStatus.Cancelled);
        first.OrderSource = AuctionOrderSource.Winner;
        first.CreatedAt = DateTimeOffset.UtcNow.AddHours(-1);
        var second = Order(first.SellerId, auctionId, SubOrderStatus.Paid);
        second.OrderSource = AuctionOrderSource.SecondChance;
        second.CreatedAt = first.CreatedAt.AddMinutes(10);
        var anotherSeller = Order(Guid.NewGuid(), Guid.NewGuid(), SubOrderStatus.Paid);
        anotherSeller.CreatedAt = second.CreatedAt.AddMinutes(10);
        _dbContext.AuctionOrders.AddRange(first, second, anotherSeller);
        await _dbContext.SaveChangesAsync();

        var result = await _service.ListAdminOrdersAsync(1, 2, null);
        result.Pagination.TotalCount.Should().Be(3);
        result.Items.Select(item => item.Id).Should().Equal(anotherSeller.Id, second.Id);
        result.Items[1].OrderSource.Should().Be("SecondChance");

        var search = await _service.ListAdminOrdersAsync(1, 20, first.OrderNo.ToLowerInvariant());
        search.Items.Should().ContainSingle(item => item.Id == first.Id && item.AuctionId == auctionId);

        static AuctionOrder Order(Guid sellerId, Guid auctionId, SubOrderStatus status) => new()
        {
            Id = Guid.NewGuid(), OrderNo = Guid.NewGuid().ToString("N"), AuctionId = auctionId,
            BuyerId = Guid.NewGuid(), SellerId = sellerId, WinningBidId = Guid.NewGuid(), ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Đồng hồ", WinningAmount = 100_000m, SellerReceiveAmount = 95_000m,
            PlatformFeeAmount = 5_000m, Status = status, PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(24)
        };
    }

    [Fact]
    public async Task SellerAuctionOrders_PreservePaymentTimeoutAcrossWinnerReplacement()
    {
        var seller = Guid.NewGuid();
        var auctionId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var failed = Order(seller, auctionId, SubOrderStatus.Cancelled);
        var replacement = Order(seller, auctionId, SubOrderStatus.Paid);
        replacement.PaidAt = now;
        replacement.OrderSource = AuctionOrderSource.SecondChance;
        failed.CancelledAt = now.AddMinutes(-20);
        _dbContext.AuctionOrders.AddRange(failed, replacement,
            Order(seller, Guid.NewGuid(), SubOrderStatus.Cancelled),
            Order(Guid.NewGuid(), auctionId, SubOrderStatus.Paid));
        _dbContext.OrderCancellations.Add(new OrderCancellation
        {
            Id = Guid.NewGuid(), AuctionOrderId = failed.Id, ActorRole = OrderActorRole.System,
            ReasonCode = CancellationReasonCode.PaymentTimeout
        });
        await _dbContext.SaveChangesAsync();

        var result = await _service.ListSellerOrdersAsync(seller, 1, 1, status: SubOrderStatus.Cancelled, auctionId: auctionId);

        result.TotalCount.Should().Be(1);
        var previous = result.Items.Should().ContainSingle().Subject;
        previous.PaymentFailed.Should().BeTrue();
        previous.CancellationReason.Should().Be(nameof(CancellationReasonCode.PaymentTimeout));
        previous.WinningBidId.Should().Be(failed.WinningBidId);
        previous.CancelledAt.Should().Be(failed.CancelledAt);

        AuctionOrder Order(Guid owner, Guid auction, SubOrderStatus status) => new()
        {
            Id = Guid.NewGuid(), OrderNo = Guid.NewGuid().ToString("N"), AuctionId = auction,
            BuyerId = Guid.NewGuid(), SellerId = owner, WinningBidId = Guid.NewGuid(), ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Đồng hồ", WinningAmount = 100_000m, SellerReceiveAmount = 95_000m,
            PlatformFeeAmount = 5_000m, Status = status, PaymentMethod = PaymentMethod.Wallet, PaymentDeadlineAt = now
        };
    }

    [Fact]
    public async Task ListBuyerOrdersAsync_FiltersByBuyerIdAndAppliesPagination()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var otherBuyerId = Guid.NewGuid();

        for (int i = 0; i < 3; i++)
        {
            _dbContext.AuctionOrders.Add(new AuctionOrder
            {
                Id = Guid.NewGuid(),
                OrderNo = $"AO-BUYER-{i:D5}",
                AuctionId = Guid.NewGuid(),
                BuyerId = buyerId,
                SellerId = Guid.NewGuid(),
                WinningBidId = Guid.NewGuid(),
                ProductId = Guid.NewGuid(),
                ProductNameSnapshot = $"Auction Item {i}",
                WinningAmount = 1500000m + (i * 100000m),
                DepositAmount = 200000m,
                RemainingAmount = 1300000m + (i * 100000m),
                SellerReceiveAmount = 1425000m,
                PlatformFeeAmount = 75000m,
                OrderSource = AuctionOrderSource.Winner,
                Status = SubOrderStatus.PendingPayment,
                PaymentMethod = PaymentMethod.Wallet,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(24)
            });
        }

        // Add 1 order for another buyer
        _dbContext.AuctionOrders.Add(new AuctionOrder
        {
            Id = Guid.NewGuid(),
            OrderNo = "AO-OTHER-00001",
            AuctionId = Guid.NewGuid(),
            BuyerId = otherBuyerId,
            SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Other Item",
            WinningAmount = 500000m,
            DepositAmount = 50000m,
            RemainingAmount = 450000m,
            SellerReceiveAmount = 475000m,
            PlatformFeeAmount = 25000m,
            OrderSource = AuctionOrderSource.Winner,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(24)
        });

        await _dbContext.SaveChangesAsync();

        // Act
        var result = await _service.ListBuyerOrdersAsync(buyerId, pageIndex: 1, pageSize: 2);

        // Assert
        result.Should().NotBeNull();
        result.Pagination.TotalCount.Should().Be(3);
        result.Pagination.TotalPages.Should().Be(2);
        result.Pagination.PageIndex.Should().Be(1);
        result.Pagination.PageSize.Should().Be(2);
        result.Pagination.HasNextPage.Should().BeTrue();
        result.Pagination.HasPreviousPage.Should().BeFalse();
        result.Items.Should().HaveCount(2);
        result.Items.Should().OnlyContain(item => item.BuyerId == buyerId);
        result.Items[0].DepositAmount.Should().Be(200000m);
        result.Items[0].OrderSource.Should().Be("Winner");
    }

    [Fact]
    public async Task ListBuyerOrdersAsync_WithStatusFilter_ReturnsOnlyMatchingStatus()
    {
        // Arrange
        var buyerId = Guid.NewGuid();

        _dbContext.AuctionOrders.AddRange(
            new AuctionOrder
            {
                Id = Guid.NewGuid(),
                OrderNo = "AO-PENDING-1",
                AuctionId = Guid.NewGuid(),
                BuyerId = buyerId,
                SellerId = Guid.NewGuid(),
                WinningBidId = Guid.NewGuid(),
                ProductId = Guid.NewGuid(),
                ProductNameSnapshot = "Pending Item",
                WinningAmount = 1000000m,
                DepositAmount = 100000m,
                RemainingAmount = 900000m,
                SellerReceiveAmount = 950000m,
                PlatformFeeAmount = 50000m,
                OrderSource = AuctionOrderSource.Winner,
                Status = SubOrderStatus.PendingPayment,
                PaymentMethod = PaymentMethod.Wallet,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(24)
            },
            new AuctionOrder
            {
                Id = Guid.NewGuid(),
                OrderNo = "AO-CONFIRMED-1",
                AuctionId = Guid.NewGuid(),
                BuyerId = buyerId,
                SellerId = Guid.NewGuid(),
                WinningBidId = Guid.NewGuid(),
                ProductId = Guid.NewGuid(),
                ProductNameSnapshot = "Confirmed Item",
                WinningAmount = 2000000m,
                DepositAmount = 200000m,
                RemainingAmount = 1800000m,
                SellerReceiveAmount = 1900000m,
                PlatformFeeAmount = 100000m,
                OrderSource = AuctionOrderSource.Winner,
                Status = SubOrderStatus.Confirmed,
                PaymentMethod = PaymentMethod.Wallet,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(24)
            }
        );
        await _dbContext.SaveChangesAsync();

        // Act
        var result = await _service.ListBuyerOrdersAsync(buyerId, pageIndex: 1, pageSize: 10, status: SubOrderStatus.PendingPayment);

        // Assert
        result.Should().NotBeNull();
        result.Pagination.TotalCount.Should().Be(1);
        result.Items.Should().HaveCount(1);
        result.Items[0].Status.Should().Be("PendingPayment");
        result.Items[0].OrderNo.Should().Be("AO-PENDING-1");
    }

    [Fact]
    public async Task ListBuyerOrdersAsync_ExcludesSoftDeletedOrders()
    {
        // Arrange
        var buyerId = Guid.NewGuid();

        _dbContext.AuctionOrders.AddRange(
            new AuctionOrder
            {
                Id = Guid.NewGuid(),
                OrderNo = "AO-ACTIVE-1",
                AuctionId = Guid.NewGuid(),
                BuyerId = buyerId,
                SellerId = Guid.NewGuid(),
                WinningBidId = Guid.NewGuid(),
                ProductId = Guid.NewGuid(),
                ProductNameSnapshot = "Active Item",
                WinningAmount = 1000000m,
                DepositAmount = 100000m,
                RemainingAmount = 900000m,
                SellerReceiveAmount = 950000m,
                PlatformFeeAmount = 50000m,
                OrderSource = AuctionOrderSource.Winner,
                Status = SubOrderStatus.PendingPayment,
                PaymentMethod = PaymentMethod.Wallet,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(24),
                IsDeleted = false
            },
            new AuctionOrder
            {
                Id = Guid.NewGuid(),
                OrderNo = "AO-DELETED-1",
                AuctionId = Guid.NewGuid(),
                BuyerId = buyerId,
                SellerId = Guid.NewGuid(),
                WinningBidId = Guid.NewGuid(),
                ProductId = Guid.NewGuid(),
                ProductNameSnapshot = "Deleted Item",
                WinningAmount = 2000000m,
                DepositAmount = 200000m,
                RemainingAmount = 1800000m,
                SellerReceiveAmount = 1900000m,
                PlatformFeeAmount = 100000m,
                OrderSource = AuctionOrderSource.Winner,
                Status = SubOrderStatus.PendingPayment,
                PaymentMethod = PaymentMethod.Wallet,
                PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(24),
                IsDeleted = true
            }
        );
        await _dbContext.SaveChangesAsync();

        // Act
        var result = await _service.ListBuyerOrdersAsync(buyerId, pageIndex: 1, pageSize: 10);

        // Assert
        result.Should().NotBeNull();
        result.Pagination.TotalCount.Should().Be(1);
        result.Items.Should().HaveCount(1);
        result.Items[0].OrderNo.Should().Be("AO-ACTIVE-1");
    }

    // =========================================================================
    // G-1: PayoutCompletedAt is set only after Wallet confirmed the payout
    // =========================================================================

    private async Task<AuctionOrder> DeliveredAuctionOrderAsync(Guid buyerId)
    {
        var order = new AuctionOrder
        {
            Id = Guid.NewGuid(), OrderNo = "AO-20261121-00001", AuctionId = Guid.NewGuid(), BuyerId = buyerId, SellerId = Guid.NewGuid(),
            WinningBidId = Guid.NewGuid(), ProductId = Guid.NewGuid(), ProductNameSnapshot = "Rare Painting",
            WinningAmount = 5000000m, DepositAmount = 500000m, RemainingAmount = 4500000m, ShippingFeeAmount = 50000m, TotalAmount = 4550000m,
            SellerReceiveAmount = 4750000m, PlatformFeeAmount = 250000m,
            Status = SubOrderStatus.Delivered, PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddDays(-2), PaidAt = DateTimeOffset.UtcNow.AddDays(-2), DeliveredAt = DateTimeOffset.UtcNow.AddHours(-1)
        };
        _dbContext.AuctionOrders.Add(order);
        await _dbContext.SaveChangesAsync();
        return order;
    }

    [Fact]
    public async Task ConfirmReceiptAsync_ShouldSetPayoutCompletedAt_OnlyWhenTheLegacyPayoutWasConfirmed()
    {
        var buyerId = Guid.NewGuid();
        var paidOrder = await DeliveredAuctionOrderAsync(buyerId);
        var unpaidOrder = await DeliveredAuctionOrderAsync(buyerId);
        _walletClientMock.Setup(w => w.SettleSellerSubOrderAsync(paidOrder.Id, It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string?>(), It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(true);
        _walletClientMock.Setup(w => w.SettleSellerSubOrderAsync(unpaidOrder.Id, It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string?>(), It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(false);

        await _service.ConfirmReceiptAsync(paidOrder.Id, buyerId);
        await _service.ConfirmReceiptAsync(unpaidOrder.Id, buyerId);

        (await _dbContext.AuctionOrders.FindAsync(paidOrder.Id))!.PayoutCompletedAt.Should().NotBeNull();
        // Not confirmed: the order is Completed but still unpaid, so the retry worker picks it up.
        var unpaid = await _dbContext.AuctionOrders.FindAsync(unpaidOrder.Id);
        unpaid!.Status.Should().Be(SubOrderStatus.Completed);
        unpaid.PayoutCompletedAt.Should().BeNull();
    }

    [Fact]
    public async Task ConfirmReceiptAsync_V2_ShouldUseTheSettlementServiceAndSetPayoutCompletedAtOnlyOnSuccess()
    {
        var buyerId = Guid.NewGuid();
        var paidOrder = await DeliveredAuctionOrderAsync(buyerId);
        var unpaidOrder = await DeliveredAuctionOrderAsync(buyerId);
        var settlement = new Mock<ISettlementService>();
        settlement.SetupGet(s => s.NewOrderProtocolVersion).Returns(2);
        settlement.Setup(s => s.SettleAuctionOrderAsync(It.Is<AuctionOrder>(o => o.Id == paidOrder.Id), It.IsAny<System.Threading.CancellationToken>(), It.IsAny<bool>())).ReturnsAsync(true);
        settlement.Setup(s => s.SettleAuctionOrderAsync(It.Is<AuctionOrder>(o => o.Id == unpaidOrder.Id), It.IsAny<System.Threading.CancellationToken>(), It.IsAny<bool>())).ReturnsAsync(false);
        var service = new AuctionOrderService(
            _dbContext, _walletClientMock.Object, _fulfillmentClientMock.Object, _auctionClientMock.Object,
            _catalogClientMock.Object, _userClientMock.Object, _loggerMock.Object, settlement.Object);

        await service.ConfirmReceiptAsync(paidOrder.Id, buyerId);
        await service.ConfirmReceiptAsync(unpaidOrder.Id, buyerId);

        (await _dbContext.AuctionOrders.FindAsync(paidOrder.Id))!.PayoutCompletedAt.Should().NotBeNull();
        (await _dbContext.AuctionOrders.FindAsync(unpaidOrder.Id))!.PayoutCompletedAt.Should().BeNull();
        _walletClientMock.Verify(w => w.SettleSellerSubOrderAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string?>(), It.IsAny<System.Threading.CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_WithBuyNowSource_CreatesOrderWithZeroRemainingAmount_AndStatusPendingPayment()
    {
        // Arrange
        var auctionId = Guid.NewGuid();
        var winnerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var winningBidId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var deadline = DateTimeOffset.UtcNow.AddHours(24);

        var request = new AuctionSettlementRequest(
            AuctionId: auctionId,
            WinnerId: winnerId,
            SellerId: sellerId,
            WinningBidId: winningBidId,
            ProductId: productId,
            SkuId: null,
            ProductName: "Buy Now Collector Item",
            ProductImageUrl: "https://example.com/item.png",
            SkuAttributes: "{\"edition\":\"limited\"}",
            WinningAmount: 5000000m,
            DepositAmount: 5000000m, // 100% held deposit
            PaymentDeadlineAt: deadline,
            Source: "BUY_NOW"
        );

        // Act
        var result = await _service.ReceiveSettlementAsync(request);

        // Assert
        result.Should().NotBeNull();
        result.IsNewlyCreated.Should().BeTrue();
        result.Response.AuctionId.Should().Be(auctionId);
        result.Response.WinnerId.Should().Be(winnerId);
        result.Response.OrderNo.Should().StartWith("AO-");
        result.Response.Status.Should().Be("PendingPayment");

        var savedOrder = await _dbContext.AuctionOrders.FindAsync(result.Response.OrderId);
        savedOrder.Should().NotBeNull();
        savedOrder!.WinningAmount.Should().Be(5000000m);
        savedOrder.DepositAmount.Should().Be(5000000m);
        savedOrder.RemainingAmount.Should().Be(0m); // 5,000,000 - 5,000,000 = 0
        savedOrder.OrderSource.Should().Be(AuctionOrderSource.BuyNow);
        savedOrder.PlatformFeeAmount.Should().Be(250000m); // 5% of 5,000,000
        savedOrder.SellerReceiveAmount.Should().Be(4750000m); // 95% of 5,000,000
        savedOrder.ShippingFeeAmount.Should().BeNull();
        savedOrder.TotalAmount.Should().BeNull(); // Awaiting buyer shipping submission
        savedOrder.Status.Should().Be(SubOrderStatus.PendingPayment);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_WithBuyNowSource_WhenRepeatedIdentically_ReturnsExistingOrder_Idempotently()
    {
        // Arrange
        var auctionId = Guid.NewGuid();
        var winnerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var winningBidId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var deadline = DateTimeOffset.UtcNow.AddHours(24);

        var request = new AuctionSettlementRequest(
            AuctionId: auctionId,
            WinnerId: winnerId,
            SellerId: sellerId,
            WinningBidId: winningBidId,
            ProductId: productId,
            SkuId: null,
            ProductName: "Buy Now Item",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 3000000m,
            DepositAmount: 3000000m,
            PaymentDeadlineAt: deadline,
            Source: "BUY_NOW"
        );

        var firstResult = await _service.ReceiveSettlementAsync(request);
        firstResult.IsNewlyCreated.Should().BeTrue();

        // Act
        var secondResult = await _service.ReceiveSettlementAsync(request);

        // Assert
        secondResult.Should().NotBeNull();
        secondResult.IsNewlyCreated.Should().BeFalse();
        secondResult.Response.OrderId.Should().Be(firstResult.Response.OrderId);
        secondResult.Response.OrderNo.Should().Be(firstResult.Response.OrderNo);
    }

    [Fact]
    public async Task SubmitShippingAsync_ForBuyNowOrder_CalculatesTotalAmount_EqualToShippingFeeAmount()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var skuId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-BUYNOW-0001",
            AuctionId = Guid.NewGuid(),
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = productId,
            SkuId = skuId,
            ProductNameSnapshot = "Buy Now Collectible",
            WinningAmount = 5000000m,
            DepositAmount = 5000000m,
            RemainingAmount = 0m, // 100% held deposit
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            OrderSource = AuctionOrderSource.BuyNow,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(20)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _catalogClientMock
            .Setup(c => c.GetSkuDetailsAsync(skuId, default))
            .ReturnsAsync(new CatalogProductCheckResult(skuId, productId, sellerId, "SKU-001", 1000m, true, 10, null, 500));

        _fulfillmentClientMock
            .Setup(f => f.ValidateLocationAsync(202, 1442, "20101", It.IsAny<CancellationToken>()))
            .ReturnsAsync(LocationCheckResult.Confirmed("Ho Chi Minh", "District 1", "Ben Nghe"));

        _fulfillmentClientMock
            .Setup(f => f.CalculateShopShippingFeeAsync(It.IsAny<ShopShippingQuoteRequest>(), default))
            .ReturnsAsync(35000m); // Carrier fee: 35,000 VND

        var request = new SubmitAuctionShippingRequest(
            ShippingAddress: new ShippingAddressDto(
                FullName: "Tran Van B",
                PhoneNumber: "0912345678",
                AddressLine: "456 Nguyen Hue",
                ProvinceName: "Ho Chi Minh",
                DistrictName: "District 1",
                WardName: "Ben Nghe",
                GhnDistrictId: 1442,
                GhnWardCode: "20101",
                ProvinceId: 202
            ),
            ContactPhone: "0912345678"
        );

        // Act
        var response = await _service.SubmitShippingAsync(orderId, buyerId, request);

        // Assert
        response.Should().NotBeNull();
        response.ShippingFeeAmount.Should().Be(35000m);
        response.TotalAmount.Should().Be(35000m); // RemainingAmount (0) + ShippingFee (35,000) = 35,000

        var updatedOrder = await _dbContext.AuctionOrders.FindAsync(orderId);
        updatedOrder!.TotalAmount.Should().Be(35000m);
        updatedOrder.ShippingFeeAmount.Should().Be(35000m);
        updatedOrder.RemainingAmount.Should().Be(0m);
    }

    [Fact]
    public async Task PayAuctionOrderAsync_ForBuyNowOrder_DebitsOnlyShippingFee_TransitionsToPaid_AndDispatchesCallbackWithBuyNowSource()
    {
        // Arrange
        var buyerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var auctionId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();

        var auctionOrder = new AuctionOrder
        {
            Id = orderId,
            OrderNo = "AO-BUYNOW-PAY-01",
            AuctionId = auctionId,
            BuyerId = buyerId,
            SellerId = sellerId,
            WinningBidId = Guid.NewGuid(),
            ProductId = Guid.NewGuid(),
            ProductNameSnapshot = "Rare Sculpture",
            WinningAmount = 5000000m,
            DepositAmount = 5000000m,
            RemainingAmount = 0m,
            ShippingAddress = "{\"fullName\":\"Tran Van B\"}",
            ShippingFeeAmount = 35000m,
            TotalAmount = 35000m, // Only shipping fee
            SellerReceiveAmount = 4750000m,
            PlatformFeeAmount = 250000m,
            OrderSource = AuctionOrderSource.BuyNow,
            Status = SubOrderStatus.PendingPayment,
            PaymentMethod = PaymentMethod.Wallet,
            PaymentDeadlineAt = DateTimeOffset.UtcNow.AddHours(12)
        };
        _dbContext.AuctionOrders.Add(auctionOrder);
        await _dbContext.SaveChangesAsync();

        _walletClientMock
            .Setup(w => w.PayOrderAsync(orderId, buyerId, 35000m, null, default))
            .ReturnsAsync(WalletPaymentResult.Success(transactionId.ToString()));

        _auctionClientMock
            .Setup(a => a.NotifyPaymentStatusAsync(auctionId, It.Is<AuctionPaymentStatusCallbackRequest>(r =>
                r.OrderId == orderId &&
                r.WinnerId == buyerId &&
                r.Status == "Paid" &&
                r.Amount == 5000000m &&
                r.OrderSource == "BUY_NOW" && // Wire format must be BUY_NOW
                r.PaidAt.HasValue &&
                r.EventId.HasValue), default))
            .ReturnsAsync(true);

        // Act
        var response = await _service.PayAuctionOrderAsync(orderId, buyerId);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be("Paid");
        response.WalletTransactionId.Should().Be(transactionId);

        _walletClientMock.Verify(w => w.PayOrderAsync(orderId, buyerId, 35000m, null, default), Times.Once);
        _auctionClientMock.Verify(a => a.NotifyPaymentStatusAsync(auctionId, It.Is<AuctionPaymentStatusCallbackRequest>(r =>
            r.OrderSource == "BUY_NOW"), default), Times.Once);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_WhenAuctionClosedBelowReserveAndSellerApproved_ProcessesAsStandardWinnerSettlement()
    {
        // Arrange
        var auctionId = Guid.NewGuid();
        var winnerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var winningBidId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var deadline = DateTimeOffset.UtcNow.AddHours(24);

        // When Seller approves below-reserve bid, AuctionService sends standard WINNER settlement
        var request = new AuctionSettlementRequest(
            AuctionId: auctionId,
            WinnerId: winnerId,
            SellerId: sellerId,
            WinningBidId: winningBidId,
            ProductId: productId,
            SkuId: null,
            ProductName: "Reserve Price Approved Art",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 8500000m,
            DepositAmount: 850000m,
            PaymentDeadlineAt: deadline,
            Source: "WINNER"
        );

        // Act
        var result = await _service.ReceiveSettlementAsync(request);

        // Assert
        result.Should().NotBeNull();
        result.IsNewlyCreated.Should().BeTrue();
        result.Response.Status.Should().Be("PendingPayment");

        var savedOrder = await _dbContext.AuctionOrders.FindAsync(result.Response.OrderId);
        savedOrder.Should().NotBeNull();
        savedOrder!.OrderSource.Should().Be(AuctionOrderSource.Winner);
        savedOrder.WinningAmount.Should().Be(8500000m);
        savedOrder.DepositAmount.Should().Be(850000m);
        savedOrder.RemainingAmount.Should().Be(7650000m);
        savedOrder.PlatformFeeAmount.Should().Be(425000m);
        savedOrder.SellerReceiveAmount.Should().Be(8075000m);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_BuyNowWithNullWinningBidId_CreatesOrderSuccessfully()
    {
        // Arrange
        var auctionId = Guid.NewGuid();
        var winnerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var deadline = DateTimeOffset.UtcNow.AddHours(24);

        var request = new AuctionSettlementRequest(
            AuctionId: auctionId,
            WinnerId: winnerId,
            SellerId: sellerId,
            WinningBidId: null,
            ProductId: productId,
            SkuId: null,
            ProductName: "Buy Now Laptop",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 20000000m,
            DepositAmount: 20000000m,
            PaymentDeadlineAt: deadline,
            Source: "BUY_NOW"
        );

        // Act
        var result = await _service.ReceiveSettlementAsync(request);

        // Assert
        result.Should().NotBeNull();
        result.IsNewlyCreated.Should().BeTrue();
        result.Response.Status.Should().Be("PendingPayment");

        var savedOrder = await _dbContext.AuctionOrders.FindAsync(result.Response.OrderId);
        savedOrder.Should().NotBeNull();
        savedOrder!.WinningBidId.Should().BeNull();
        savedOrder.OrderSource.Should().Be(AuctionOrderSource.BuyNow);
        savedOrder.RemainingAmount.Should().Be(0m);
    }

    [Fact]
    public async Task ReceiveSettlementAsync_WinnerSourceWithNullWinningBidId_ThrowsValInvalidSettlement()
    {
        // Arrange
        var request = new AuctionSettlementRequest(
            AuctionId: Guid.NewGuid(),
            WinnerId: Guid.NewGuid(),
            SellerId: Guid.NewGuid(),
            WinningBidId: null,
            ProductId: Guid.NewGuid(),
            SkuId: null,
            ProductName: "Auction Item",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 5000000m,
            DepositAmount: 500000m,
            PaymentDeadlineAt: DateTimeOffset.UtcNow.AddHours(24),
            Source: "WINNER"
        );

        // Act & Assert
        var ex = await Assert.ThrowsAsync<CommerceDomainException>(() => _service.ReceiveSettlementAsync(request));
        ex.ErrorCode.Should().Be("VAL_INVALID_SETTLEMENT");
        ex.Message.Should().Contain("Winning bid ID is required for winner and second-chance settlements.");
    }

    [Fact]
    public async Task ReceiveSettlementAsync_BuyNowIdempotency_BothNullWinningBidId_ReturnsExistingOrder()
    {
        // Arrange
        var auctionId = Guid.NewGuid();
        var winnerId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var deadline = DateTimeOffset.UtcNow.AddHours(24);

        var request = new AuctionSettlementRequest(
            AuctionId: auctionId,
            WinnerId: winnerId,
            SellerId: sellerId,
            WinningBidId: null,
            ProductId: productId,
            SkuId: null,
            ProductName: "Buy Now Laptop",
            ProductImageUrl: null,
            SkuAttributes: null,
            WinningAmount: 15000000m,
            DepositAmount: 15000000m,
            PaymentDeadlineAt: deadline,
            Source: "BUY_NOW"
        );

        // Act
        var result1 = await _service.ReceiveSettlementAsync(request);
        var result2 = await _service.ReceiveSettlementAsync(request);

        // Assert
        result1.IsNewlyCreated.Should().BeTrue();
        result2.IsNewlyCreated.Should().BeFalse();
        result2.Response.OrderId.Should().Be(result1.Response.OrderId);
    }
}
