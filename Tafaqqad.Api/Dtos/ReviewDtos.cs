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