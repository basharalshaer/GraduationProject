using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Admin;

/// AD3: the admin manages the approved ads (list, change the end day, stop).
[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/admin/ads")]
public class AdminAdsController : ControllerBase
{
    private readonly AppDbContext _db;

    public AdminAdsController(AppDbContext db) => _db = db;

    private Guid AdminId =>
        Guid.Parse(User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // GET api/admin/ads/section-types   (for the "where should the ad show" checkboxes)
    [HttpGet("section-types")]
    public async Task<IActionResult> SectionTypes()
    {
        var items = await _db.SectionTypes.AsNoTracking()
            .Where(t => !t.ForLand)                  // L2: there is nothing to maintain on empty land
            .OrderBy(t => t.SortOrder)
            .Select(t => new AdSectionDto { Id = t.Id, Name = t.NameAr })
            .ToListAsync();
        return Ok(items);
    }

    // GET api/admin/ads?state=Active&search=...&page=1&pageSize=20
    // state: Active (running now), Expired (the last day passed), Deactivated (stopped by hand)
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? state, [FromQuery] string? search,
                                          [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var now = DateTime.UtcNow;
        var since = now.AddDays(-30);

        var all = _db.MaintenanceAds.AsNoTracking();
        // A stopped ad counts as Deactivated even if its last day has also passed
        var active = all.Where(a => a.DeactivatedAt == null && a.StartsAt <= now && a.EndsAt > now);
        var expired = all.Where(a => a.DeactivatedAt == null && a.EndsAt <= now);
        var deactivated = all.Where(a => a.DeactivatedAt != null);

        var q = all;
        if (!string.IsNullOrWhiteSpace(state))
        {
            switch (state.Trim().ToLowerInvariant())
            {
                case "active": q = active; break;
                case "expired": q = expired; break;
                case "deactivated": q = deactivated; break;
                default:
                    return BadRequest(new { message = "Unknown state. Use Active, Expired or Deactivated.", code = "INVALID_STATE" });
            }
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(a => a.CompanyName.Contains(s) || a.AdRequest.ReferenceNo.Contains(s));
        }

        var total = await q.CountAsync();

        var ordered = string.Equals(state?.Trim(), "active", StringComparison.OrdinalIgnoreCase)
            ? q.OrderBy(a => a.EndsAt)                    // the ones ending soonest first
            : q.OrderByDescending(a => a.CreatedAt);

        var rows = await ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(a => new AdminAdListItem
            {
                Id = a.Id,
                AdRequestId = a.AdRequestId,
                ReferenceNo = a.AdRequest.ReferenceNo,
                CompanyName = a.CompanyName,
                Description = a.Description,
                Phone = a.Phone,
                WebsiteUrl = a.WebsiteUrl,
                StartsAt = a.StartsAt,
                EndsAt = a.EndsAt,
                DeactivatedAt = a.DeactivatedAt,
                Clicks = a.Clicks.Count(),
                ClicksLast30Days = a.Clicks.Count(c => c.CreatedAt > since),
                Sections = a.Sections
                    .OrderBy(s => s.SectionType.SortOrder)
                    .Select(s => new AdSectionDto { Id = s.SectionTypeId, Name = s.SectionType.NameAr })
                    .ToList()
            })
            .ToListAsync();

        foreach (var row in rows)
            row.State = row.DeactivatedAt != null ? "Deactivated" : row.EndsAt <= now ? "Expired" : "Active";

        // Tab numbers ignore the filters
        var counts = new Dictionary<string, int>
        {
            ["Active"] = await active.CountAsync(),
            ["Expired"] = await expired.CountAsync(),
            ["Deactivated"] = await deactivated.CountAsync()
        };

        return Ok(new AdminAdListResponse { Total = total, Page = page, PageSize = pageSize, Counts = counts, Items = rows });
    }

    // POST api/admin/ads/{id}/duration   { "until": "2027-01-31" }
    // Renewal = a new last day. It also puts an expired or stopped ad back on air.
    [HttpPost("{id:guid}/duration")]
    public async Task<IActionResult> ChangeDuration(Guid id, ChangeAdDurationBody body)
    {
        var until = body.Until!.Value;   // [Required] guarantees a value
        if (!AdSchedule.IsValidLastDay(until))
            return BadRequest(new
            {
                message = $"The last day must be today or later, and at most {AdSchedule.MaxDays} days from today.",
                code = "INVALID_UNTIL"
            });

        var ad = await _db.MaintenanceAds.Include(a => a.AdRequest).FirstOrDefaultAsync(a => a.Id == id);
        if (ad is null) return NotFound(new { message = "Ad not found.", code = "NOT_FOUND" });

        var oldText = AdSchedule.AsUtcText(ad.EndsAt) + (ad.DeactivatedAt != null ? " (stopped)" : "");
        ad.EndsAt = AdSchedule.CutOffUtc(until);
        ad.DeactivatedAt = null;

        _db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            ActorUserId = AdminId,
            Action = "AdDurationChanged",
            OldValue = oldText,
            NewValue = $"{ad.AdRequest.ReferenceNo}: {AdSchedule.AsUtcText(ad.EndsAt)}",
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        return Ok(new { endsAt = ad.EndsAt, state = "Active" });
    }

    // POST api/admin/ads/{id}/deactivate
    [HttpPost("{id:guid}/deactivate")]
    public async Task<IActionResult> Deactivate(Guid id)
    {
        var ad = await _db.MaintenanceAds.AsNoTracking()
            .Where(a => a.Id == id)
            .Select(a => new { a.EndsAt, a.AdRequest.ReferenceNo })
            .FirstOrDefaultAsync();
        if (ad is null) return NotFound(new { message = "Ad not found.", code = "NOT_FOUND" });

        var now = DateTime.UtcNow;
        DateTime? stoppedAt = now;

        await using var tx = await _db.Database.BeginTransactionAsync();

        // Only an ad that is still running: two admins at the same moment can't both succeed
        var changed = await _db.MaintenanceAds
            .Where(a => a.Id == id && a.DeactivatedAt == null && a.EndsAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.DeactivatedAt, stoppedAt));
        if (changed == 0)
            return Conflict(new { message = "This ad is not running (it already ended or was stopped).", code = "NOT_ACTIVE" });

        _db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            ActorUserId = AdminId,
            Action = "AdDeactivated",
            OldValue = AdSchedule.AsUtcText(ad.EndsAt),
            NewValue = ad.ReferenceNo,
            CreatedAt = now
        });
        await _db.SaveChangesAsync();
        await tx.CommitAsync();

        return Ok(new { deactivatedAt = now, state = "Deactivated" });
    }
}