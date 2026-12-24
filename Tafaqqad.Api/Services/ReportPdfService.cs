using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

public interface IReportPdfService
{
    /// The full path of an issued report's PDF. Creates and saves it if it isn't there yet.
    /// Null when the report doesn't exist or isn't issued.
    Task<string?> EnsurePdfAsync(Guid reportId);
}

public class ReportPdfService : IReportPdfService
{
    private readonly AppDbContext _db;
    private readonly IFileStorage _files;
    private readonly IConfiguration _config;   // V3: the site address inside the QR

    public ReportPdfService(AppDbContext db, IFileStorage files, IConfiguration config)
    {
        _db = db;
        _files = files;
        _config = config;
    }

    public async Task<string?> EnsurePdfAsync(Guid reportId)
    {
        var info = await _db.InspectionReports.AsNoTracking()
            .Where(r => r.Id == reportId && r.Status == ReportStatus.Issued)
            .Select(r => new { r.ReportNo, r.PdfUrl, r.AiStatus, r.AiGeneratedAt, r.SealUrl, r.VerifyToken })
            .FirstOrDefaultAsync();
        if (info is null) return null;

        // Already made and still on disk
        if (info.PdfUrl is not null && _files.ResolvePath(info.PdfUrl) is { } existing)
        {
            // E1: a PDF made before the AI explanation existed is out of date: build it again with the explanation
            var outdated = info.AiStatus == AiExplanationStatus.Ready
                && info.AiGeneratedAt is { } aiAt
                && File.GetLastWriteTimeUtc(existing) < aiAt;
            if (!outdated) return existing;
        }

        var report = await ReportViewQuery.FindAsync(_db, r => r.Id == reportId);
        if (report is null) return null;

        // The real file of each photo (only files inside Uploads/ that really are JPG or PNG)
        var photoIds = report.Sections.SelectMany(s => s.Photos).Select(p => p.Id).ToList();
        var photos = await _db.ReportPhotos.AsNoTracking()
            .Where(p => photoIds.Contains(p.Id))
            .Select(p => new { p.Id, p.FileUrl })
            .ToListAsync();

        var photoPaths = new Dictionary<Guid, string>();
        foreach (var p in photos)
        {
            var full = _files.ResolvePath(p.FileUrl);
            if (full is not null && FileSignature.DetectImage(full) is not null)
                photoPaths[p.Id] = full;
        }

        // S2: the seal copied at issue time (reports issued before S2 have none)
        string? sealPath = null;
        if (info.SealUrl is not null && _files.ResolvePath(info.SealUrl) is { } sealFull
            && FileSignature.DetectImage(sealFull) is not null)
            sealPath = sealFull;

        // V3: the public page that confirms this report (reports issued before V1 have no code, so no QR)
        var verifyUrl = info.VerifyToken is null
            ? null
            : $"{_config["App:FrontendBaseUrl"]!.TrimEnd('/')}/verify/{info.VerifyToken}";

        var bytes = ReportPdfBuilder.Build(report, photoPaths, sealPath, verifyUrl);
        var relative = await _files.SaveBytesAsync(bytes, $"reports/{reportId}", $"{info.ReportNo}.pdf");

        // Remember where it is (a small update: only this column)
        await _db.InspectionReports.Where(r => r.Id == reportId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.PdfUrl, relative));

        return _files.ResolvePath(relative);
    }
}