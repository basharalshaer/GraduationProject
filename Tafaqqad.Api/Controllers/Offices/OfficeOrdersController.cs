using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Offices;

[Route("api/office/orders")]
public class OfficeOrdersController : OfficeApiController
{
    /// The office's tabs, in display order. Each status belongs to exactly one tab.
    private static readonly (string Key, BookingStatus[] Statuses)[] Tabs =
    {
        ("new",             new[] { BookingStatus.Requested, BookingStatus.Accepted }),
        ("awaiting-client", new[] { BookingStatus.PriceProposed, BookingStatus.PriceApproved }),
        ("upcoming",        new[] { BookingStatus.Paid }),
        ("in-progress",     new[] { BookingStatus.InProgress }),
        ("completed",       new[] { BookingStatus.Completed }),
        ("closed",          new[] { BookingStatus.Rejected, BookingStatus.Cancelled })
    };

    /// The office still has to accept (with engineer + price) or reject these.
    private static readonly BookingStatus[] DecisionStatuses = { BookingStatus.Requested, BookingStatus.Accepted };
    // PC2: the office may cancel after accepting, until the inspection starts (a paid booking is refunded in full)
    private static readonly BookingStatus[] OfficeCancellable =
    {
        BookingStatus.Accepted, BookingStatus.PriceProposed, BookingStatus.PriceApproved, BookingStatus.Paid
    };

    private static string TabOf(BookingStatus status) =>
        Tabs.First(t => t.Statuses.Contains(status)).Key;

    /// Not paid yet: the office or the client still has to act.
    private static readonly BookingStatus[] UnpaidStatuses =
    {
        BookingStatus.Requested, BookingStatus.Accepted,
        BookingStatus.PriceProposed, BookingStatus.PriceApproved
    };

    /// An unpaid booking whose day has passed (Jordan calendar). Nothing can happen to it any more
    /// (accept, approve and pay all refuse past dates). Worked out from the date, no status change:
    /// shown in the "closed" tab and it never needs a decision. Same rule as the client side.
    private static bool IsExpired(BookingStatus status, DateOnly date, DateOnly today) =>
        UnpaidStatuses.Contains(status) && date < today;

    /// The tab of a booking, taking expiry into account.
    private static string TabOf(BookingStatus status, DateOnly date, DateOnly today) =>
        IsExpired(status, date, today) ? "closed" : TabOf(status);

    /// The bookings of one tab, as a database query (the same rule as TabOf above).
    private static IQueryable<Booking> WhereTab(IQueryable<Booking> q, string key, DateOnly today)
    {
        var statuses = Tabs.First(t => t.Key == key).Statuses;
        if (key == "closed")
            return q.Where(b => statuses.Contains(b.Status)
                || (UnpaidStatuses.Contains(b.Status) && b.ScheduledDate < today));
        if (statuses.Any(s => UnpaidStatuses.Contains(s)))    // new, awaiting-client
            return q.Where(b => statuses.Contains(b.Status) && b.ScheduledDate >= today);
        return q.Where(b => statuses.Contains(b.Status));
    }

    private readonly IAppEmailSender _email;
    private readonly IPaymentGateway _payments;   // PC2: refunds when the office cancels a paid booking
    private readonly ILogger<OfficeOrdersController> _logger;

    public OfficeOrdersController(AppDbContext db, IAppEmailSender email, IPaymentGateway payments,
        ILogger<OfficeOrdersController> logger) : base(db)
    {
        _email = email;
        _payments = payments;
        _logger = logger;
    }

    /// <summary>The office's bookings with counts per tab. Optional filter by day.</summary>
    /// <param name="tab">all (default), new, awaiting-client, upcoming, in-progress, completed or closed.</param>
    /// <param name="date">Only bookings on this day (yyyy-MM-dd).</param>
    /// <param name="page">Page number, starting at 1.</param>
    /// <param name="pageSize">Items per page (1–50).</param>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? tab, [FromQuery] DateOnly? date,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var office = await GetMyOfficeAsync(track: false);
        if (office is null) return NotFound(new { message = "No office is linked to this account." });

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        var tabKey = string.IsNullOrWhiteSpace(tab) ? "all" : tab.Trim().ToLowerInvariant();
        var selected = Tabs.FirstOrDefault(t => t.Key == tabKey);
        if (tabKey != "all" && selected.Key is null)
            return BadRequest(new
            {
                message = $"Unknown tab '{tab}'. Use: all, {string.Join(", ", Tabs.Select(t => t.Key))}.",
                code = "UNKNOWN_TAB"
            });

        // Only this office's bookings - the office comes from the token
        var mine = Db.Bookings.AsNoTracking().Where(b => b.OfficeId == office.Id);
        if (date is not null)
        {
            var day = date.Value;
            mine = mine.Where(b => b.ScheduledDate == day);
        }

        var today = JordanClock.Today;

        // Badge numbers: GROUP BY status + "is the day over?", then sum per tab in memory
        var byStatus = await mine
            .GroupBy(b => new { b.Status, Past = b.ScheduledDate < today })
            .Select(g => new { g.Key.Status, g.Key.Past, Count = g.Count() })
            .ToListAsync();

        var counts = new Dictionary<string, int> { ["all"] = byStatus.Sum(x => x.Count) };
        foreach (var (key, _) in Tabs)
            counts[key] = byStatus
                .Where(x => (x.Past && UnpaidStatuses.Contains(x.Status) ? "closed" : TabOf(x.Status)) == key)
                .Sum(x => x.Count);

        var filtered = tabKey == "all" ? mine : WhereTab(mine, tabKey, today);

        // Active work: nearest day first. History (completed, closed, all): newest first.
        var nearestFirst = tabKey is "new" or "awaiting-client" or "upcoming" or "in-progress";
        filtered = nearestFirst
            ? filtered.OrderBy(b => b.ScheduledDate).ThenBy(b => b.TimeSlot == BookingTimeSlot.Afternoon).ThenBy(b => b.CreatedAt)
            : filtered.OrderByDescending(b => b.ScheduledDate).ThenByDescending(b => b.CreatedAt);

        var total = await filtered.CountAsync();

        var rows = await filtered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(b => new
            {
                b.Id,
                b.Status,
                b.ScheduledDate,
                b.TimeSlot,
                b.CreatedAt,
                b.InitialPrice,
                b.FinalPrice,
                ClientName = b.Client.FullName,
                PropertyType = b.Property.Type,
                b.Property.AreaM2,
                b.Property.Address,
                EngineerName = b.Engineer != null ? b.Engineer.User.FullName : null
            })
            .ToListAsync();

        return Ok(new OfficeOrderListResponse
        {
            Total = total,
            Page = page,
            PageSize = pageSize,
            Counts = counts,
            Items = rows.Select(r => new OfficeOrderListItemDto
            {
                Id = r.Id,
                Status = r.Status.ToString(),
                Tab = TabOf(r.Status, r.ScheduledDate, today),
                IsExpired = IsExpired(r.Status, r.ScheduledDate, today),
                NeedsDecision = DecisionStatuses.Contains(r.Status) && r.ScheduledDate >= today,
                ScheduledDate = r.ScheduledDate,
                TimeSlot = r.TimeSlot?.ToString(),
                CreatedAt = r.CreatedAt,
                InitialPrice = r.InitialPrice,
                FinalPrice = r.FinalPrice,
                ClientName = r.ClientName,
                PropertyType = r.PropertyType.ToString(),
                AreaM2 = r.AreaM2,
                Address = r.Address,
                EngineerName = r.EngineerName
            }).ToList()
        });
    }

    /// <summary>One of the office's bookings with the client, property and status history. Another office's booking gives 404.</summary>
    /// <param name="id">The booking id.</param>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Details(Guid id)
    {
        var office = await GetMyOfficeAsync(track: false);
        if (office is null) return NotFound(new { message = "No office is linked to this account." });

        var b = await Db.Bookings.AsNoTracking()
            .Where(x => x.Id == id && x.OfficeId == office.Id)       // not ours = not found
            .Select(x => new
            {
                x.Id,
                x.Status,
                x.ScheduledDate,
                x.TimeSlot,
                x.CreatedAt,
                x.InitialPrice,
                x.FinalPrice,
                x.PriceReason,
                x.RejectionReason,
                x.CancelledByRole,
                x.CancellationReason,
                Client = new { x.Client.FullName, x.Client.Phone },
                x.Property,
                Engineer = x.Engineer == null ? null : new
                {
                    x.Engineer.Id,
                    x.Engineer.User.FullName,
                    x.Engineer.Specialty,
                    x.Engineer.YearsExperience
                },
                Payment = x.Payment == null ? null : new { x.Payment.Status, x.Payment.Amount, x.Payment.PaidAt, x.Payment.RefundAmount, x.Payment.RefundedAt, x.Payment.CommissionPercent, x.Payment.CommissionAmount },
                Report = x.Report == null ? null : new
                {
                    x.Report.ReportNo,
                    x.Report.Status,
                    x.Report.OverallScore,
                    x.Report.IssuedAt
                },
                History = x.StatusHistory
                    .OrderBy(h => h.ChangedAt)
                    .Select(h => new { h.FromStatus, h.ToStatus, Role = (UserRole?)h.ChangedByUser!.Role, h.ChangedAt, h.Note })
                    .ToList()
            })
            .FirstOrDefaultAsync();

        if (b is null) return NotFound(new { message = "Booking not found." });

        // An expired booking (unpaid, day passed) is closed: no accept / reject buttons
        var expired = IsExpired(b.Status, b.ScheduledDate, JordanClock.Today);

        return Ok(new OfficeOrderDetailsDto
        {
            Id = b.Id,
            Status = b.Status.ToString(),
            Tab = expired ? "closed" : TabOf(b.Status),
            IsExpired = expired,
            NeedsDecision = DecisionStatuses.Contains(b.Status) && !expired,
            CanCancel = OfficeCancellable.Contains(b.Status) && !expired,
            ScheduledDate = b.ScheduledDate,
            TimeSlot = b.TimeSlot?.ToString(),
            CreatedAt = b.CreatedAt,
            InitialPrice = b.InitialPrice,
            FinalPrice = b.FinalPrice,
            PriceReason = b.PriceReason,
            RejectionReason = b.RejectionReason,
            CancelledBy = b.CancelledByRole?.ToString()
                // Task 2: cancelled by nobody = the time to reply ran out
                ?? (b.Status == BookingStatus.Cancelled && b.History.LastOrDefault() is { Role: null } ? "System" : null),
            CancellationReason = b.CancellationReason,
            Client = new OfficeOrderClientDto { FullName = b.Client.FullName, Phone = b.Client.Phone },
            Property = BookingPropertyDto.From(b.Property),
            Engineer = b.Engineer is null ? null : new OfficeOrderEngineerDto
            {
                Id = b.Engineer.Id,
                FullName = b.Engineer.FullName,
                Specialty = b.Engineer.Specialty,
                YearsExperience = b.Engineer.YearsExperience
            },
            Payment = b.Payment is null ? null : new OfficeOrderPaymentDto
            {
                Status = b.Payment.Status.ToString(),
                Amount = b.Payment.Amount,
                PaidAt = b.Payment.PaidAt,
                RefundAmount = b.Payment.RefundAmount,
                RefundedAt = b.Payment.RefundedAt,
                CommissionPercent = b.Payment.CommissionPercent,
                CommissionAmount = b.Payment.CommissionAmount,
                NetAmount = b.Payment.Amount - (b.Payment.RefundAmount ?? 0m) - b.Payment.CommissionAmount
            },
            Report = b.Report is null ? null : new OfficeOrderReportDto
            {
                ReportNo = b.Report.ReportNo,
                Status = b.Report.Status.ToString(),
                OverallScore = b.Report.OverallScore,
                IssuedAt = b.Report.IssuedAt
            },
            History = b.History.Select(h => new BookingHistoryItemDto
            {
                FromStatus = h.FromStatus?.ToString(),
                ToStatus = h.ToStatus.ToString(),
                ChangedBy = h.Role?.ToString() ?? "System",
                ChangedAt = h.ChangedAt,
                Note = h.Note
            }).ToList()
        });

    }

    /// <summary>The office's active engineers, marked available or busy on this booking's day.</summary>
    /// <param name="id">The booking id.</param>
    [HttpGet("{id:guid}/available-engineers")]
    public async Task<IActionResult> AvailableEngineers(Guid id)
    {
        var office = await GetMyOfficeAsync(track: false);
        if (office is null) return NotFound(new { message = "No office is linked to this account." });

        var booking = await Db.Bookings.AsNoTracking()
            .Where(b => b.Id == id && b.OfficeId == office.Id)
            .Select(b => new { b.Id, b.ScheduledDate })
            .FirstOrDefaultAsync();
        if (booking is null) return NotFound(new { message = "Booking not found." });

        var day = booking.ScheduledDate;

        // Only engineers who can actually work: active in the office AND an active login
        var rows = await Db.Engineers.AsNoTracking()
    .Where(e => e.OfficeId == office.Id
        && e.Status == EngineerStatus.Active && e.User.Status == UserStatus.Active)
    .Select(e => new
    {
        e.Id,
        e.User.FullName,
        e.Specialty,
        e.YearsExperience,
        e.MaxDailyInspections,
        // Task 4: live bookings he already has that day (this booking itself doesn't count)
        Assigned = Db.Bookings.Count(o => o.EngineerId == e.Id && o.ScheduledDate == day
            && o.Id != booking.Id
            && o.Status != BookingStatus.Rejected && o.Status != BookingStatus.Cancelled)
    })
    .ToListAsync();

        var items = rows
            .Select(r => new AvailableEngineerDto
            {
                Id = r.Id,
                FullName = r.FullName,
                Specialty = r.Specialty,
                YearsExperience = r.YearsExperience,
                MaxDailyInspections = r.MaxDailyInspections,
                AssignedThatDay = r.Assigned,
                Remaining = Math.Max(0, r.MaxDailyInspections - r.Assigned),
                IsAvailable = r.Assigned < r.MaxDailyInspections
            })
            .OrderByDescending(e => e.IsAvailable)
            .ThenByDescending(e => e.Remaining)
            .ThenByDescending(e => e.YearsExperience)
            .ThenBy(e => e.FullName)
            .ToList();

        return Ok(new AvailableEngineersResponse { Date = day, Items = items });
    }

    /// <summary>Accepts a booking: assigns one of the office's engineers and sets the final price.</summary>
    /// <remarks>
    /// Moves the booking to PriceProposed; the client then approves or declines the price.
    /// Error codes: OFFICE_NOT_ACTIVE, NOT_AWAITING_DECISION, BOOKING_DATE_PASSED, PRICE_REASON_REQUIRED,
    /// ENGINEER_NOT_FOUND, ENGINEER_INACTIVE, ENGINEER_BUSY, ENGINEER_BUSY_TRY_AGAIN.office
    /// </remarks>
    /// <param name="id">The booking id.</param>
    [HttpPost("{id:guid}/accept")]
    public async Task<IActionResult> Accept(Guid id, AcceptOrderRequest req)
    {
        var office = await GetMyOfficeAsync(track: false);
        if (office is null) return NotFound(new { message = "No office is linked to this account." });
        if (office.Status == OfficeStatus.Suspended)
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "This office is suspended. Please contact support." });
        if (office.Status != OfficeStatus.Active)
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "Complete your office profile (seal, prices, engineers, hours) before accepting orders.",
                code = "OFFICE_NOT_ACTIVE"
            });

        var actorId = CurrentUserId!.Value;

        var booking = await Db.Bookings
            .Include(b => b.Client)
            .FirstOrDefaultAsync(b => b.Id == id && b.OfficeId == office.Id);
        if (booking is null) return NotFound(new { message = "Booking not found." });

        if (!DecisionStatuses.Contains(booking.Status)
            || !BookingWorkflow.CanMove(booking.Status, BookingStatus.PriceProposed))
            return Conflict(new
            {
                message = $"This booking is no longer waiting for a decision (it is {booking.Status}).",
                code = "NOT_AWAITING_DECISION"
            });

        if (booking.ScheduledDate < JordanClock.Today)
            return Conflict(new { message = "The booking date has already passed.", code = "BOOKING_DATE_PASSED" });

        // A price different from the list price must be explained to the client
        var finalPrice = Math.Round(req.FinalPrice, 2);
        var priceReason = string.IsNullOrWhiteSpace(req.PriceReason) ? null : req.PriceReason.Trim();
        if (finalPrice != booking.InitialPrice && priceReason is null)
            return BadRequest(new
            {
                message = "Explain to the client why the price differs from the list price.",
                code = "PRICE_REASON_REQUIRED"
            });

        // The engineer must be ours and able to work
        var engineer = await Db.Engineers
            .Include(e => e.User)
            .FirstOrDefaultAsync(e => e.Id == req.EngineerId!.Value && e.OfficeId == office.Id);
        if (engineer is null)
            return BadRequest(new { message = "This engineer is not in your office.", code = "ENGINEER_NOT_FOUND" });
        if (engineer.Status != EngineerStatus.Active || engineer.User.Status != UserStatus.Active)
            return BadRequest(new { message = "This engineer can't take inspections right now.", code = "ENGINEER_INACTIVE" });

        await using (var tx = await Db.Database.BeginTransactionAsync())
        {
            // One assignment at a time per engineer + day
            var lockName = $"engineer-day:{engineer.Id}:{booking.ScheduledDate:yyyy-MM-dd}";
            if (!await SqlLocks.TryAcquireAsync(Db, lockName))
                return Conflict(new { message = "Please try again in a moment.", code = "ENGINEER_BUSY_TRY_AGAIN" });

                        // Task 4: the engineer can take up to MaxDailyInspections live bookings on one day
            var assigned = await Db.Bookings.CountAsync(o => o.EngineerId == engineer.Id
                && o.ScheduledDate == booking.ScheduledDate && o.Id != booking.Id
                && o.Status != BookingStatus.Rejected && o.Status != BookingStatus.Cancelled);
            if (assigned >= engineer.MaxDailyInspections)
                return Conflict(new
                {
                    message = $"This engineer's day is full ({assigned} of {engineer.MaxDailyInspections} inspections).",
                    code = "ENGINEER_BUSY",
                    limit = engineer.MaxDailyInspections,
                    assigned
                });

            booking.EngineerId = engineer.Id;
            booking.FinalPrice = finalPrice;
            booking.PriceReason = priceReason;
            BookingWorkflow.Move(Db, booking, BookingStatus.PriceProposed, actorId, priceReason);

            Db.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                ActorUserId = actorId,
                OfficeId = office.Id,
                Action = "BookingAccepted",
                OldValue = $"{booking.InitialPrice:0.##} JOD",
                NewValue = $"{booking.ScheduledDate:yyyy-MM-dd}: {engineer.User.FullName}, {finalPrice:0.##} JOD",
                CreatedAt = DateTime.UtcNow
            });

            // RowVersion: if the client cancelled meanwhile, this throws and the handler returns 409
            await Db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        var emailSent = false;
        try
        {
            await _email.SendAsync(booking.Client.Email, "تم قبول طلب الفحص - تفقّد",
                $"مرحباً {booking.Client.FullName}،{Environment.NewLine}" +
                $"وافق {office.Name} على طلب الفحص بتاريخ {TimeSlots.When(booking)}.{Environment.NewLine}" +
                $"المهندس: {engineer.User.FullName}{Environment.NewLine}" +
                $"السعر النهائي: {finalPrice:0.##} دينار" +
                (priceReason is null ? "" : $"{Environment.NewLine}سبب تعديل السعر: {priceReason}") +
                $"{Environment.NewLine}يرجى الدخول للموافقة على السعر وإتمام الدفع.");
            emailSent = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not email client about accepted booking {BookingId}", booking.Id);
        }

        return Ok(new
        {
            id = booking.Id,
            status = booking.Status.ToString(),
            engineerName = engineer.User.FullName,
            finalPrice,
            emailSent,
            message = "Accepted. The client will be asked to approve the price."
        });
    }
    /// <summary>R1: the fixed reasons an office can pick when it rejects a booking.</summary>
    [HttpGet("rejection-reasons")]
    public IActionResult RejectionReasonList() =>
        Ok(RejectionReasons.All.Select(r => new RejectionReasonDto
        {
            Code = r.Code.ToString(),
            TextAr = r.TextAr,
            AllowsRebook = r.AllowsRebook
        }));

    /// <summary>Rejects a booking with one of the fixed reasons; the client sees its Arabic text. The day's place is freed.</summary>
    /// <remarks>Error codes: INVALID_REJECTION_CODE, NOT_AWAITING_DECISION.</remarks>
    /// <param name="id">The booking id.</param>
    [HttpPost("{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, RejectOrderRequest req)
    {
        var office = await GetMyOfficeAsync(track: false);
        if (office is null) return NotFound(new { message = "No office is linked to this account." });
        if (office.Status == OfficeStatus.Suspended)
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "This office is suspended. Please contact support." });

        // R1: the office picks a reason; the client sees its fixed text
        if (!Enum.TryParse<RejectionReasonCode>(req.Code, ignoreCase: true, out var code)
            || RejectionReasons.All.All(r => r.Code != code))      // NoResponse is only for the system
            return BadRequest(new { message = "Choose one of the rejection reasons.", code = "INVALID_REJECTION_CODE" });
        var reason = RejectionReasons.Find(code)!.TextAr;

        var actorId = CurrentUserId!.Value;

        var booking = await Db.Bookings
            .Include(b => b.Client)
            .FirstOrDefaultAsync(b => b.Id == id && b.OfficeId == office.Id);
        if (booking is null) return NotFound(new { message = "Booking not found." });

        if (!DecisionStatuses.Contains(booking.Status)
            || !BookingWorkflow.CanMove(booking.Status, BookingStatus.Rejected))
            return Conflict(new
            {
                message = $"This booking is no longer waiting for a decision (it is {booking.Status}).",
                code = "NOT_AWAITING_DECISION"
            });

        booking.RejectionCode = code;
        booking.RejectionReason = reason;
        BookingWorkflow.Move(Db, booking, BookingStatus.Rejected, actorId, reason);

        Db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            ActorUserId = actorId,
            OfficeId = office.Id,
            Action = "BookingRejected",
            OldValue = $"{booking.ScheduledDate:yyyy-MM-dd}",
            NewValue = reason,
            CreatedAt = DateTime.UtcNow
        });

        await Db.SaveChangesAsync();

        var emailSent = false;
        try
        {
            await _email.SendAsync(booking.Client.Email, "تعذّر قبول طلب الفحص - تفقّد",
                $"مرحباً {booking.Client.FullName}،{Environment.NewLine}" +
                $"نعتذر، لم يتمكن {office.Name} من قبول طلب الفحص بتاريخ {booking.ScheduledDate:yyyy-MM-dd}.{Environment.NewLine}" +
                $"السبب: {reason}{Environment.NewLine}" +
                "يمكنك اختيار مكتب آخر أو موعد آخر من المنصة.");
            emailSent = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not email client about rejected booking {BookingId}", booking.Id);
        }

        return Ok(new
        {
            id = booking.Id,
            status = booking.Status.ToString(),
            emailSent,
            message = "The booking was rejected and the client was told why."
        });
    }
    /// <summary>PC2: the fixed reasons an office can pick when it cancels a booking it accepted.</summary>
    [HttpGet("cancel-reasons")]
    public IActionResult CancelReasonList() =>
        Ok(OfficeCancelReasons.All.Select(r => new OfficeCancelReasonDto { Code = r.Code.ToString(), TextAr = r.TextAr }));

    /// <summary>PC2: the office cancels a booking it accepted, before the inspection starts.
    /// The client sees the fixed reason; a paid booking is refunded in full.</summary>
    /// <remarks>Error codes: INVALID_CANCEL_CODE, CANNOT_CANCEL, CANCEL_IN_PROGRESS, REFUND_FAILED.</remarks>
    /// <param name="id">The booking id.</param>
    /// <param name="req">The reason code.</param>
    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, OfficeCancelOrderRequest req)
    {
        var office = await GetMyOfficeAsync(track: false);
        if (office is null) return NotFound(new { message = "No office is linked to this account." });
        if (office.Status == OfficeStatus.Suspended)
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "This office is suspended. Please contact support." });

        if (!Enum.TryParse<OfficeCancelCode>(req.Code, ignoreCase: true, out var code) || !Enum.IsDefined(code))
            return BadRequest(new { message = "Choose one of the cancel reasons.", code = "INVALID_CANCEL_CODE" });
        var reason = OfficeCancelReasons.Find(code).TextAr;

        var actorId = CurrentUserId!.Value;
        Booking booking;
        decimal? refundAmount = null;

        await using (var tx = await Db.Database.BeginTransactionAsync())
        {
            // The same lock as the client's pay and cancel: only one of them runs at a time
            if (!await SqlLocks.TryAcquireAsync(Db, $"booking-pay:{id}"))
                return Conflict(new { message = "This booking is being updated. Try again in a moment.", code = "CANCEL_IN_PROGRESS" });

            var found = await Db.Bookings
                .Include(b => b.Payment)
                .Include(b => b.Client)
                .Include(b => b.Engineer).ThenInclude(e => e!.User)
                .FirstOrDefaultAsync(b => b.Id == id && b.OfficeId == office.Id);
            if (found is null) return NotFound(new { message = "Booking not found." });
            booking = found;

            if (!OfficeCancellable.Contains(booking.Status))
                return Conflict(new
                {
                    message = $"This booking can't be cancelled now (it is {booking.Status}).",
                    code = "CANNOT_CANCEL"
                });

            // A paid booking: refund everything first; if the refund fails, nothing is cancelled
            if (booking.Status == BookingStatus.Paid && booking.Payment is { Status: PaymentStatus.Paid } payment)
            {
                if (!await RefundPolicy.TryRefundAsync(_payments, payment, RefundPolicy.OfficeCancelPercent))
                    return StatusCode(StatusCodes.Status502BadGateway, new
                    {
                        message = "The refund could not be made. Please try again.",
                        code = "REFUND_FAILED"
                    });
                refundAmount = payment.RefundAmount;
            }

            booking.CancelledByRole = UserRole.Office;
            booking.CancellationReason = reason;
            var note = refundAmount is null ? reason : $"{reason} (refund {refundAmount:0.##} JOD, 100%)";
            BookingWorkflow.Move(Db, booking, BookingStatus.Cancelled, actorId, note);

            Db.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                ActorUserId = actorId,
                OfficeId = office.Id,
                Action = "BookingCancelledByOffice",
                OldValue = $"{booking.ScheduledDate:yyyy-MM-dd}",
                NewValue = reason,
                CreatedAt = DateTime.UtcNow
            });

            await Db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        var emailSent = false;
        try
        {
            await _email.SendAsync(booking.Client.Email, "إلغاء موعد الفحص من المكتب - تفقّد",
                $"مرحباً {booking.Client.FullName}،{Environment.NewLine}" +
                $"نعتذر، قام {office.Name} بإلغاء موعد الفحص بتاريخ {booking.ScheduledDate:yyyy-MM-dd}.{Environment.NewLine}" +
                $"السبب: {reason}" +
                (refundAmount is null ? "" : $"{Environment.NewLine}تم استرجاع كامل المبلغ: {refundAmount:0.##} دينار.") +
                $"{Environment.NewLine}يمكنك حجز موعد آخر من المنصة.");
            emailSent = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not email client about office-cancelled booking {BookingId}", booking.Id);
        }

        if (booking.Engineer is not null)
        {
            try
            {
                await _email.SendAsync(booking.Engineer.User.Email, "إلغاء فحص - تفقّد",
                    $"مرحباً {booking.Engineer.User.FullName}،{Environment.NewLine}" +
                    $"تم إلغاء الفحص بتاريخ {booking.ScheduledDate:yyyy-MM-dd}.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not email engineer about cancelled booking {BookingId}", booking.Id);
            }
        }

        return Ok(new
        {
            id = booking.Id,
            status = booking.Status.ToString(),
            refund = refundAmount is null ? null : new { percent = RefundPolicy.OfficeCancelPercent, amount = refundAmount },
            emailSent,
            message = refundAmount is null ? "The booking was cancelled." : "The booking was cancelled and fully refunded."
        });
    }
}