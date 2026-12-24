namespace Tafaqqad.Api.Models.Entities;

/// AD3: a report section (structure, electricity...) where an ad is shown.
public class MaintenanceAdSection
{
    public Guid AdId { get; set; }
    public MaintenanceAd Ad { get; set; } = null!;

    public Guid SectionTypeId { get; set; }
    public SectionType SectionType { get; set; } = null!;
}