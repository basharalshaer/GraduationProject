using System.ComponentModel.DataAnnotations;

namespace Tafaqqad.Api.Dtos;

public class CreateReviewRequest
{
    /// 1 to 5 stars. A missing value counts as 0 and is refused.
    [Range(1, 5)]
    public int Rating { get; set; }

    [StringLength(1000)]
    public string? Comment { get; set; }

    /// How the name shows in the public list: FirstName (default), FullName or Anonymous.
    [StringLength(30)]
    public string? NameDisplay { get; set; }
}

public class ReviewDto
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public int Rating { get; set; }
    public string? Comment { get; set; }
    public string? ReviewerName { get; set; }   // null = the client chose to stay anonymous
    public DateTime CreatedAt { get; set; }
}

/// What the public sees of a review. No booking id and no client id on purpose.
public class PublicReviewDto
{
    public Guid Id { get; set; }
    public int Rating { get; set; }
    public string? Comment { get; set; }
    public string? ReviewerName { get; set; }   // null = anonymous
    public DateTime CreatedAt { get; set; }
}

public class PublicReviewListResponse : PagedResult<PublicReviewDto>
{
    public decimal RatingAvg { get; set; }
    public int RatingCount { get; set; }
}