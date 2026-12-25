using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

/// L2: the single place that decides which sections a report has.
public static class ReportSectionTypes
{
    /// Land gets the land sections, everything else the building ones. A land report that was already written
    /// with the building sections (before L2) keeps them, so an old report never changes.
    public static async Task<List<SectionType>> ForReportAsync(
        AppDbContext db, PropertyType propertyType, IReadOnlyCollection<Guid> savedSectionTypeIds)
    {
        var all = await db.SectionTypes.AsNoTracking().OrderBy(t => t.SortOrder).ToListAsync();
        var hasBuildingSections = all.Any(t => !t.ForLand && savedSectionTypeIds.Contains(t.Id));
        var forLand = propertyType == PropertyType.Land && !hasBuildingSections;
        return all.Where(t => t.ForLand == forLand).ToList();
    }
}