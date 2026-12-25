using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

public class BookingExpiryOptions
{
    public bool Enabled { get; set; } = true;
    public int ReplyHours { get; set; } = 48;          // how long the office or the client has to reply
    public int CheckEveryMinutes { get; set; } = 60;
}

/// Task 2: closes unpaid bookings that nobody answered, so they stop holding a place in the office's day.
/// The time is up ReplyHours after the last status change, or when the inspection day starts (Jordan), whichever is first.
///   The office didn't reply  (Requested, Accepted)            -> Rejected, reason NoResponse (the client can rebook)
///   The client didn't reply  (PriceProposed, PriceApproved)   -> Cancelled
/// A paid booking is never touched.
public class BookingExpiryService
{
    public const string ClientTimeoutReason = "انتهت المهلة دون الموافقة على السعر وإتمام الدفع.";

    private static readonly BookingStatus[] Waiting =
    {
        BookingStatus.Requested, BookingStatus.Accepted,
        BookingStatus.PriceProposed, BookingStatus.PriceApproved
    };

    private readonly AppDbContext _db;
    private readonly IAppEmailSender _email;
    private readonly BookingExpiryOptions _opt;
    private readonly ILogger<BookingExpiryService> _log;

    public BookingExpiryService(AppDbContext db, IAppEmailSender email, IOptions<BookingExpiryOptions> options,
        ILogger<BookingExpiryService> log)
    {
        _db = db;
        _email = email;
        _opt = options.Value;
        _log = log;
    }

    /// Closes every booking whose time is up. Returns how many were closed.
    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var ids = await Due().OrderBy(b => b.CreatedAt).Select(b => b.Id).ToListAsync(ct);

        var closed = 0;
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (await CloseAsync(id, ct)) closed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One bad booking must not stop the others; it is tried again on the next run
                _log.LogError(ex, "Could not close booking {BookingId} after its time ran out", id);
            }
        }
        return closed;
    }

    private IQueryable<Booking> Due()
    {
        var today = JordanClock.Today;
        var cutoff = DateTime.UtcNow.AddHours(-_opt.ReplyHours);
        return _db.Bookings.Where(b => Waiting.Contains(b.Status)
            && (b.ScheduledDate <= today
                || (b.StatusHistory.Max(h => (DateTime?)h.ChangedAt) ?? b.CreatedAt) <= cutoff));
    }

    private async Task<bool> CloseAsync(Guid id, CancellationToken ct)
    {
        _db.ChangeTracker.Clear();      // nothing is left over from the booking before
        Booking? booking;
        bool officeWasSilent;

        await using (var tx = await _db.Database.BeginTransactionAsync(ct))
        {
            // The same lock as pay and cancel: a booking can't be paid while it is being closed
            if (!await SqlLocks.TryAcquireAsync(_db, $"booking-pay:{id}", timeoutMs: 2_000)) return false;

            // Read AFTER taking the lock, with the same rule: someone may have replied a moment ago
            booking = await Due()
                .Include(b => b.Client)
                .Include(b => b.Office).ThenInclude(o => o.OwnerUser)
                .FirstOrDefaultAsync(b => b.Id == id, ct);
            if (booking is null) return false;

            officeWasSilent = booking.Status is BookingStatus.Requested or BookingStatus.Accepted;
            if (officeWasSilent)
            {
                booking.RejectionCode = RejectionReasons.NoResponse.Code;
                booking.RejectionReason = RejectionReasons.NoResponse.TextAr;
                BookingWorkflow.Move(_db, booking, BookingStatus.Rejected, actorUserId: null, booking.RejectionReason);
            }
            else
            {
                booking.CancellationReason = ClientTimeoutReason;
                BookingWorkflow.Move(_db, booking, BookingStatus.Cancelled, actorUserId: null, ClientTimeoutReason);
            }

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return false;      // RowVersion: the office or the client replied at the same moment, and they win
            }
            await tx.CommitAsync(ct);
        }

        // An old booking whose day already passed (the server was off): close it quietly
        if (booking.ScheduledDate >= JordanClock.Today) await NotifyAsync(booking, officeWasSilent);
        return true;
    }

    private async Task NotifyAsync(Booking b, bool officeWasSilent)
    {
        var nl = Environment.NewLine;
        var date = $"{b.ScheduledDate:yyyy-MM-dd}";

        await TrySendAsync(b.Client.Email, "انتهت مهلة طلب الفحص - تفقّد",
            $"مرحباً {b.Client.FullName}،{nl}" + (officeWasSilent
                ? $"لم يردّ {b.Office.Name} على طلب الفحص بتاريخ {date} خلال المهلة المحددة، فتم إغلاق الطلب.{nl}" +
                  "يمكنك اختيار موعد آخر أو مكتب آخر من المنصة."
                : $"انتهت مهلة الموافقة على السعر والدفع لموعد الفحص بتاريخ {date} لدى {b.Office.Name}، فتم إلغاء الحجز.{nl}" +
                  "لم يتم خصم أي مبلغ، ويمكنك الحجز من جديد من المنصة."), b.Id);

        await TrySendAsync(b.Office.OwnerUser.Email, "انتهت مهلة طلب فحص - تفقّد",
            $"مرحباً {b.Office.OwnerUser.FullName}،{nl}" + (officeWasSilent
                ? $"انتهت مهلة الرد على طلب الفحص بتاريخ {date}، فتم إغلاقه تلقائياً."
                : $"لم يوافق العميل على السعر أو لم يدفع خلال المهلة لموعد {date}، فتم إلغاء الحجز وأصبح الموعد متاحاً."), b.Id);
    }

    private async Task TrySendAsync(string to, string subject, string body, Guid bookingId)
    {
        try
        {
            await _email.SendAsync(to, subject, body);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not send the time-ran-out email for booking {BookingId}", bookingId);
        }
    }
}
