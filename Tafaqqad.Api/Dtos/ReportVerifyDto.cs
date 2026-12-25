namespace Tafaqqad.Api.Dtos;

/// V2: what anyone holding the QR may see. Only enough to compare with the paper in hand:
/// never the client, the address, the summary, or any id.
public class ReportVerifyDto
{
    public string ReportNo { get; set; } = string.Empty;
    public string OfficeName { get; set; } = string.Empty;
    public string OfficeCity { get; set; } = string.Empty;     // the city of the office, not of the property
    public string EngineerName { get; set; } = string.Empty;
    public DateTime? IssuedAt { get; set; }
    public int? OverallScore { get; set; }
    public string PropertyType { get; set; } = string.Empty;   // Apartment, Villa, Commercial or Land
}