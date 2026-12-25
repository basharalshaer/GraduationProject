using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Models.Entities;

public class ReportSection
{
    public Guid Id { get; set; }

    public Guid ReportId { get; set; }
    public InspectionReport Report { get; set; } = null!;

    public Guid SectionTypeId { get; set; }
    public SectionType SectionType { get; set; } = null!;

    public SectionRating? Rating { get; set; }        // null = not rated yet (only checklist items saved so far)
    public string? Notes { get; set; }

    // K1: the engineer's own rough repair cost in whole dinars, for a section with a problem. Both or neither.
    public int? RepairCostMin { get; set; }
    public int? RepairCostMax { get; set; }

    public ICollection<ReportPhoto> Photos { get; set; } = new List<ReportPhoto>();
}