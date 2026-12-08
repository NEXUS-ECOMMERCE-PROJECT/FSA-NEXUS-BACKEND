namespace Notification.Application.Services.WalletTopups;

using System.Globalization;

public static class WalletTopupReceipt
{
    public static string Render(decimal amount, DateTimeOffset confirmedAt, Guid transactionId)
    {
        var creditedAmount = amount.ToString("N0", CultureInfo.GetCultureInfo("vi-VN"));
        var localTime = confirmedAt.ToOffset(TimeSpan.FromHours(7))
            .ToString("HH:mm, dd/MM/yyyy", CultureInfo.InvariantCulture);

        return $"""
            <!doctype html>
            <html lang="vi">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>Nạp tiền vào ví thành công</title>
            </head>
            <body style="margin:0;background:#eff4f8;color:#17243b;font-family:Arial,sans-serif">
              <table role="presentation" width="100%" cellspacing="0" cellpadding="0" bgcolor="#eff4f8">
                <tr><td align="center" style="padding:24px 12px">
                  <table role="presentation" width="100%" cellspacing="0" cellpadding="0" bgcolor="#ffffff" style="max-width:560px;border:1px solid #dce4ee;border-radius:12px">
                    <tr><td style="padding:24px 24px 16px;border-bottom:1px solid #dce4ee">
                      <p style="margin:0;color:#065c78;font-size:15px;font-weight:bold">Ví Nexus</p>
                      <h1 style="margin:12px 0 0;font-size:24px;line-height:1.3">Nạp tiền vào ví thành công</h1>
                      <p style="margin:12px 0 0;font-size:15px;line-height:1.55">Khoản nạp đã được cộng vào ví Nexus của bạn.</p>
                    </td></tr>
                    <tr><td style="padding:20px 24px">
                      <table role="presentation" width="100%" cellspacing="0" cellpadding="0" bgcolor="#edf7f2" style="border-radius:8px">
                        <tr><td style="padding:16px">
                          <p style="margin:0;font-size:14px">Số tiền đã cộng</p>
                          <p style="margin:6px 0 0;color:#116247;font-size:28px;line-height:1.2;font-weight:bold">{creditedAmount} VND</p>
                        </td></tr>
                      </table>
                      <p style="margin:16px 0 0;font-size:14px;line-height:1.55"><strong>Thời gian xác nhận</strong><br>{localTime} (UTC+7)</p>
                      <p style="margin:12px 0 0;font-size:14px;line-height:1.55;overflow-wrap:anywhere"><strong>Mã giao dịch</strong><br>{transactionId:D}</p>
                      <p style="margin:16px 0 0;font-size:15px;line-height:1.55">Mở Ví Nexus và vào mục Lịch sử giao dịch để xem chi tiết.</p>
                    </td></tr>
                    <tr><td style="padding:16px 24px;border-top:1px solid #dce4ee;color:#4c5c70;font-size:13px;line-height:1.55">
                      Nếu bạn không thực hiện giao dịch này, hãy liên hệ bộ phận hỗ trợ Nexus.
                    </td></tr>
                  </table>
                </td></tr>
              </table>
            </body>
            </html>
            """;
    }
}
