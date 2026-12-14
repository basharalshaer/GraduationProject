using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Models.Entities;

/// What the engineer recorded for one item of a report section: a checklist item (ItemTypeId),
/// or an extra problem the engineer added (CustomName).
public class ReportItem
{
    public Guid Id { get; set; }

    public Guid ReportSectionId { get; set; }
    public ReportSection ReportSection { get; set; } = null!;

    public Guid? ItemTypeId { get; set; }
    public SectionItemType? ItemType { get; set; }
    public string? CustomName { get; set; }          // only when ItemTypeId is null

    public ItemRating? Rating { get; set; }          // null = not rated yet
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }          // keeps extra problems in the order they were added
}
