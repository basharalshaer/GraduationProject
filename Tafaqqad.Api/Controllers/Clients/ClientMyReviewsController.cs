using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;

namespace Tafaqqad.Api.Controllers.Clients;

/// Every rating the client has given (shown on the profile page).
[Route("api/client/reviews")]
public class ClientMyReviewsController : ClientApiController
{
    public ClientMyReviewsController(AppDbContext db) : base(db) { }

    /// <summary>My reviews, newest first, with the office name.</summary>
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var userId = CurrentUserId;
        if (userId is null) return Unauthorized();

        var items = await Db.Reviews.AsNoTracking()
            .Where(r => r.ClientId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new MyReviewDto
            {
                Id = r.Id,
                BookingId = r.BookingId,
                OfficeId = r.OfficeId,
                OfficeName = r.Office.Name,
                Rating = r.Rating,
                Comment = r.Comment,
                CreatedAt = r.CreatedAt
            })
            .ToListAsync();
        return Ok(items);
    }
}
