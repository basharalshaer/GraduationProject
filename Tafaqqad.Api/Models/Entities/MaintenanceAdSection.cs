namespace Tafaqqad.Api.Models.Entities;

/// AD3: one report section an ad is shown in (an ad can be shown in several sections).
/// The key is the pair (AdId, SectionTypeId), so an ad cannot be linked to the same section twice.
public class MaintenanceAdSection
{
    public Guid AdId { get; set; }
    public MaintenanceAd Ad { get; set; } = null!;

    public Guid SectionTypeId { get; set; }
    public SectionType SectionType { get; set; } = null!;
}
