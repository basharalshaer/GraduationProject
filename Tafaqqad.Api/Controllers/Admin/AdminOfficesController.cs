using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Admin;

[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/admin/offices")]
public class AdminOfficesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly OfficeStatusService _status;
    private readonly IAppEmailSender _email;
    private readonly ILogger<AdminOfficesController> _logger;

    public AdminOfficesController(AppDbContext db, OfficeStatusService status,
        IAppEmailSender email, ILogger<AdminOfficesController> logger)
    {
        _db = db;
        _status = status;
        _email = email;
        _logger = logger;
    }

    private Guid AdminId =>
        Guid.Parse(User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// Paid work: the client paid and an engineer is assigned. An office with these can't be suspended.
    private static readonly BookingStatus[] PaidWorkStatuses = { BookingStatus.Paid, BookingStatus.InProgress };

    /// Not paid yet: cancelled automatically when the office is suspended.
    private static readonly BookingStatus[] UnpaidStatuses =
    {
        BookingStatus.Requested, BookingStatus.Accepted,
        BookingStatus.PriceProposed, BookingStatus.PriceApproved
    };

    /// Longest featured period the admin can set in one go.
    private const int MaxFeatureDays = 366;

    /// Audit text for a stored UTC time. EF returns DateTime values with Kind Unspecified, so mark them as UTC first;
    /// then the same moment always gives the same "...Z" text.
    private static string AsUtcText(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("O");

    // GET api/admin/offices?status=Active&search=&featured=true&page=1&pageSize=20
    // featured=true: only the offices whose paid featured period is still running (any status)
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? search,
        [FromQuery] bool featured = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var q = _db.Offices.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<OfficeStatus>(status, ignoreCase: true, out var s) || !Enum.IsDefined(s))
                return BadRequest(new { message = $"Unknown status '{status}'." });
            q = q.Where(o => o.Status == s);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            q = q.Where(o => o.Name.Contains(term) || o.LicenseNo.Contains(term) || o.City.Contains(term));
        }

        var now = DateTime.UtcNow;
        if (featured)
            q = q.Where(o => o.FeaturedUntil > now);

        var total = await q.CountAsync();

        var rows = await q
            .OrderBy(o => o.Name)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(o => new
            {
                o.Id,
                o.Name,
                o.LicenseNo,
                o.City,
                o.Status,
                o.DailyCapacity,
                o.RatingAvg,
                o.RatingCount,
                o.FeaturedUntil,
                OwnerEmail = _db.Users.Where(u => u.Id == o.OwnerUserId).Select(u => u.Email).FirstOrDefault(),
                ActiveEngineers = _db.Engineers.Count(e => e.OfficeId == o.Id
                    && e.Status == EngineerStatus.Active && e.User.Status == UserStatus.Active),
                PriceCount = _db.OfficePrices.Count(p => p.OfficeId == o.Id),
                ApprovedAt = _db.AuditLogs.Where(a => a.OfficeId == o.Id && a.Action == "OfficeApproved")
                    .Max(a => (DateTime?)a.CreatedAt)
            })
            .ToListAsync();

        // Counts per status for the tabs (ignores the filters, so the tabs always show the full picture)
        var counts = await _db.Offices.AsNoTracking()
            .GroupBy(o => o.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync();

        // Offices featured right now, for the "featured" tab (also ignores the filters)
        var featuredCount = await _db.Offices.AsNoTracking().CountAsync(o => o.FeaturedUntil > now);

        return Ok(new AdminOfficeListResponse
        {
            Total = total,
            Page = page,
            PageSize = pageSize,
            FeaturedCount = featuredCount,
            StatusCounts = Enum.GetValues<OfficeStatus>()
                .ToDictionary(s => s.ToString(), s => counts.FirstOrDefault(c => c.Key == s)?.Count ?? 0),
            Items = rows.Select(r => new AdminOfficeListItemDto
            {
                Id = r.Id,
                Name = r.Name,
                LicenseNo = r.LicenseNo,
                City = r.City,
                Status = r.Status.ToString(),
                OwnerEmail = r.OwnerEmail,
                ActiveEngineers = r.ActiveEngineers,
                PriceCount = r.PriceCount,
                DailyCapacity = r.DailyCapacity,
                RatingAvg = r.RatingAvg,
                RatingCount = r.RatingCount,
                FeaturedUntil = r.FeaturedUntil,
                IsFeatured = r.FeaturedUntil > now,
                ApprovedAt = r.ApprovedAt
            }).ToList()
        });
    }

    // GET api/admin/offices/{id}
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Details(Guid id)
    {
        var office = await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id);
        if (office is null) return NotFound(new { message = "Office not found." });

        var owner = await _db.Users.AsNoTracking()
            .Where(u => u.Id == office.OwnerUserId)
            .Select(u => new { u.FullName, u.Email })
            .FirstOrDefaultAsync();

        var engineers = await _db.Engineers.AsNoTracking()
            .Where(e => e.OfficeId == office.Id)
            .OrderBy(e => e.User.FullName)
            .Select(e => new { e.Id, e.User.FullName, e.User.Email, e.Status, UserStatus = e.User.Status })
            .ToListAsync();

        var activity = await _db.AuditLogs.AsNoTracking()
            .Where(a => a.OfficeId == office.Id)
            .OrderByDescending(a => a.CreatedAt)
            .Take(20)
            .Select(a => new
            {
                a.Id,
                a.Action,
                a.OldValue,
                a.NewValue,
                a.CreatedAt,
                ActorEmail = _db.Users.Where(u => u.Id == a.ActorUserId).Select(u => u.Email).FirstOrDefault()
            })
            .ToListAsync();

        return Ok(new AdminOfficeDetailsDto
        {
            Id = office.Id,
            Name = office.Name,
            LicenseNo = office.LicenseNo,
            City = office.City,
            Phone = office.Phone,
            Description = office.Description,
            Status = office.Status.ToString(),
            OwnerName = owner?.FullName,
            OwnerEmail = owner?.Email,
            DailyCapacity = office.DailyCapacity,
            RatingAvg = office.RatingAvg,
            RatingCount = office.RatingCount,
            FeaturedUntil = office.FeaturedUntil,
            IsFeatured = office.FeaturedUntil > DateTime.UtcNow,
            Completeness = await _status.GetCompletenessAsync(office),
            Engineers = engineers.Select(e => new AdminOfficeEngineerDto
            {
                Id = e.Id,
                FullName = e.FullName,
                Email = e.Email,
                Status = e.Status.ToString(),
                UserStatus = e.UserStatus.ToString()
            }).ToList(),
            RecentActivity = activity.Select(a => new AdminAuditRowDto
            {
                Id = a.Id,
                Action = a.Action,
                OldValue = a.OldValue,
                NewValue = a.NewValue,
                ActorEmail = a.ActorEmail,
                CreatedAt = a.CreatedAt
            }).ToList()
        });
    }

    // POST api/admin/offices/{id}/suspend   { "reason": "..." }
    // Refused while the office has paid work (Paid / InProgress). Otherwise the office is suspended
    // and its unpaid bookings are cancelled in the same save; clients with an upcoming date get an email.
    [HttpPost("{id:guid}/suspend")]
    public async Task<IActionResult> Suspend(Guid id, SuspendOfficeRequest request)
    {
        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == id);
        if (office is null) return NotFound(new { message = "Office not found." });
        if (office.Status == OfficeStatus.Suspended)
            return Conflict(new { message = "This office is already suspended." });

        // 1) Paid work must be finished first: those clients paid and an engineer is assigned
        var paidDates = await _db.Bookings.AsNoTracking()
            .Where(b => b.OfficeId == office.Id && PaidWorkStatuses.Contains(b.Status))
            .OrderBy(b => b.ScheduledDate)
            .Select(b => b.ScheduledDate)
            .ToListAsync();
        if (paidDates.Count > 0)
            return Conflict(new
            {
                message = $"This office has {paidDates.Count} paid inspection(s), the next on {paidDates[0]:yyyy-MM-dd}. They must be completed first.",
                code = "OFFICE_HAS_ACTIVE_WORK",
                count = paidDates.Count,
                nextDate = paidDates[0]
            });

        var reason = request.Reason.Trim();
        var oldStatus = office.Status;
        office.Status = OfficeStatus.Suspended;

        // 2) Cancel the unpaid bookings (tracked: RowVersion protects against a payment at the same moment)
        var unpaid = await _db.Bookings
            .Include(b => b.Client)
            .Where(b => b.OfficeId == office.Id && UnpaidStatuses.Contains(b.Status))
            .ToListAsync();
        foreach (var booking in unpaid)
            BookingWorkflow.Move(_db, booking, BookingStatus.Cancelled, AdminId, "The office was suspended by the platform.");

        _db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            ActorUserId = AdminId,
            OfficeId = office.Id,
            Action = "OfficeSuspended",
            OldValue = oldStatus.ToString(),
            NewValue = reason,
            CreatedAt = DateTime.UtcNow
        });

        // One save: the office, the cancelled bookings and the log - all or nothing.
        // If a client pays one of these bookings right now, this throws and the handler returns 409.
        await _db.SaveChangesAsync();

        var emailSent = await NotifyOwnerAsync(office,
            "تم تعليق حساب مكتبكم على منصة تفقّد",
            $"مرحباً،\n\nتم تعليق مكتب \"{office.Name}\" على منصة تفقّد، ولن يظهر للعملاء حتى يتم رفع التعليق.\n\nالسبب: {reason}\n\nيمكنكم تسجيل الدخول للاطلاع على بياناتكم، وللاستفسار يرجى التواصل مع إدارة المنصة.\n\nفريق تفقّد");

        // 3) Tell the clients whose inspection day hasn't passed (expired ones were dead already)
        var today = JordanClock.Today;
        var clientEmailsSent = 0;
        foreach (var booking in unpaid.Where(b => b.ScheduledDate >= today))
        {
            try
            {
                await _email.SendAsync(booking.Client.Email, "إلغاء طلب فحص - تفقّد",
                    $"مرحباً {booking.Client.FullName}،\n\n" +
                    $"نعتذر، تم إلغاء طلب الفحص بتاريخ {booking.ScheduledDate:yyyy-MM-dd} لدى \"{office.Name}\" لأن المكتب لم يعد متاحاً على المنصة حالياً.\n" +
                    "لم يتم خصم أي مبلغ. يمكنك اختيار مكتب آخر من صفحة الشركات.\n\nفريق تفقّد");
                clientEmailsSent++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not email client about booking {BookingId} cancelled by suspension", booking.Id);
            }
        }

        return Ok(new
        {
            status = office.Status.ToString(),
            emailSent,
            cancelledBookings = unpaid.Count,
            clientEmailsSent
        });
    }

    // POST api/admin/offices/{id}/reactivate
    [HttpPost("{id:guid}/reactivate")]
    public async Task<IActionResult> Reactivate(Guid id)
    {
        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == id);
        if (office is null) return NotFound(new { message = "Office not found." });
        if (office.Status != OfficeStatus.Suspended)
            return Conflict(new { message = "This office is not suspended." });

        // Back to Incomplete first; the 6f rule then decides if it can go live
        office.Status = OfficeStatus.Incomplete;

        _db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            ActorUserId = AdminId,
            OfficeId = office.Id,
            Action = "OfficeReactivated",
            OldValue = OfficeStatus.Suspended.ToString(),
            NewValue = OfficeStatus.Incomplete.ToString(),
            CreatedAt = DateTime.UtcNow
        });

        await _db.SaveChangesAsync();
        await _status.RefreshAsync(office, AdminId);   // Incomplete → Active if engineers, prices, capacity and hours are there

        var live = office.Status == OfficeStatus.Active;
        var emailSent = await NotifyOwnerAsync(office,
            "تم رفع التعليق عن مكتبكم على منصة تفقّد",
            live
                ? $"مرحباً،\n\nتم رفع التعليق عن مكتب \"{office.Name}\"، وأصبح ظاهراً للعملاء من جديد.\n\nفريق تفقّد"
                : $"مرحباً،\n\nتم رفع التعليق عن مكتب \"{office.Name}\". لن يظهر المكتب للعملاء حتى تكتمل بياناته (المهندسون، الأسعار، السعة اليومية وساعات العمل). يمكنكم إكمالها من لوحة المكتب.\n\nفريق تفقّد");

        return Ok(new { status = office.Status.ToString(), emailSent });
    }

    // POST api/admin/offices/{id}/feature   { "until": "2027-01-31" }
    // The deal is made outside the platform; the admin enters the last featured day (Jordan calendar).
    // Only an Active office can be featured. Calling it again changes the end date.
    [HttpPost("{id:guid}/feature")]
    public async Task<IActionResult> Feature(Guid id, FeatureOfficeRequest request)
    {
        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == id);
        if (office is null) return NotFound(new { message = "Office not found." });
        if (office.Status != OfficeStatus.Active)
            return Conflict(new { message = "Only an active office can be featured.", code = "OFFICE_NOT_ACTIVE" });

        var until = request.Until!.Value;   // [Required] guarantees a value
        var today = JordanClock.Today;
        if (until < today)
            return BadRequest(new { message = "The end date can't be in the past.", code = "INVALID_UNTIL" });
        if (until > today.AddDays(MaxFeatureDays))
            return BadRequest(new
            {
                message = $"The end date can't be more than {MaxFeatureDays} days from today.",
                code = "INVALID_UNTIL"
            });

        var old = office.FeaturedUntil;
        // Featured through the whole last day (Jordan time): the cut-off is the start of the next day
        office.FeaturedUntil = JordanClock.StartOfDayUtc(until.AddDays(1));

        _db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            ActorUserId = AdminId,
            OfficeId = office.Id,
            Action = "OfficeFeatured",
            OldValue = old.HasValue ? AsUtcText(old.Value) : null,
            NewValue = AsUtcText(office.FeaturedUntil.Value),
            CreatedAt = DateTime.UtcNow
        });

        await _db.SaveChangesAsync();
        return Ok(new { featuredUntil = office.FeaturedUntil, isFeatured = true });
    }

    // POST api/admin/offices/{id}/unfeature
    [HttpPost("{id:guid}/unfeature")]
    public async Task<IActionResult> Unfeature(Guid id)
    {
        var office = await _db.Offices.FirstOrDefaultAsync(o => o.Id == id);
        if (office is null) return NotFound(new { message = "Office not found." });

        var old = office.FeaturedUntil;
        if (old is null || old <= DateTime.UtcNow)
            return Conflict(new { message = "This office is not featured.", code = "NOT_FEATURED" });

        office.FeaturedUntil = null;

        _db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            ActorUserId = AdminId,
            OfficeId = office.Id,
            Action = "OfficeUnfeatured",
            OldValue = AsUtcText(old.Value),
            NewValue = null,
            CreatedAt = DateTime.UtcNow
        });

        await _db.SaveChangesAsync();
        return Ok(new { featuredUntil = (DateTime?)null, isFeatured = false });
    }

    private async Task<bool> NotifyOwnerAsync(Office office, string subject, string body)
    {
        var email = await _db.Users.Where(u => u.Id == office.OwnerUserId).Select(u => u.Email).FirstOrDefaultAsync();
        if (string.IsNullOrEmpty(email)) return false;
        try
        {
            await _email.SendAsync(email, subject, body);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to email office owner {OfficeId}", office.Id);
            return false;
        }
    }
}