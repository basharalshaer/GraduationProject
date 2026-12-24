using System.ComponentModel.DataAnnotations;

namespace Tafaqqad.Api.Dtos;

/// AD2: the public form of a maintenance company that wants to advertise (no account).
/// A phone number or a website link is needed; the controller checks that at least one is sent.
public class SubmitAdRequestForm
{
    [Required, MaxLength(200)] public string CompanyName { get; set; } = string.Empty;
    [Required, MaxLength(150)] public string ContactName { get; set; } = string.Empty;
    [Required, EmailAddress, MaxLength(256)] public string Email { get; set; } = string.Empty;
    [MaxLength(30)] public string? Phone { get; set; }
    [MaxLength(500)] public string? WebsiteUrl { get; set; }
    [Required, MaxLength(300)] public string Description { get; set; } = string.Empty;
    [Required] public IFormFile Image { get; set; } = null!;
}