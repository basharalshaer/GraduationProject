namespace Tafaqqad.Api.Models.Entities;

/// AD3: an approved ad. It copies the texts of the request, so the ad stays the same whatever happens to the request.
public class MaintenanceAd
{
    public Guid Id { get; set; }

    public Guid AdRequestId { get; set; }
    public AdRequest AdRequest { get; set; } = null!;

    public string CompanyName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? WebsiteUrl { get; set; }
    public string ImagePath { get; set; } = string.Empty;   // the file the request uploaded (not copied)

    // The ad shows while StartsAt <= now < EndsAt and it is not deactivated.
    // EndsAt is a UTC cut-off: the start of the day after the last day (Jordan time), like Office.FeaturedUntil.
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public DateTime? DeactivatedAt { get; set; }            // set when the admin stops the ad by hand

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<MaintenanceAdSection> Sections { get; set; } = new List<MaintenanceAdSection>();
    public ICollection<AdClick> Clicks { get; set; } = new List<AdClick>();
}