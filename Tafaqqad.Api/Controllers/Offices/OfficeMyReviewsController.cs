using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;

namespace Tafaqqad.Api.Controllers.Offices;

[Route("api/office/reviews")]
public class OfficeMyReviewsController : OfficeApiController
{
    public OfficeMyReviewsController(AppDbContext db) : base(db) { }

    /// <summary>The reviews clients wrote about the logged-in office, newest first.</summary>
    /// <remarks>
    /// The office sees exactly what the public sees: no booking id and no client id, so a client who
    /// chose to stay anonymous can't be traced. To report an abusive comment, send the review id to the admin.
    /// </remarks>
    /// <param name="page">Page number, starting at 1.</param>
    /// <param name="pageSize">Items per page (1–50).</param>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        var office = await GetMyOfficeAsync(track: false);       // the office comes from the token
        if (office is null) return NotFound(new { message = "No office is linked to this account." });

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        var reviews = Db.Reviews.AsNoTracking().Where(r => r.OfficeId == office.Id);

        var total = await reviews.CountAsync();

        var items = await reviews
            .OrderByDescending(r => r.CreatedAt)
            .ThenBy(r => r.Id)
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