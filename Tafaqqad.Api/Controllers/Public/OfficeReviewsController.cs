using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Controllers.Public;

[ApiController]
[AllowAnonymous]
[Route("api/offices/{officeId:guid}/reviews")]
public class OfficeReviewsController : ControllerBase
{
    private readonly AppDbContext _db;

    public OfficeReviewsController(AppDbContext db)
    {
        _db = db;
    }

    /// <summary>The reviews of an Active office, newest first. Returns 404 for offices that aren't Active.</summary>
    /// <param name="officeId">The office id.</param>
    /// <param name="page">Page number, starting at 1.</param>
    /// <param name="pageSize">Items per page (1–50).</param>
    [HttpGet]
    public async Task<IActionResult> List(Guid officeId, [FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        // Same rule as the rest of the public API: only Active offices exist for the public
        var office = await _db.Offices.AsNoTracking()
            .Where(o => o.Id == officeId && o.Status == OfficeStatus.Active)
            .Select(o => new { o.RatingAvg, o.RatingCount })
            .FirstOrDefaultAsync();
        if (office is null) return NotFound(new { message = "Office not found." });

        var reviews = _db.Reviews.AsNoTracking().Where(r => r.OfficeId == officeId);

        var total = await reviews.CountAsync();

        // Reads only the stored ReviewerName: the Users table is never touched here
        var items = await reviews
            .OrderByDescending(r => r.CreatedAt)
            .ThenBy(r => r.Id)                               // stable order when two share a time
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new PublicReviewDto
            {
                Id = r.Id,
                Rating = r.Rating,
                Comment = r.Comment,
                ReviewerName = r.ReviewerName,
                CreatedAt = r.CreatedAt
            })
            .ToListAsync();

        return Ok(new PublicReviewListResponse
        {
            Total = total,
            Page = page,
            PageSize = pageSize,
            Items = items,
            RatingAvg = office.RatingAvg,
            RatingCount = office.RatingCount
        });
    }
}