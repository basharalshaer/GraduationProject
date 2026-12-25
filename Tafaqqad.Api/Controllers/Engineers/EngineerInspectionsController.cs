using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Engineers;

[Route("api/engineer/inspections")]
public class EngineerInspectionsController : EngineerApiController
{
    private static readonly (string Key, BookingStatus[] Statuses)[] Tabs =
    {
        ("upcoming",    new[] { BookingStatus.Paid }),
        ("in-progress", new[] { BookingStatus.InProgress }),
        ("completed",   new[] { BookingStatus.Completed })
    };

    /// An engineer only sees confirmed (paid) work; unpaid bookings may still be cancelled.
    private static readonly BookingStatus[] VisibleStatuses =
        { BookingStatus.Paid, BookingStatus.InProgress, BookingStatus.Completed };

    private static string TabOf(BookingStatus status) =>
        Tabs.First(t => t.Statuses.Contains(status)).Key;

    private readonly IAppEmailSender _email;
    private readonly ILogger<EngineerInspectionsController> _logger;

    public EngineerInspectionsController(AppDbContext db, IAppEmailSender email,
        ILogger<EngineerInspectionsController> logger) : base(db)
    {
        _email = email;
        _logger = logger;
    }

    /// <summary>The logged-in engineer's confirmed inspections with counts per tab.</summary>
    /// <param name="tab">all (default), upcoming, in-progress or completed.</param>
    /// <param name="page">Page number, starting at 1.</param>
    /// <param name="pageSize">Items per page (1–50).</param>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? tab,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var me = await GetMyEngineerAsync();
        if (me is null) return EngineerInactive();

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

        var mine = Db.Bookings.AsNoTracking()
            .Where(b => b.EngineerId == me.Id && VisibleStatuses.Contains(b.Status));

        var byStatus = await mine
            .GroupBy(b => b.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync();

        var counts = new Dictionary<string, int> { ["all"] = byStatus.Sum(x => x.Count) };
        foreach (var (key, statuses) in Tabs)
            counts[key] = byStatus.Where(x => statuses.Contains(x.Status)).Sum(x => x.Count);

        var filtered = mine;
        if (tabKey != "all")
        {
            var statuses = selected.Statuses;
            filtered = mine.Where(b => statuses.Contains(b.Status));
        }

        // Work to do: nearest day first. Completed: newest first.
        filtered = tabKey == "completed"
            ? filtered.OrderByDescending(b => b.ScheduledDate)
            : filtered.OrderBy(b => b.ScheduledDate).ThenBy(b => b.TimeSlot == BookingTimeSlot.Afternoon).ThenBy(b => b.CreatedAt);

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
                ClientName = b.Client.FullName,
                ClientPhone = b.Client.Phone,
                PropertyType = b.Property.Type,
                b.Property.AreaM2,
                b.Property.Address,
                b.Property.Lat,
                b.Property.Lng,
                b.Property.LocationUrl,
                ReportStatus = b.Report != null ? (ReportStatus?)b.Report.Status : null
            })
            .ToListAsync();

        var today = JordanClock.Today;

        return Ok(new EngineerInspectionListResponse
        {
            Total = total,
            Page = page,
            PageSize = pageSize,
            Counts = counts,
            Items = rows.Select(r => new EngineerInspectionListItemDto
            {
                Id = r.Id,
                Status = r.Status.ToString(),
                Tab = TabOf(r.Status),
                ScheduledDate = r.ScheduledDate,
                TimeSlot = r.TimeSlot?.ToString(),
                IsToday = r.ScheduledDate == today,
                CanStart = r.Status == BookingStatus.Paid && r.ScheduledDate <= today,
                ClientName = r.ClientName,
                ClientPhone = r.ClientPhone,
                PropertyType = r.PropertyType.ToString(),
                AreaM2 = r.AreaM2,
                Address = r.Address,
                Lat = r.Lat,
                Lng = r.Lng,
                LocationUrl = r.LocationUrl,
                ReportStatus = r.ReportStatus?.ToString()
            }).ToList()
        });
    }

    /// <summary>One of the engineer's confirmed inspections. Anything else gives 404.</summary>
    /// <param name="id">The booking id.</param>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Details(Guid id)
    {
        var me = await GetMyEngineerAsync();
        if (me is null) return EngineerInactive();

        var b = await Db.Bookings.AsNoTracking()
            .Where(x => x.Id == id && x.EngineerId == me.Id && VisibleStatuses.Contains(x.Status))
            .Select(x => new
            {
                x.Id,
                x.Status,
                x.ScheduledDate,
                x.TimeSlot,
                OfficeName = x.Office.Name,
                Client = new { x.Client.FullName, x.Client.Phone },
                x.Property,
                Report = x.Report == null ? null : new { x.Report.Status, x.Report.ReportNo, x.Report.OverallScore }
            })
            .FirstOrDefaultAsync();

        if (b is null) return NotFound(new { message = "Inspection not found." });

        var today = JordanClock.Today;

        return Ok(new EngineerInspectionDetailsDto
        {
            Id = b.Id,
            Status = b.Status.ToString(),
            Tab = TabOf(b.Status),
            ScheduledDate = b.ScheduledDate,
            TimeSlot = b.TimeSlot?.ToString(),
            IsToday = b.ScheduledDate == today,
            CanStart = b.Status == BookingStatus.Paid && b.ScheduledDate <= today,
            OfficeName = b.OfficeName,
            Client = new OfficeOrderClientDto { FullName = b.Client.FullName, Phone = b.Client.Phone },
            Property = BookingPropertyDto.From(b.Property),
            Report = b.Report is null ? null : new EngineerInspectionReportSummaryDto
            {
                Status = b.Report.Status.ToString(),
                ReportNo = b.Report.ReportNo,
                OverallScore = b.Report.OverallScore
            }
        });
    }

    /// <summary>Starts the inspection on (or after) its scheduled day: Paid → InProgress.</summary>
    /// <remarks>Error codes: NOT_READY_TO_START, TOO_EARLY, ENGINEER_INACTIVE.</remarks>
    /// <param name="id">The booking id.</param>
    [HttpPost("{id:guid}/start")]
    public async Task<IActionResult> Start(Guid id)
    {
        var me = await GetMyEngineerAsync();
        if (me is null) return EngineerInactive();

        var booking = await Db.Bookings
            .Include(b => b.Client)
            .FirstOrDefaultAsync(b => b.Id == id && b.EngineerId == me.Id && VisibleStatuses.Contains(b.Status));
        if (booking is null) return NotFound(new { message = "Inspection not found." });

        if (booking.Status != BookingStatus.Paid)
            return Conflict(new
            {
                message = $"This inspection can't be started (it is {booking.Status}).",
                code = "NOT_READY_TO_START"
            });

        if (booking.ScheduledDate > JordanClock.Today)
            return Conflict(new
            {
                message = $"This inspection is scheduled for {booking.ScheduledDate:yyyy-MM-dd}.",
                code = "TOO_EARLY"
            });

        // The history points at the user (login), not the engineer record
        BookingWorkflow.Move(Db, booking, BookingStatus.InProgress, me.UserId);
        await Db.SaveChangesAsync();

        var emailSent = false;
        try
        {
            await _email.SendAsync(booking.Client.Email, "بدأ فحص العقار - تفقّد",
                $"مرحباً {booking.Client.FullName}،{Environment.NewLine}" +
                $"بدأ المهندس {me.User.FullName} فحص العقار اليوم. سيصلك التقرير عند اكتماله.");
            emailSent = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not email client that inspection {BookingId} started", booking.Id);
        }

        return Ok(new
        {
            id = booking.Id,
            status = booking.Status.ToString(),
            emailSent,
            message = "Inspection started. You can now write the report."
        });
    }
}