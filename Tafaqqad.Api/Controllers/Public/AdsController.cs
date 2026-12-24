using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Public;

/// AD4: the ads on the client's report page. Public on purpose: the backend never knows which report is being
/// read or who reads it, it only gets the report sections the page asks about.
[ApiController]
[AllowAnonymous]
[Route("api/ads")]
public class AdsController : ControllerBase
{
    private const int MaxSectionsAsked = 5;         // a report has five sections
    private const int MaxSectionsWithAds = 3;       // the page shows ads under at most three sections
    private const int MaxAdsPerSection = 3;         // the client switches between them by hand

    private readonly AppDbContext _db;
    private readonly IFileStorage _files;

    public AdsController(AppDbContext db, IFileStorage files)
    {
        _db = db;
        _files = files;
    }

    // GET api/ads?sectionTypeIds=...&sectionTypeIds=...
    // The page sends only the sections whose rating needs work, in the order it will show them.
    // Answer: up to three ads per section (a random pick in a random order, so every company gets its turn),
    // never the same ad under two sections, and ads under at most three sections. Flat list, grouped by sectionTypeId.
    [HttpGet]
    public async Task<IActionResult> ForSections([FromQuery] Guid[]? sectionTypeIds)
    {
        Response.Headers.CacheControl = "no-store";      // the pick is random, so it must not be cached

        var wanted = (sectionTypeIds ?? Array.Empty<Guid>()).Distinct().Take(MaxSectionsAsked).ToList();
        if (wanted.Count == 0) return Ok(new List<PublicAdDto>());

        var now = DateTime.UtcNow;
        var rows = await _db.MaintenanceAdSections.AsNoTracking()
            .Where(s => wanted.Contains(s.SectionTypeId)
                        && s.Ad.DeactivatedAt == null && s.Ad.StartsAt <= now && s.Ad.EndsAt > now)
            .Select(s => new
            {
                s.SectionTypeId,
                s.AdId,
                s.Ad.CompanyName,
                s.Ad.Description,
                s.Ad.Phone,
                s.Ad.WebsiteUrl
            })
            .ToListAsync();

        var used = new HashSet<Guid>();
        var result = new List<PublicAdDto>();
        var sectionsWithAds = 0;
        foreach (var sectionId in wanted)
        {
            if (sectionsWithAds >= MaxSectionsWithAds) break;

            var picks = rows
                .Where(r => r.SectionTypeId == sectionId && !used.Contains(r.AdId))
                .OrderBy(_ => Random.Shared.Next())
                .Take(MaxAdsPerSection)
                .ToList();
            if (picks.Count == 0) continue;

            sectionsWithAds++;
            foreach (var pick in picks)
            {
                used.Add(pick.AdId);
                result.Add(new PublicAdDto
                {
                    SectionTypeId = sectionId,
                    AdId = pick.AdId,
                    CompanyName = pick.CompanyName,
                    Description = pick.Description,
                    Phone = pick.Phone,
                    WebsiteUrl = pick.WebsiteUrl,
                    ImageUrl = $"/api/ads/{pick.AdId}/image"
                });
            }
        }

        return Ok(result);
    }

    // GET api/ads/{id}/image   (only while the ad is running: Uploads/ stays private)
    [HttpGet("{id:guid}/image")]
    public async Task<IActionResult> Image(Guid id)
    {
        var now = DateTime.UtcNow;
        var imagePath = await _db.MaintenanceAds.AsNoTracking()
            .Where(a => a.Id == id && a.DeactivatedAt == null && a.StartsAt <= now && a.EndsAt > now)
            .Select(a => a.ImagePath)
            .FirstOrDefaultAsync();
        if (imagePath is null) return NotFound(new { message = "Ad not found.", code = "AD_NOT_ACTIVE" });

        var path = _files.ResolvePath(imagePath);
        if (path is null) return NotFound(new { message = "The image is missing on the server.", code = "IMAGE_MISSING" });

        var contentType = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => "application/octet-stream"
        };

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers.CacheControl = "public, max-age=300";
        return PhysicalFile(path, contentType);
    }

    // POST api/ads/{id}/click
    // Counts one click on a running ad. Nothing about the visitor is stored, and clicks are counted
    // per IP at most 20 a minute, so the number is a good estimate, not an exact one.
    [HttpPost("{id:guid}/click")]
    [EnableRateLimiting("ad-click")]
    public async Task<IActionResult> Click(Guid id)
    {
        var now = DateTime.UtcNow;
        var running = await _db.MaintenanceAds.AsNoTracking()
            .AnyAsync(a => a.Id == id && a.DeactivatedAt == null && a.StartsAt <= now && a.EndsAt > now);
        if (!running) return NotFound(new { message = "Ad not found.", code = "AD_NOT_ACTIVE" });

        _db.AdClicks.Add(new AdClick { Id = Guid.NewGuid(), AdId = id, CreatedAt = now });
        await _db.SaveChangesAsync();
        return NoContent();
    }
}