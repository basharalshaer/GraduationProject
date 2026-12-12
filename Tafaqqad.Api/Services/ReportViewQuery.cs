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
                x.Booking.Property,
                Sections = x.Sections.Select(s => new
                {
                    s.SectionTypeId,
                    Rating = s.Rating.ToString(),
                    s.Notes,
                    Photos = s.Photos
                        .OrderBy(p => p.SortOrder)
                        .Select(p => new { p.Id, p.Caption, p.SortOrder })
                        .ToList()
                }).ToList()
            })
            .AsSplitQuery()
            .FirstOrDefaultAsync();

        if (r is null) return null;

        // All 5 sections in order, like the engineer's report (an unrated one has Rating = null)
        var types = await db.SectionTypes.AsNoTracking().OrderBy(t => t.SortOrder).ToListAsync();
        var byType = r.Sections.ToDictionary(s => s.SectionTypeId);

        return new ReportViewDto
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
            Property = BookingPropertyDto.From(r.Property),
            AiStatus = r.AiStatus.ToString(),
            AiExplanation = r.AiStatus == AiExplanationStatus.Ready ? ParseExplanation(r.AiExplanationJson) : null,
            Sections = types.Select(t =>
            {
                byType.TryGetValue(t.Id, out var s);
                return new ReportSectionDto
                {
                    SectionTypeId = t.Id,
                    NameAr = t.NameAr,
                    Weight = t.Weight,
                    SortOrder = t.SortOrder,
                    Rating = s?.Rating,
                    Notes = s?.Notes,
                    Photos = s is null ? new() : s.Photos.Select(p => new ReportPhotoDto
                    {
                        Id = p.Id,
                        Url = $"/api/report-photos/{p.Id}",
                        Caption = p.Caption,
                        SortOrder = p.SortOrder
                    }).ToList()
                };
            }).ToList()
        };
    }

    private static AiExplanationDto? ParseExplanation(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<AiExplanationDto>(json); }
        catch (System.Text.Json.JsonException) { return null; }   // a damaged value is treated as "no explanation"
    }
}