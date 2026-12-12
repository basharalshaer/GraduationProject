using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Models.Entities;

public class InspectionReport
{
    public Guid Id { get; set; }

    public Guid BookingId { get; set; }
    public Booking Booking { get; set; } = null!;

    public Guid EngineerId { get; set; }
    public Engineer Engineer { get; set; } = null!;

    public string ReportNo { get; set; } = string.Empty;
    public int? OverallScore { get; set; }          // empty while the report is a draft
    public string? Summary { get; set; }
    public ReportStatus Status { get; set; } = ReportStatus.Draft;
    public DateTime? IssuedAt { get; set; }
    public string? PdfUrl { get; set; }

    // E1: the AI explanation of the engineer's findings (made in the background after the report is issued)
    public AiExplanationStatus AiStatus { get; set; } = AiExplanationStatus.None;
    public string? AiExplanationJson { get; set; }   // AiExplanationDto as JSON; only read when AiStatus is Ready
    public string? AiModel { get; set; }
    public DateTime? AiGeneratedAt { get; set; }
    public int AiAttempts { get; set; }

    public ICollection<ReportSection> Sections { get; set; } = new List<ReportSection>();
}