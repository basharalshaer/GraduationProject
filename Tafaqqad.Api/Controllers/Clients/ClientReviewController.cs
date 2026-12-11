using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Controllers.Clients;

[Route("api/client/bookings/{bookingId:guid}/review")]
public class ClientReviewController : ClientApiController
{
    private const int LockTimeoutMs = 10_000;

    public ClientReviewController(AppDbContext db) : base(db) { }

    /// <summary>The client reviews the office after the inspection is completed. One review per booking, final.</summary>
    /// <remarks>
    /// Error codes: NOT_COMPLETED, ALREADY_REVIEWED, INVALID_NAME_DISPLAY, REVIEW_BUSY.
    /// A booking that isn't the client's looks like one that doesn't exist (404).
    /// </remarks>
    /// <param name="bookingId">The booking id.</param>
    /// <param name="req">rating 1 to 5, an optional comment (up to 1000 characters) and how the name shows.</param>
    [HttpPost]
    public async Task<IActionResult> Create(Guid bookingId, CreateReviewRequest req)
    {
        var clientId = CurrentUserId;
        if (clientId is null) return Unauthorized();

        // How the name will show. Default: the first name only.
        var nameDisplay = ReviewNameDisplay.FirstName;
        if (!string.IsNullOrWhiteSpace(req.NameDisplay))
        {
            if (!Enum.TryParse<ReviewNameDisplay>(req.NameDisplay.Trim(), ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
                return BadRequest(new
                {
                    message = $"Unknown name display '{req.NameDisplay}'. Use FirstName, FullName or Anonymous.",
                    code = "INVALID_NAME_DISPLAY"
                });
            nameDisplay = parsed;
        }

        // Only my own booking (the owner check is inside the query)
        var booking = await Db.Bookings.AsNoTracking()
            .Where(b => b.Id == bookingId && b.ClientId == clientId)
            .Select(b => new
            {
                b.OfficeId,
                b.Status,
                ClientName = b.Client.FullName,
                HasReview = b.Review != null
            })
            .FirstOrDefaultAsync();
        if (booking is null) return NotFound(new { message = "Booking not found." });

        if (booking.Status != BookingStatus.Completed)
            return Conflict(new
            {
                message = $"You can review the office after the inspection is completed (it is {booking.Status}).",
                code = "NOT_COMPLETED"
            });
        if (booking.HasReview)
            return Conflict(new { message = "You already reviewed this booking.", code = "ALREADY_REVIEWED" });

        var review = new Review
        {
            Id = Guid.NewGuid(),
            BookingId = bookingId,
            ClientId = clientId.Value,
            OfficeId = booking.OfficeId,
            Rating = req.Rating,
            Comment = string.IsNullOrWhiteSpace(req.Comment) ? null : req.Comment.Trim(),
            ReviewerName = ReviewerNameFor(nameDisplay, booking.ClientName),
            CreatedAt = DateTime.UtcNow
        };

        await using var tx = await Db.Database.BeginTransactionAsync();
        try
        {
            // One reviewer at a time per office, so the stored average can't miss a review
            if (!await SqlLocks.TryAcquireAsync(Db, $"office-rating:{booking.OfficeId}", LockTimeoutMs))
                return Conflict(new { message = "Too many reviews at the same moment. Try again.", code = "REVIEW_BUSY" });

            Db.Reviews.Add(review);                       // explicit Add = INSERT
            await Db.SaveChangesAsync();

            // The office's stored numbers are always worked out from the reviews themselves
            var count = await Db.Reviews.CountAsync(r => r.OfficeId == booking.OfficeId);
            var average = await Db.Reviews.Where(r => r.OfficeId == booking.OfficeId)
                .AverageAsync(r => r.Rating);
            await Db.Offices.Where(o => o.Id == booking.OfficeId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.RatingCount, count)
                    .SetProperty(o => o.RatingAvg, Math.Round((decimal)average, 2)));

            await tx.CommitAsync();
        }
        catch (DbUpdateException)
        {
            // The unique index on BookingId: the same review was sent twice at the same moment
            await tx.RollbackAsync();
            Db.ChangeTracker.Clear();
            if (await Db.Reviews.AsNoTracking().AnyAsync(r => r.BookingId == bookingId))
                return Conflict(new { message = "You already reviewed this booking.", code = "ALREADY_REVIEWED" });
            throw;
        }

        return StatusCode(StatusCodes.Status201Created, new ReviewDto
        {
            Id = review.Id,
            BookingId = review.BookingId,
            Rating = review.Rating,
            Comment = review.Comment,
            ReviewerName = review.ReviewerName,
            CreatedAt = review.CreatedAt
        });
    }

    /// The name that will be shown with the review. Null = anonymous.
    private static string? ReviewerNameFor(ReviewNameDisplay mode, string fullName)
    {
        var name = fullName.Trim();
        return mode switch
        {
            ReviewNameDisplay.Anonymous => null,
            ReviewNameDisplay.FullName => name,
            _ => name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name
        };
    }
}