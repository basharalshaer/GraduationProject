using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Enums;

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

    private static string TabOf(BookingStatus status) =>
        Tabs.First(t => t.Statuses.Contains(status)).Key;

    public OfficeOrdersController(AppDbContext db) : base(db) { }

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

        // Active work: nearest day first. History (completed, closed, all): newest first.
        var nearestFirst = tabKey is "new" or "awaiting-client" or "upcoming" or "in-progress";
        filtered = nearestFirst
            ? filtered.OrderBy(b => b.ScheduledDate).ThenBy(b => b.CreatedAt)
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
                Tab = TabOf(r.Status),
                NeedsDecision = DecisionStatuses.Contains(r.Status),
                ScheduledDate = r.ScheduledDate,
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
                x.CreatedAt,
                x.InitialPrice,
                x.FinalPrice,
                x.PriceReason,
                x.RejectionReason,
                Client = new { x.Client.FullName, x.Client.Phone },
                x.Property,
                Engineer = x.Engineer == null ? null : new
                {
                    x.Engineer.Id,
                    x.Engineer.User.FullName,
                    x.Engineer.Specialty,
                    x.Engineer.YearsExperience
                },
                Payment = x.Payment == null ? null : new { x.Payment.Status, x.Payment.Amount, x.Payment.PaidAt },
                Report = x.Report == null ? null : new
                {
                    x.Report.ReportNo,
                    x.Report.Status,
                    x.Report.OverallScore,
                    x.Report.IssuedAt
                },
                History = x.StatusHistory
                    .OrderBy(h => h.ChangedAt)
                    .Select(h => new { h.FromStatus, h.ToStatus, Role = h.ChangedByUser.Role, h.ChangedAt, h.Note })
                    .ToList()
            })
            .FirstOrDefaultAsync();

        if (b is null) return NotFound(new { message = "Booking not found." });

        return Ok(new OfficeOrderDetailsDto
        {
            Id = b.Id,
            Status = b.Status.ToString(),
            Tab = TabOf(b.Status),
            NeedsDecision = DecisionStatuses.Contains(b.Status),
            ScheduledDate = b.ScheduledDate,
            CreatedAt = b.CreatedAt,
            InitialPrice = b.InitialPrice,
            FinalPrice = b.FinalPrice,
            PriceReason = b.PriceReason,
            RejectionReason = b.RejectionReason,
            Client = new OfficeOrderClientDto { FullName = b.Client.FullName, Phone = b.Client.Phone },
            Property = BookingPropertyDto.From(b.Property),
            Engineer = b.Engineer is null ? null : new OfficeOrderEngineerDto
            {
                Id = b.Engineer.Id,
                FullName = b.Engineer.FullName,
                Specialty = b.Engineer.Specialty,
                YearsExperience = b.Engineer.YearsExperience
            },
            Payment = b.Payment is null ? null : new BookingPaymentDto
            {
                Status = b.Payment.Status.ToString(),
                Amount = b.Payment.Amount,
                PaidAt = b.Payment.PaidAt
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
                ChangedBy = h.Role.ToString(),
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
        var items = await Db.Engineers.AsNoTracking()
            .Where(e => e.OfficeId == office.Id
                && e.Status == EngineerStatus.Active && e.User.Status == UserStatus.Active)
            .Select(e => new AvailableEngineerDto
            {
                Id = e.Id,
                FullName = e.User.FullName,
                Specialty = e.Specialty,
                YearsExperience = e.YearsExperience,
                // Busy = another live booking on the same day (this booking itself doesn't count)
                IsAvailable = !Db.Bookings.Any(o => o.EngineerId == e.Id && o.ScheduledDate == day
                    && o.Id != booking.Id
                    && o.Status != BookingStatus.Rejected && o.Status != BookingStatus.Cancelled)
            })
            .OrderByDescending(e => e.IsAvailable)
            .ThenByDescending(e => e.YearsExperience)
            .ThenBy(e => e.FullName)
            .ToListAsync();

        return Ok(new AvailableEngineersResponse { Date = day, Items = items });
    }
}