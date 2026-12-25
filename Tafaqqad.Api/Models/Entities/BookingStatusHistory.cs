using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Models.Entities;

public class BookingStatusHistory
{
    public Guid Id { get; set; }

    public Guid BookingId { get; set; }
    public Booking Booking { get; set; } = null!;

    public BookingStatus? FromStatus { get; set; }   // null for the very first entry
    public BookingStatus ToStatus { get; set; }

    public Guid? ChangedByUserId { get; set; }       // null = the system (task 2: nobody replied in time)
    public User? ChangedByUser { get; set; }

    public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
    public string? Note { get; set; }
}