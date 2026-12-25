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
    public string? Rating { get; set; }                  // null = not rated yet; Ok, NeedsMaintenance, Bad, NotApplicable
    public string? Notes { get; set; }
    public int? RepairCostMin { get; set; }              // K2: the engineer's rough repair cost in dinars; null = none given
    public int? RepairCostMax { get; set; }
    public List<ReportPhotoDto> Photos { get; set; } = new();     // every photo of the section, item photos too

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
    public bool IsComplete { get; set; }                 // nothing is missing, so it can be issued
    public List<string> Missing { get; set; } = new();   // see EngineerReportController: FindMissing
    public bool IsLand { get; set; }                     // L3: show NeedsMaintenance as «يحتاج معالجة»
    public List<ReportSectionDto> Sections { get; set; } = new();
}

public class SaveReportSectionItem
{
    [Required] public Guid? SectionTypeId { get; set; }
    /// Ok, NeedsMaintenance or Bad. Required, except for a section with checklist items:
    /// its rating comes from the items, so send only the notes.
    public string? Rating { get; set; }
    [StringLength(2000)] public string? Notes { get; set; }
}

public class SaveReportRequest
{
    /// Send only to change it; an empty string clears it.
    [StringLength(4000)] public string? Summary { get; set; }

    /// Only the sections to save (1 to 5). Others stay as they are.
    [MaxLength(5)] public List<SaveReportSectionItem>? Sections { get; set; }
}

/// One item of a section. Say which one with ItemTypeId (checklist) or ItemId (an extra problem);
/// neither of them + a Name adds a new extra problem. Rating and Notes replace what was saved.
public class SaveReportItemRequest
{
    public Guid? ItemTypeId { get; set; }
    public Guid? ItemId { get; set; }
    [StringLength(150)] public string? Name { get; set; }
    public string? Rating { get; set; }          // Ok, NeedsMaintenance, Bad, NotApplicable; empty = not rated
    [StringLength(2000)] public string? Notes { get; set; }
}

/// K2: the engineer's rough repair cost of one section, in whole dinars. Both empty = remove it.
public class SaveRepairCostRequest
{
    public int? Min { get; set; }
    public int? Max { get; set; }
}

public class UploadReportPhotoForm
{
    /// The photo belongs to this saved item of the section; empty = a photo of the section itself.
    public Guid? ItemId { get; set; }

    [Required] public IFormFile File { get; set; } = null!;   // JPG or PNG, up to 5 MB
    [StringLength(200)] public string? Caption { get; set; }
}