namespace Tafaqqad.Api.Dtos;

public class EngineerInspectionListItemDto
{
    public Guid Id { get; set; }                               // the booking id
    public string Status { get; set; } = string.Empty;
    public string Tab { get; set; } = string.Empty;            // upcoming, in-progress, completed
    public DateOnly ScheduledDate { get; set; }
    public string? TimeSlot { get; set; }                     // task 5: Morning, Afternoon, or null = any time
    public bool IsToday { get; set; }
    public bool CanStart { get; set; }
    public string ClientName { get; set; } = string.Empty;
    public string? ClientPhone { get; set; }
    public string PropertyType { get; set; } = string.Empty;
    public decimal AreaM2 { get; set; }
    public string Address { get; set; } = string.Empty;
    public decimal? Lat { get; set; }
    public decimal? Lng { get; set; }
    public string? LocationUrl { get; set; }
    public string? ReportStatus { get; set; }                  // null, Draft or Issued
}

public class EngineerInspectionListResponse : PagedResult<EngineerInspectionListItemDto>
{
    public Dictionary<string, int> Counts { get; set; } = new();
}

public class EngineerInspectionReportSummaryDto
{
    public string Status { get; set; } = string.Empty;         // Draft or Issued
    public string ReportNo { get; set; } = string.Empty;
    public int? OverallScore { get; set; }
}

public class EngineerInspectionDetailsDto
{
    public Guid Id { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Tab { get; set; } = string.Empty;
    public DateOnly ScheduledDate { get; set; }
    public string? TimeSlot { get; set; }                     // task 5: Morning, Afternoon, or null = any time
    public bool IsToday { get; set; }
    public bool CanStart { get; set; }
    public string OfficeName { get; set; } = string.Empty;
    public OfficeOrderClientDto Client { get; set; } = new();  // name + phone, to arrange the visit
    public BookingPropertyDto Property { get; set; } = new();
    public EngineerInspectionReportSummaryDto? Report { get; set; }
}