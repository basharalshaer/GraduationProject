using System.ComponentModel.DataAnnotations;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Models.Entities;

public class Payment
{
    public Guid Id { get; set; }

    public Guid BookingId { get; set; }
    public Booking Booking { get; set; } = null!;

    public decimal Amount { get; set; }
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    public DateTime? PaidAt { get; set; }
    public DateTime? ReleasedAt { get; set; }    // set after the report is delivered

    /// The payment provider's transaction reference (for reconciliation and refunds).
    [MaxLength(100)]
    public string? ProviderRef { get; set; }
    // PC1: money given back when a paid booking is cancelled
    public decimal? RefundAmount { get; set; }
    public DateTime? RefundedAt { get; set; }
    [MaxLength(100)]
    public string? RefundRef { get; set; }
    // CM1: the platform's share. The percentage is the one on the day the client paid (0 = paid before CM1)
    public decimal CommissionPercent { get; set; }
    public decimal CommissionAmount { get; set; }
}