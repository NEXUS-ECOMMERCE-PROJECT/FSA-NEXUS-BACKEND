namespace Commerce.Domain.Enums;

using System;

public enum PaymentMethod
{
    Wallet = 0,
    [Obsolete("VNPay payment method is decommissioned. Use Wallet, Cod, or Stripe.", false)]
    VnPay = 1,
    Cod = 2,
    Stripe = 3
}
