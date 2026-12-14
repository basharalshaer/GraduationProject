namespace Tafaqqad.Api.Models.Entities;

public class ReportPhoto
{
    public Guid Id { get; set; }

    public Guid ReportSectionId { get; set; }
    public ReportSection ReportSection { get; set; } = null!;

    public Guid? ReportItemId { get; set; }          // set when the photo belongs to one item of the section
    public ReportItem? ReportItem { get; set; }

    public string FileUrl { get; set; } = string.Empty;
    public string? Caption { get; set; }
    public int SortOrder { get; set; }
}