using System.ComponentModel.DataAnnotations;

namespace Tafaqqad.Api.Dtos;

public class HideReviewCommentRequest
{
    /// Why the comment is hidden. It is saved in the audit log and sent to the client and the office.
    [Required, StringLength(500, MinimumLength = 5)]
    public string Reason { get; set; } = string.Empty;
}