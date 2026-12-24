using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Models.Entities;

/// AD1: the application of a maintenance company (no account) to advertise on the client report page.
/// Money is paid outside the platform, so nothing about payment is stored here.
public class AdRequest
{
    public Guid Id { get; set; }
    public string ReferenceNo { get; set; } = string.Empty;     // ADR-YYYY-NNNN
    public string CompanyName { get; set; } = string.Empty;
    public string ContactName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }                          // phone or website: at least one
    public string? WebsiteUrl { get; set; }                     // https link to the website or the page
    public string Description { get; set; } = string.Empty;     // plain text, shown on the ad
    public string ImagePath { get; set; } = string.Empty;       // relative path inside the private Uploads folder
    public AdRequestStatus Status { get; set; } = AdRequestStatus.Pending;
    public string? AdminNotes { get; set; }                     // the reason, when rejected

    public Guid? ReviewedByUserId { get; set; }
    public User? ReviewedByUser { get; set; }
    public DateTime? ReviewedAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}