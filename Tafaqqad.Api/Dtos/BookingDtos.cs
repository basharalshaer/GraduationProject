namespace Tafaqqad.Api.Dtos;

public class BookingPropertyDto
{
    public string Type { get; set; } = string.Empty;
    public decimal AreaM2 { get; set; }
    public int? Floor { get; set; }
    public int? Bedrooms { get; set; }
    public int? Bathrooms { get; set; }
    public int? BuildingAge { get; set; }
    public bool HasParking { get; set; }
    public bool HasElevator { get; set; }
    public string Address { get; set; } = string.Empty;
    public decimal? Lat { get; set; }
    public decimal? Lng { get; set; }
}

public class BookingHistoryItemDto
{
    public string? FromStatus { get; set; }        // null for the first entry
    public string ToStatus { get; set; } = string.Empty;
    public string ChangedBy { get; set; } = string.Empty;   // role: Client, Office, Engineer, Admin
    public DateTime ChangedAt { get; set; }
    public string? Note { get; set; }
}

public class BookingEngineerDto
{
    public string FullName { get; set; } = string.Empty;
    public string Specialty { get; set; } = string.Empty;
    public int YearsExperience { get; set; }
}

public class BookingPaymentDto
{
    public string Status { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime? PaidAt { get; set; }
}

public class BookingReportSummaryDto
{
    public string ReportNo { get; set; } = string.Empty;
    public int? OverallScore { get; set; }
    public DateTime? IssuedAt { get; set; }
}