using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

/// The single place that knows which booking status changes are legal.
/// Every status change goes through Move(), which also writes the history row.
/// WHO may make a change is checked by each role's controller, not here.
public static class BookingWorkflow
{
    private static readonly Dictionary<BookingStatus, BookingStatus[]> Allowed = new()
    {
        [BookingStatus.Requested] = new[] { BookingStatus.Accepted, BookingStatus.PriceProposed, BookingStatus.Rejected, BookingStatus.Cancelled },
        [BookingStatus.Accepted] = new[] { BookingStatus.PriceProposed, BookingStatus.Rejected, BookingStatus.Cancelled },
        [BookingStatus.PriceProposed] = new[] { BookingStatus.PriceApproved, BookingStatus.Cancelled },
        [BookingStatus.PriceApproved] = new[] { BookingStatus.Paid, BookingStatus.Cancelled },
        [BookingStatus.Paid] = new[] { BookingStatus.InProgress, BookingStatus.Cancelled },
        [BookingStatus.InProgress] = new[] { BookingStatus.Completed },
        [BookingStatus.Completed] = Array.Empty<BookingStatus>(),
        [BookingStatus.Rejected] = Array.Empty<BookingStatus>(),
        [BookingStatus.Cancelled] = Array.Empty<BookingStatus>()
    };

    public static bool CanMove(BookingStatus from, BookingStatus to) => Allowed[from].Contains(to);

    /// Changes the status and adds the history row (does NOT save - the caller saves once).
    /// actorUserId is null when the system makes the change (BookingExpiryService).
    /// Throws if the change is illegal: callers check first, so this only fires on a programming error.
    public static void Move(AppDbContext db, Booking booking, BookingStatus to, Guid? actorUserId, string? note = null)
    {
        if (!CanMove(booking.Status, to))
            throw new InvalidOperationException($"Illegal booking status change: {booking.Status} -> {to}.");

        var from = booking.Status;
        booking.Status = to;

        db.BookingStatusHistories.Add(new BookingStatusHistory
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            FromStatus = from,
            ToStatus = to,
            ChangedByUserId = actorUserId,
            ChangedAt = DateTime.UtcNow,
            Note = note
        });
    }
}