namespace Notification.Tests;

using Notification.Application.Services.WalletTopups;
using Xunit;

public sealed class WalletTopupReceiptTests
{
    [Theory]
    [InlineData(10000, "10.000 VND")]
    [InlineData(99999999, "99.999.999 VND")]
    public void Render_ShowsConfirmedAmountAndLocalDateWithinDeliveryLimit(int amount, string expectedAmount)
    {
        var confirmedAt = new DateTimeOffset(2026, 11, 30, 18, 35, 0, TimeSpan.Zero);
        var transactionId = Guid.Parse("a6ab5069-984d-4902-945d-c7ca4cf14f13");

        var receipt = WalletTopupReceipt.Render(amount, confirmedAt, transactionId);

        Assert.Contains("Nạp tiền vào ví thành công", receipt);
        Assert.Contains(expectedAmount, receipt);
        Assert.Contains("01:35, 01/12/2026 (UTC+7)", receipt);
        Assert.Contains(transactionId.ToString("D"), receipt);
        Assert.Contains("Lịch sử giao dịch", receipt);
        Assert.InRange(receipt.Length, 1, 4000);
    }
}
