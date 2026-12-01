using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Shared;

/// Serves report photos to whoever may see them. Uploads/ itself is never public.
[ApiController]
[Authorize]
[Route("api/report-photos")]
public class ReportPhotosController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IFileStorage _files;

    public ReportPhotosController(AppDbContext db, IFileStorage files)
    {
        _db = db;
        _files = files;
    }

    /// <summary>A report photo. Allowed: the assigned engineer, the booking's office, an admin,
    /// and the booking's client once the report is issued. Anyone else gets 404.</summary>
    /// <param name="id">The photo id.</param>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId)) return Unauthorized();
        var role = User.FindFirst("role")?.Value;

        var p = await _db.ReportPhotos.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new
            {
                x.FileUrl,
                ReportStatus = x.ReportSection.Report.Status,
                EngineerUserId = x.ReportSection.Report.Engineer.UserId,
                ClientId = x.ReportSection.Report.Booking.ClientId,
                OfficeOwnerId = x.ReportSection.Report.Booking.Office.OwnerUserId
            })
            .FirstOrDefaultAsync();
        if (p is null) return NotFound();

        var allowed = role switch
        {
            "Admin" => true,
            "Engineer" => p.EngineerUserId == userId,
            "Office" => p.OfficeOwnerId == userId,
            "Client" => p.ClientId == userId && p.ReportStatus == ReportStatus.Issued,
            _ => false
        };
        if (!allowed) return NotFound();                 // not yours looks the same as not there

        string? fullPath;
        try { fullPath = _files.ResolvePath(p.FileUrl); } // refuses anything outside Uploads/
        catch { return NotFound(); }
        if (fullPath is null) return NotFound();

        var contentType = FileSignature.DetectImage(fullPath);   // real header, not the extension
        if (contentType is null) return NotFound();

        // Never cache: the browser keys its cache by URL only, so a cached photo would skip
        // the permission check for the next person using the same browser
        Response.Headers.CacheControl = "no-store";
        return PhysicalFile(fullPath, contentType);
    }
}