using Tafaqqad.Api.Models.Entities;

namespace Tafaqqad.Api.Services;

public class CommissionOptions
{
    public decimal Percent { get; set; } = 10m;   // Commission:Percent
}

/// CM1: the platform's share of a paid booking. It is taken from the office's money: the client pays the same price.
/// The percentage is copied onto the payment when the client pays, so changing the setting never changes old bookings.
public static class CommissionPolicy
{
    public static decimal Amount(decimal kept, decimal percent) =>
        Math.Round(kept * percent / 100m, 2, MidpointRounding.AwayFromZero);

    /// Works the commission out again from the money that wasn't refunded (the caller saves).
    public static void Apply(Payment payment) =>
        payment.CommissionAmount = Amount(payment.Amount - (payment.RefundAmount ?? 0m), payment.CommissionPercent);
}
