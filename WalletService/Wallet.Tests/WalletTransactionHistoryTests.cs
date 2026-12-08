using Wallet.Application.Features.Wallets.Queries.ListTransactions;
using Wallet.Domain.Entities;
using Wallet.Domain.Enums;
using Wallet.Tests.Support;
using Xunit;

namespace Wallet.Tests;

public sealed class WalletTransactionHistoryTests
{
    [Theory]
    [InlineData(WalletTransactionType.TopupStripe, "none", 0, 100000, 100000, "Stripe")]
    [InlineData(WalletTransactionType.PurchaseDebit, "none", 100000, 0, -100000, "Wallet")]
    [InlineData(WalletTransactionType.DirectGatewayPayment, "stripe", 200000, 200000, 0, "Stripe")]
    [InlineData(WalletTransactionType.DirectGatewayPayment, "vnpay", 200000, 200000, 0, "VnPay")]
    [InlineData(WalletTransactionType.DirectGatewayPayment, "other-owner", 0, 0, 0, null)]
    [InlineData(WalletTransactionType.DirectGatewayPayment, "none", 0, 0, 0, null)]
    public async Task ReportsStoredBalanceMovementIndependentlyOfTransactionAmount(
        WalletTransactionType type, string evidence, int before, int after, int delta, string? method)
    {
        using var context = new TestWalletDbContext(Guid.NewGuid().ToString());
        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var directPaymentId = Guid.NewGuid();
        context.WalletTransactions.Add(new WalletTransaction
        {
            WalletId = Guid.NewGuid(), UserId = userId.ToString(), ReferenceId = orderId,
            Type = type, Amount = 100_000m, BalanceBefore = before, BalanceAfter = after,
            Status = TransactionStatus.Success
        });
        context.WalletTransactions.Add(new WalletTransaction
        {
            WalletId = Guid.NewGuid(), UserId = Guid.NewGuid().ToString(),
            Type = WalletTransactionType.TopupStripe, Amount = 50_000m, Status = TransactionStatus.Success
        });
        if (evidence != "none")
        {
            context.DirectPaymentOrders.Add(new DirectPaymentOrder
            {
                Id = directPaymentId, OrderId = orderId, Amount = 100_000m, Status = TopupStatus.Success,
                VnpTxnRef = evidence == "vnpay" ? "legacy-reference" : null
            });
        }
        if (evidence is "stripe" or "other-owner")
        {
            context.StripePaymentAttempts.Add(new StripePaymentAttempt
            {
                DirectPaymentOrderId = directPaymentId, Purpose = StripePaymentPurpose.DirectOrder,
                OwnerId = evidence == "stripe" ? userId : Guid.NewGuid(), Amount = 100_000m,
                RequestFingerprint = "test-fingerprint", ProviderIdempotencyKey = "test-attempt"
            });
        }
        await context.SaveChangesAsync(default);

        var result = await new ListTransactionsQueryHandler(context).Handle(
            new ListTransactionsQuery { UserId = userId.ToString() }, default);

        var item = Assert.Single(result.Items);
        Assert.Equal(100_000m, item.Amount);
        Assert.Equal((decimal)before, item.BalanceBefore);
        Assert.Equal((decimal)after, item.BalanceAfter);
        Assert.Equal((decimal)delta, item.BalanceDelta);
        Assert.Equal(method, item.PaymentMethod);
    }
}
