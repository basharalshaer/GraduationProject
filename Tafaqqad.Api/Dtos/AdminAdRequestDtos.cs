using System.ComponentModel.DataAnnotations;

namespace Tafaqqad.Api.Dtos;

public class AdminAdRequestListItem
{
    public Guid Id { get; set; }
    public string ReferenceNo { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime SubmittedAt { get; set; }
}

public class AdminAdRequestListResponse
{
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public Dictionary<string, int> Counts { get; set; } = new();   // for the tab numbers
    public List<AdminAdRequestListItem> Items { get; set; } = new();
}

public class AdminAdRequestDetails
{
    public Guid Id { get; set; }
    public string ReferenceNo { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string ContactName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? WebsiteUrl { get; set; }
    public string Description { get; set; } = string.Empty;
    public DateTime SubmittedAt { get; set; }
    public string? AdminNotes { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewedBy { get; set; }
    public bool CanReview { get; set; }                            // only a pending request can be approved or rejected
}

public class ApproveAdRequestBody
{
    // The report sections where the ad shows (checked in the controller, so the error has a code)
    public List<Guid>? SectionTypeIds { get; set; }

    // Last day the ad runs, Jordan calendar, e.g. "2027-01-31"
    [Required]
    public DateOnly? Until { get; set; }
}

public class ChangeAdDurationBody
{
    [Required]
    public DateOnly? Until { get; set; }
}

public class AdSectionDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public class AdminAdListItem
{
    public Guid Id { get; set; }
    public Guid AdRequestId { get; set; }                  // the image is served by api/admin/ad-requests/{id}/image
    public string ReferenceNo { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? WebsiteUrl { get; set; }
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }                   // UTC cut-off: the ad ran through the day before it
    public DateTime? DeactivatedAt { get; set; }
    public string State { get; set; } = string.Empty;      // Active, Expired or Deactivated
    public int Clicks { get; set; }                        // all time (an estimate: see AdsController.Click)
    public int ClicksLast30Days { get; set; }
    public List<AdSectionDto> Sections { get; set; } = new();
}

public class AdminAdListResponse
{
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public Dictionary<string, int> Counts { get; set; } = new();
    public List<AdminAdListItem> Items { get; set; } = new();
}