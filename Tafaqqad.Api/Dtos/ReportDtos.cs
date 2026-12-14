using System.ComponentModel.DataAnnotations;

namespace Tafaqqad.Api.Dtos;

public class ReportPhotoDto
{
    public Guid Id { get; set; }
    public string Url { get; set; } = string.Empty;      // served through a permission-checked endpoint (B6b)
    public string? Caption { get; set; }
    public int SortOrder { get; set; }
}

public class ReportSectionDto
{
    public Guid SectionTypeId { get; set; }
    public string NameAr { get; set; } = string.Empty;
    public decimal Weight { get; set; }
    public int SortOrder { get; set; }
    public string? Rating { get; set; }                  // null = not rated yet; Ok, NeedsMaintenance, Bad
    public string? Notes { get; set; }
    public List<ReportPhotoDto> Photos { get; set; } = new();

    /// The checklist of the section. A draft lists every checklist item (saved or not) then the extra problems;
    /// an issued report lists only what was saved, so reports written before the checklist have none.
    public List<ReportItemDto> Items { get; set; } = new();
}

public class ReportItemDto
{
    public Guid? Id { get; set; }                        // null = nothing saved for this checklist item yet
    public Guid? ItemTypeId { get; set; }                // null = an extra problem added by the engineer
    public string NameAr { get; set; } = string.Empty;
    public bool IsCustom { get; set; }
    public string? Rating { get; set; }                  // null = not rated; Ok, NeedsMaintenance, Bad, NotApplicable
    public string? Notes { get; set; }
    public List<ReportPhotoDto> Photos { get; set; } = new();
}

public class EngineerReportDto
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public string ReportNo { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;   // Draft or Issued
    public string? Summary { get; set; }
    public int? Score { get; set; }                      // live score of the rated sections
    public bool IsComplete { get; set; }                 // all sections rated + summary written
    public List<string> Missing { get; set; } = new();   // section names still to rate, and "SUMMARY"
    public List<ReportSectionDto> Sections { get; set; } = new();
}

public class SaveReportSectionItem
{
    [Required] public Guid? SectionTypeId { get; set; }
    [Required] public string Rating { get; set; } = string.Empty;   // Ok, NeedsMaintenance, Bad
    [StringLength(2000)] public string? Notes { get; set; }
}

public class SaveReportRequest
{
    /// Send only to change it; an empty string clears it.
    [StringLength(4000)] public string? Summary { get; set; }

    /// Only the sections to save (1 to 5). Others stay as they are.
    [MaxLength(5)] public List<SaveReportSectionItem>? Sections { get; set; }
}

public class UploadReportPhotoForm
{
    [Required] public IFormFile File { get; set; } = null!;   // JPG or PNG, up to 5 MB
    [StringLength(200)] public string? Caption { get; set; }
}