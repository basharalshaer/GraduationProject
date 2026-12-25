using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

/// PC1: how much of a paid booking goes back when it is cancelled, and the refund itself.
public static class RefundPolicy
{
    public const int OfficeCancelPercent = 100;   // the office cancels: the client gets everything back

    /// The client cancels a paid booking that hasn't started.
    public static int ClientCancelPercent(DateOnly scheduled, DateOnly today) =>
        today > scheduled ? 100                     // the day passed and nobody came: the office failed
        : today >= scheduled.AddDays(-1) ? 50       // the day before, or the day itself
        : 100;                                      // two days or more before

    public static decimal Amount(decimal paid, int percent) =>
        Math.Round(paid * percent / 100m, 2, MidpointRounding.AwayFromZero);

    /// Refunds through the gateway and records it on the payment (the caller saves).
    /// False if the gateway refused; then nothing on the payment changes.
    public static async Task<bool> TryRefundAsync(IPaymentGateway gateway, Payment payment, int percent)
    {
        var amount = Amount(payment.Amount, percent);

        // The payment id is the idempotency key: a retry can never refund twice
        var result = await gateway.RefundAsync(payment.Id, payment.ProviderRef, amount);
        if (!result.Success) return false;

        payment.Status = PaymentStatus.Refunded;
        payment.RefundAmount = amount;
        payment.RefundedAt = DateTime.UtcNow;
        payment.RefundRef = result.Reference;
        CommissionPolicy.Apply(payment);   // CM1: no commission on money that went back to the client
        return true;
    }
}