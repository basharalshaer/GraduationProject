using System.ComponentModel.DataAnnotations;

namespace Tafaqqad.Api.Dtos;

public class HideReviewCommentRequest
{
    /// Why the comment is hidden. It is saved in the audit log and sent to the client and the office.
    [Required, StringLength(500, MinimumLength = 5)]
    public string Reason { get; set; } = string.Empty;
}

public class AdminReviewListItemDto
{
    public Guid Id { get; set; }                  // what the office sends to the admin
    public Guid BookingId { get; set; }
    public Guid OfficeId { get; set; }
    public string OfficeName { get; set; } = string.Empty;
    public string ClientEmail { get; set; } = string.Empty;   // the admin sees who wrote it, the public doesn't
    public int Rating { get; set; }
    public string? Comment { get; set; }          // null = no comment, or hidden
    public string? ReviewerName { get; set; }     // what the public sees
    public DateTime CreatedAt { get; set; }
}