using System.ComponentModel.DataAnnotations;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Models.Entities;

public class Booking
{
    public Guid Id { get; set; }

    public Guid ClientId { get; set; }
    public User Client { get; set; } = null!;

    public Guid OfficeId { get; set; }
    public Office Office { get; set; } = null!;

    public Guid PropertyId { get; set; }
    public Property Property { get; set; } = null!;

    public Guid? EngineerId { get; set; }       // empty until the office assigns someone
    public Engineer? Engineer { get; set; }

    public DateOnly ScheduledDate { get; set; }
    public BookingTimeSlot? TimeSlot { get; set; }   // task 5: null = any time (bookings made before it)
    public BookingStatus Status { get; set; } = BookingStatus.Requested;

    public decimal InitialPrice { get; set; }
    public decimal? FinalPrice { get; set; }
    public string? PriceReason { get; set; }
    public string? RejectionReason { get; set; }
    public RejectionReasonCode? RejectionCode { get; set; }   // R1: the reason the office picked
                                                              // PC1: who cancelled the booking (Client or Office) and why
    public UserRole? CancelledByRole { get; set; }
    [MaxLength(500)]
    public string? CancellationReason { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// Changes automatically on every update; EF uses it to detect two people saving at once.
    [Timestamp]
    public byte[] RowVersion { get; set; } = null!;

    public ICollection<BookingStatusHistory> StatusHistory { get; set; } = new List<BookingStatusHistory>();
    public Payment? Payment { get; set; }
    public InspectionReport? Report { get; set; }
    public Review? Review { get; set; }
}