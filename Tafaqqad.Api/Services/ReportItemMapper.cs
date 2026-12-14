using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Entities;

namespace Tafaqqad.Api.Services;

/// Turns the saved items and photos of a section into what the API, the PDF and the AI read.
public static class ReportItemMapper
{
    public static List<ReportPhotoDto> Photos(IEnumerable<ReportPhoto> photos) => photos
        .OrderBy(p => p.SortOrder)
        .Select(p => new ReportPhotoDto
        {
            Id = p.Id,
            Url = $"/api/report-photos/{p.Id}",
            Caption = p.Caption,
            SortOrder = p.SortOrder
        }).ToList();

    /// The items of one section: the checklist in its order, then the engineer's extra problems.
    /// `withUnsaved` adds the checklist items nothing was saved for (the engineer's draft).
    public static List<ReportItemDto> Items(Guid sectionTypeId, ReportSection? section,
        List<SectionItemType> itemTypes, List<ReportItem> savedItems, bool withUnsaved)
    {
        var saved = section is null
            ? new List<ReportItem>()
            : savedItems.Where(i => i.ReportSectionId == section.Id).ToList();

        ReportItemDto Map(ReportItem? item, SectionItemType? type) => new()
        {
            Id = item?.Id,
            ItemTypeId = type?.Id,
            NameAr = type?.NameAr ?? item?.CustomName ?? string.Empty,
            IsCustom = type is null,
            Rating = item?.Rating?.ToString(),
            Notes = item?.Notes,
            Photos = item is null ? new() : Photos(section!.Photos.Where(p => p.ReportItemId == item.Id))
        };

        var items = new List<ReportItemDto>();
        foreach (var type in itemTypes.Where(i => i.SectionTypeId == sectionTypeId))
        {
            var item = saved.FirstOrDefault(i => i.ItemTypeId == type.Id);
            if (item is not null || withUnsaved) items.Add(Map(item, type));
        }
        items.AddRange(saved.Where(i => i.ItemTypeId is null).Select(i => Map(i, null)));
        return items;
    }
}
