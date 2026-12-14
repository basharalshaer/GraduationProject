namespace Tafaqqad.Api.Models.Entities;

/// One line of the fixed checklist of a report section, e.g. "المقابس والمفاتيح" under الكهرباء.
public class SectionItemType
{
    public Guid Id { get; set; }

    public Guid SectionTypeId { get; set; }
    public SectionType SectionType { get; set; } = null!;

    public string NameAr { get; set; } = string.Empty;
    public int SortOrder { get; set; }
}
