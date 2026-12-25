using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

/// Loads one report for reading. The caller decides WHO may see it by passing the filter
/// (owner check inside the query, so someone else's report is simply "not found").
public static class ReportViewQuery
{
    public static async Task<ReportViewDto?> FindAsync(
        AppDbContext db, Expression<Func<InspectionReport, bool>> where)
    {
        var r = await db.InspectionReports.AsNoTracking()
            .Where(where)
            .Select(x => new
            {
                x.Id,
                x.BookingId,
                x.ReportNo,
                x.Status,
                x.OverallScore,
                x.IssuedAt,
                x.Summary,
                x.AiStatus,
                x.AiExplanationJson,
                InspectionDate = x.Booking.ScheduledDate,
                OfficeName = x.Booking.Office.Name,
                EngineerName = x.Engineer.User.FullName,
                EngineerSpecialty = x.Engineer.Specialty,
                EngineerSyndicateNo = x.Engineer.SyndicateNo,
                x.Booking.Property,
                Sections = x.Sections.Select(s => new
                {
                    s.Id,
                    s.SectionTypeId,
                    s.Rating,
                    s.Notes,
                    s.RepairCostMin,
                    s.RepairCostMax,
                    Photos = s.Photos
                        .OrderBy(p => p.SortOrder)
                        .Select(p => new { p.Id, p.Caption, p.SortOrder, p.ReportItemId })
                        .ToList()
                }).ToList()
            })
            .AsSplitQuery()
            .FirstOrDefaultAsync();

        if (r is null) return null;

        // Every section of this report in order, like the engineer's report (an unrated one has Rating = null)
        var types = await ReportSectionTypes.ForReportAsync(db, r.Property.Type,
            r.Sections.Select(s => s.SectionTypeId).ToList());
        var byType = r.Sections.ToDictionary(s => s.SectionTypeId);
        var itemTypes = await db.SectionItemTypes.AsNoTracking().OrderBy(i => i.SortOrder).ToListAsync();
        var items = await db.ReportItems.AsNoTracking()
            .Where(i => i.ReportSection.ReportId == r.Id)
            .OrderBy(i => i.CreatedAt).ThenBy(i => i.Id)
            .ToListAsync();

        var view = new ReportViewDto
        {
            Id = r.Id,
            BookingId = r.BookingId,
            ReportNo = r.ReportNo,
            Status = r.Status.ToString(),
            OverallScore = r.OverallScore,
            IssuedAt = r.IssuedAt,
            PdfUrl = r.Status == ReportStatus.Issued ? $"/api/reports/{r.Id}/pdf" : null,
            Summary = r.Summary,
            InspectionDate = r.InspectionDate,
            OfficeName = r.OfficeName,
            EngineerName = r.EngineerName,
            EngineerSpecialty = r.EngineerSpecialty,
            EngineerSyndicateNo = r.EngineerSyndicateNo,
            Property = BookingPropertyDto.From(r.Property),
            IsLand = types.Any(t => t.ForLand),
            Notice = types.Any(t => t.ForLand) ? ReportSectionTypes.LandNotice : null,
            AiStatus = r.AiStatus.ToString(),
            AiExplanation = r.AiStatus == AiExplanationStatus.Ready ? ParseExplanation(r.AiExplanationJson) : null,
            Sections = types.Select(t =>
            {
                byType.TryGetValue(t.Id, out var s);
                // the section with its photos, as the item mapper reads it
                var section = s is null ? null : new ReportSection
                {
                    Id = s.Id,
                    Photos = s.Photos.Select(p => new ReportPhoto
                    {
                        Id = p.Id,
                        Caption = p.Caption,
                        SortOrder = p.SortOrder,
                        ReportItemId = p.ReportItemId
                    }).ToList()
                };
                return new ReportSectionDto
                {
                    SectionTypeId = t.Id,
                    NameAr = t.NameAr,
                    Weight = t.Weight,
                    SortOrder = t.SortOrder,
                    Rating = s?.Rating?.ToString(),
                    Notes = s?.Notes,
                    RepairCostMin = s?.RepairCostMin,
                    RepairCostMax = s?.RepairCostMax,
                    Photos = section is null ? new() : ReportItemMapper.Photos(section.Photos),
                    // only what the engineer saved (a report written before the checklist has no items)
                    Items = ReportItemMapper.Items(t.Id, section, itemTypes, items, withUnsaved: false)
                };
            }).ToList()
        };
        view.RepairCost = RepairCosts.Summarize(view.Sections);
        return view;
    }

    private static AiExplanationDto? ParseExplanation(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<AiExplanationDto>(json); }
        catch (System.Text.Json.JsonException) { return null; }   // a damaged value is treated as "no explanation"
    }
}