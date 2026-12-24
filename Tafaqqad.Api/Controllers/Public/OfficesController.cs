using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Public;

[ApiController]
[AllowAnonymous]
[Route("api/offices")]
public class OfficesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IFileStorage _files;

    public OfficesController(AppDbContext db, IFileStorage files)
    {
        _db = db;
        _files = files;
    }

    private static string? PublicLogoUrl(Guid officeId, string? storedPath) =>
        string.IsNullOrEmpty(storedPath) ? null : $"/api/offices/{officeId}/logo";

    /// <summary>Lists Active offices for clients, with filters, sorting and paging.</summary>
    /// <param name="city">Exact city name.</param>
    /// <param name="propertyType">Apartment, Villa, Commercial or Land. Only offices that price this type are returned.</param>
    /// <param name="maxPricePerM2">Maximum starting price per square metre (JOD).</param>
    /// <param name="minRating">Minimum average rating (0–5).</param>
    /// <param name="minReviews">Minimum number of reviews (0 or empty = no limit). Used by the "top rated" section so an office with one review does not lead it.</param>
    /// <param name="search">Part of the office name.</param>
    /// <param name="sort">rating (default), price (cheapest per m2 first), price_desc (most expensive first), reviews (most reviewed),
    /// engineers (biggest team), capacity (highest daily capacity), name (A to Z) or newest.</param>
    /// <param name="page">Page number, starting at 1.</param>
    /// <param name="pageSize">Items per page (1–50).</param>
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? city, [FromQuery] string? propertyType, [FromQuery] decimal? maxPricePerM2,
        [FromQuery] decimal? minRating, [FromQuery] string? search, [FromQuery] string? sort,
        [FromQuery] int? minReviews,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 12)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        PropertyType? type = null;
        if (!string.IsNullOrWhiteSpace(propertyType))
        {
            if (!Enum.TryParse<PropertyType>(propertyType, ignoreCase: true, out var t) || !Enum.IsDefined(t))
                return BadRequest(new { message = $"Unknown property type '{propertyType}'." });
            type = t;
        }

        var offices = _db.Offices.AsNoTracking().Where(o => o.Status == OfficeStatus.Active);

        if (!string.IsNullOrWhiteSpace(city)) offices = offices.Where(o => o.City == city.Trim());
        if (!string.IsNullOrWhiteSpace(search)) offices = offices.Where(o => o.Name.Contains(search.Trim()));
        if (minRating is not null) offices = offices.Where(o => o.RatingAvg >= minRating);
        if (minReviews is int minCount and > 0)   // B0: top-rated section needs a minimum number of reviews
            offices = offices.Where(o => o.RatingCount >= minCount);

        var rows = offices.Select(o => new
        {
            o.Id,
            o.Name,
            o.City,
            o.LogoUrl,
            o.RatingAvg,
            o.RatingCount,
            o.DailyCapacity,
            StartingPricePerM2 = _db.OfficePrices
                .Where(p => p.OfficeId == o.Id && (!type.HasValue || p.PropertyType == type.Value))
                .Min(p => (decimal?)p.PricePerM2),
            EngineerCount = _db.Engineers.Count(e => e.OfficeId == o.Id
                && e.Status == EngineerStatus.Active && e.User.Status == UserStatus.Active),
            ApprovedAt = _db.AuditLogs.Where(a => a.OfficeId == o.Id && a.Action == "OfficeActivated")
                .Max(a => (DateTime?)a.CreatedAt)
        });

        if (type.HasValue) rows = rows.Where(r => r.StartingPricePerM2 != null);
        if (maxPricePerM2 is not null) rows = rows.Where(r => r.StartingPricePerM2 != null && r.StartingPricePerM2 <= maxPricePerM2);

        rows = (sort ?? "rating").ToLowerInvariant() switch
        {
            "price" => rows.OrderBy(r => r.StartingPricePerM2 == null).ThenBy(r => r.StartingPricePerM2).ThenByDescending(r => r.RatingAvg),
            "price_desc" => rows.OrderBy(r => r.StartingPricePerM2 == null).ThenByDescending(r => r.StartingPricePerM2).ThenByDescending(r => r.RatingAvg),
            "reviews" => rows.OrderByDescending(r => r.RatingCount).ThenByDescending(r => r.RatingAvg).ThenBy(r => r.Name),
            "engineers" => rows.OrderByDescending(r => r.EngineerCount).ThenByDescending(r => r.RatingAvg).ThenBy(r => r.Name),
            "capacity" => rows.OrderByDescending(r => r.DailyCapacity).ThenByDescending(r => r.RatingAvg).ThenBy(r => r.Name),
            "name" => rows.OrderBy(r => r.Name),
            "newest" => rows.OrderByDescending(r => r.ApprovedAt),
            _ => rows.OrderByDescending(r => r.RatingAvg).ThenByDescending(r => r.RatingCount).ThenBy(r => r.Name)
        };

        var total = await rows.CountAsync();
        var items = await rows.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

        var cities = await _db.Offices.AsNoTracking()
            .Where(o => o.Status == OfficeStatus.Active)
            .Select(o => o.City).Distinct().OrderBy(c => c).ToListAsync();

        return Ok(new PublicOfficeListResponse
        {
            Total = total,
            Page = page,
            PageSize = pageSize,
            Cities = cities,
            Items = items.Select(r => new PublicOfficeListItemDto
            {
                Id = r.Id,
                Name = r.Name,
                City = r.City,
                LogoUrl = PublicLogoUrl(r.Id, r.LogoUrl),   // 7b: public URL, never the internal path
                RatingAvg = r.RatingAvg,
                RatingCount = r.RatingCount,
                EngineerCount = r.EngineerCount,
                DailyCapacity = r.DailyCapacity,
                StartingPricePerM2 = r.StartingPricePerM2
            }).ToList()
        });
    }

    /// <summary>Featured offices for the home page: Active offices whose paid featured period has not ended, in random order.</summary>
    /// <param name="count">How many offices to return (1-8, default 4).</param>
    [HttpGet("featured")]
    public async Task<IActionResult> Featured([FromQuery] int count = 4)
    {
        count = Math.Clamp(count, 1, 8);
        var now = DateTime.UtcNow;

        var rows = await _db.Offices.AsNoTracking()
            .Where(o => o.Status == OfficeStatus.Active && o.FeaturedUntil > now)
            .OrderBy(o => Guid.NewGuid())   // random order, so every featured office gets a fair share of views
            .Take(count)
            .Select(o => new
            {
                o.Id,
                o.Name,
                o.City,
                o.LogoUrl,
                o.RatingAvg,
                o.RatingCount,
                o.DailyCapacity,
                StartingPricePerM2 = _db.OfficePrices
                    .Where(p => p.OfficeId == o.Id)
                    .Min(p => (decimal?)p.PricePerM2),
                EngineerCount = _db.Engineers.Count(e => e.OfficeId == o.Id
                    && e.Status == EngineerStatus.Active && e.User.Status == UserStatus.Active)
            })
            .ToListAsync();

        return Ok(new
        {
            items = rows.Select(r => new PublicOfficeListItemDto
            {
                Id = r.Id,
                Name = r.Name,
                City = r.City,
                LogoUrl = PublicLogoUrl(r.Id, r.LogoUrl),
                RatingAvg = r.RatingAvg,
                RatingCount = r.RatingCount,
                EngineerCount = r.EngineerCount,
                DailyCapacity = r.DailyCapacity,
                StartingPricePerM2 = r.StartingPricePerM2
            }).ToList()
        });
    }

    /// <summary>Compares 2 to 4 Active offices side by side.</summary>
    /// <param name="ids">Office ids separated by commas. Unavailable offices are returned in missingIds.</param>
    [HttpGet("compare")]
    public async Task<IActionResult> Compare([FromQuery] string? ids)
    {
        if (string.IsNullOrWhiteSpace(ids))
            return BadRequest(new { message = "Send 2 to 4 office ids, separated by commas." });

        var requested = new List<Guid>();
        foreach (var part in ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Guid.TryParse(part, out var g))
                return BadRequest(new { message = $"'{part}' is not a valid office id." });
            if (!requested.Contains(g)) requested.Add(g);   // remove duplicates, keep order
        }

        if (requested.Count < 2 || requested.Count > 4)
            return BadRequest(new { message = "You can compare 2 to 4 different offices." });

        var offices = await _db.Offices.AsNoTracking()
            .Include(o => o.Prices)
            .Include(o => o.WorkingHours)
            .AsSplitQuery()
            .Where(o => requested.Contains(o.Id) && o.Status == OfficeStatus.Active)
            .ToListAsync();

        var foundIds = offices.Select(o => o.Id).ToList();

        var engineerCounts = await _db.Engineers
            .Where(e => foundIds.Contains(e.OfficeId)
                && e.Status == EngineerStatus.Active && e.User.Status == UserStatus.Active)
            .GroupBy(e => e.OfficeId)
            .Select(g => new { OfficeId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.OfficeId, x => x.Count);

        var memberSince = await _db.AuditLogs
            .Where(a => a.OfficeId != null && foundIds.Contains(a.OfficeId.Value) && a.Action == "OfficeActivated")
            .GroupBy(a => a.OfficeId!.Value)
            .Select(g => new { OfficeId = g.Key, At = g.Max(a => a.CreatedAt) })
            .ToDictionaryAsync(x => x.OfficeId, x => x.At);

        var propertyTypes = offices
            .SelectMany(o => o.Prices.Select(p => p.PropertyType))
            .Distinct()
            .OrderBy(t => t)
            .Select(t => t.ToString())
            .ToList();

        var byId = offices.ToDictionary(o => o.Id);

        return Ok(new CompareOfficesResponse
        {
            PropertyTypes = propertyTypes,
            MissingIds = requested.Where(id => !byId.ContainsKey(id)).ToList(),
            Offices = requested.Where(byId.ContainsKey).Select(id =>
            {
                var o = byId[id];
                return new CompareOfficeDto
                {
                    Id = o.Id,
                    Name = o.Name,
                    City = o.City,
                    LogoUrl = PublicLogoUrl(o.Id, o.LogoUrl),
                    RatingAvg = o.RatingAvg,
                    RatingCount = o.RatingCount,
                    EngineerCount = engineerCounts.GetValueOrDefault(o.Id),
                    DailyCapacity = o.DailyCapacity,
                    OpenDays = o.WorkingHours.Count(h => !h.IsClosed),
                    StartingPricePerM2 = o.Prices.Count == 0 ? null : o.Prices.Min(p => p.PricePerM2),
                    MemberSince = memberSince.TryGetValue(o.Id, out var at) ? at : null,
                    PricePerM2ByType = o.Prices.ToDictionary(p => p.PropertyType.ToString(), p => p.PricePerM2)
                };
            }).ToList()
        });
    }

    /// <summary>Full public details of an Active office. Returns 404 for offices that aren't Active.</summary>
    /// <param name="id">The office id.</param>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Details(Guid id)
    {
        var office = await _db.Offices.AsNoTracking()
            .Include(o => o.Prices)
            .Include(o => o.WorkingHours)
            .AsSplitQuery()
            .FirstOrDefaultAsync(o => o.Id == id && o.Status == OfficeStatus.Active);

        // Incomplete, Suspended or unknown: all look the same from outside
        if (office is null) return NotFound(new { message = "Office not found." });

        var engineerCount = await _db.Engineers.CountAsync(e => e.OfficeId == office.Id
            && e.Status == EngineerStatus.Active && e.User.Status == UserStatus.Active);

        var memberSince = await _db.AuditLogs
            .Where(a => a.OfficeId == office.Id && a.Action == "OfficeActivated")
            .MaxAsync(a => (DateTime?)a.CreatedAt);

        return Ok(new PublicOfficeDetailsDto
        {
            Id = office.Id,
            Name = office.Name,
            City = office.City,
            Description = office.Description,
            LogoUrl = PublicLogoUrl(office.Id, office.LogoUrl),
            RatingAvg = office.RatingAvg,
            RatingCount = office.RatingCount,
            EngineerCount = engineerCount,
            DailyCapacity = office.DailyCapacity,
            StartingPricePerM2 = office.Prices.Count == 0 ? null : office.Prices.Min(p => p.PricePerM2),
            MemberSince = memberSince,
            Prices = office.Prices
                .OrderBy(p => p.PropertyType)
                .Select(p => new PublicOfficePriceDto
                {
                    Id = p.Id,
                    PropertyType = p.PropertyType.ToString(),
                    PricePerM2 = p.PricePerM2
                }).ToList(),
            // Week starts on Saturday (Saturday=0 ... Friday=6)
            WorkingHours = office.WorkingHours
                .OrderBy(h => ((int)h.Weekday + 1) % 7)
                .Select(h => new PublicWorkingHourDto
                {
                    Weekday = h.Weekday.ToString(),
                    IsClosed = h.IsClosed,
                    OpenTime = h.IsClosed ? null : h.OpenTime?.ToString("HH:mm"),
                    CloseTime = h.IsClosed ? null : h.CloseTime?.ToString("HH:mm")
                }).ToList()
        });
    }

    /// <summary>The office logo image (PNG or JPG). Returns 404 if there's no logo or the office isn't Active.</summary>
    /// <param name="id">The office id.</param>
    [HttpGet("{id:guid}/logo")]
    public async Task<IActionResult> Logo(Guid id)
    {
        var stored = await _db.Offices.AsNoTracking()
            .Where(o => o.Id == id && o.Status == OfficeStatus.Active)
            .Select(o => o.LogoUrl)
            .FirstOrDefaultAsync();
        if (string.IsNullOrEmpty(stored)) return NotFound();

        string? fullPath;
        try { fullPath = _files.ResolvePath(stored); }   // refuses anything outside Uploads/
        catch { return NotFound(); }
        if (string.IsNullOrEmpty(fullPath) || !System.IO.File.Exists(fullPath)) return NotFound();

        var contentType = DetectImageType(fullPath);      // real header, not the extension
        if (contentType is null) return NotFound();

        Response.Headers.CacheControl = "public, max-age=3600";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return PhysicalFile(fullPath, contentType);
    }

    private static string? DetectImageType(string path)
    {
        var header = new byte[4];
        using var stream = System.IO.File.OpenRead(path);
        if (stream.Read(header, 0, 4) < 4) return null;

        if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47) return "image/png";
        if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF) return "image/jpeg";
        return null;
    }
}