namespace Tafaqqad.Api.Dtos;

/// The report as the client and the office see it (read-only).
/// Sections and photos reuse ReportSectionDto / ReportPhotoDto from ReportDtos.cs.
public class ReportViewDto
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public string ReportNo { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;       // Draft or Issued
    public int? OverallScore { get; set; }                   // calculated on every save, so a draft may already have a score
    public DateTime? IssuedAt { get; set; }
    public string? PdfUrl { get; set; }

    public string? Summary { get; set; }
    public DateOnly InspectionDate { get; set; }
    public string OfficeName { get; set; } = string.Empty;
    public string EngineerName { get; set; } = string.Empty;
    public string EngineerSpecialty { get; set; } = string.Empty;
    public string EngineerSyndicateNo { get; set; } = string.Empty;   // V3: printed on the PDF beside the engineer
    public BookingPropertyDto Property { get; set; } = new();
    public List<ReportSectionDto> Sections { get; set; } = new();

    /// L3: a land report. Show NeedsMaintenance as «يحتاج معالجة», and Notice (null for buildings) near the score.
    public bool IsLand { get; set; }
    public string? Notice { get; set; }

    /// E1: None, Pending, Ready or Failed. The explanation is only sent when it is Ready.
    public string AiStatus { get; set; } = "None";
    public AiExplanationDto? AiExplanation { get; set; }
}