using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Offices;

/// The office seal: required before the office can take bookings, and printed on issued reports.
[Route("api/office/profile/seal")]
public class OfficeSealController : OfficeApiController
{
    private const long MaxSealBytes = 2 * 1024 * 1024;   // 2 MB is plenty for a seal image

    private readonly IFileStorage _files;
    private readonly ILogger<OfficeSealController> _logger;

    public OfficeSealController(AppDbContext db, IFileStorage files, ILogger<OfficeSealController> logger)
        : base(db)
    {
        _files = files;
        _logger = logger;
    }

    /// <summary>Returns the office's own seal image.</summary>
    /// <remarks>Error codes: NO_SEAL.</remarks>
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var office = await GetMyOfficeAsync(track: false);
        if (office is null) return NotFound(new { message = "No office is linked to this account." });

        var fullPath = office.SealUrl is null ? null : _files.ResolvePath(office.SealUrl);
        var contentType = fullPath is null ? null : FileSignature.DetectImage(fullPath);
        if (fullPath is null || contentType is null)
            return NotFound(new { message = "No seal has been uploaded.", code = "NO_SEAL" });

        Response.Headers.CacheControl = "no-store";   // same lesson as report photos: never cache private images
        return PhysicalFile(fullPath, contentType);
    }

    /// <summary>Uploads or replaces the office seal (JPG or PNG, up to 2 MB).</summary>
    /// <remarks>Error codes: OFFICE_SUSPENDED, EMPTY_FILE, FILE_TOO_LARGE, NOT_AN_IMAGE.</remarks>
    [HttpPut]
    [EnableRateLimiting("photo-upload")]
    [RequestSizeLimit(MaxSealBytes + 64 * 1024)]
    public async Task<IActionResult> Upload([FromForm] UploadOfficeSealForm form)
    {
        var office = await GetMyOfficeAsync();
        if (office is null) return NotFound(new { message = "No office is linked to this account." });
        if (office.Status == OfficeStatus.Suspended)
            return StatusCode(StatusCodes.Status403Forbidden,
                new { message = "This office is suspended. Please contact support.", code = "OFFICE_SUSPENDED" });

        if (form.File.Length == 0)
            return BadRequest(new { message = "The file is empty.", code = "EMPTY_FILE" });
        if (form.File.Length > MaxSealBytes)
            return BadRequest(new { message = "The seal image is larger than 2 MB.", code = "FILE_TOO_LARGE" });
        if (await FileSignature.DetectImageAsync(form.File) is null)
            return BadRequest(new { message = "Only JPG or PNG images are allowed.", code = "NOT_AN_IMAGE" });

        var oldPath = office.SealUrl;
        var newPath = await _files.SaveAsync(form.File, $"offices/{office.Id}/seal");

        office.SealUrl = newPath;
        Db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            ActorUserId = CurrentUserId!.Value,
            OfficeId = office.Id,
            Action = oldPath is null ? "OfficeSealUploaded" : "OfficeSealReplaced",
            CreatedAt = DateTime.UtcNow
        });

        try
        {
            await Db.SaveChangesAsync();
        }
        catch
        {
            _files.DeleteFile(newPath);   // no row points to it: don't leave an orphan file
            throw;
        }

        // The old file is removed only after the database points to the new one
        if (oldPath is not null)
        {
            try { _files.DeleteFile(oldPath); }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not delete old seal {Path}", oldPath); }
        }

        await RefreshOfficeStatusAsync(office);   // may move Incomplete -> Active
        return Ok(await BuildResultAsync(office));
    }

    /// <summary>Deletes the office seal. The office stops taking new bookings until a seal is uploaded again.</summary>
    /// <remarks>Error codes: OFFICE_SUSPENDED, NO_SEAL.</remarks>
    [HttpDelete]
    public async Task<IActionResult> Delete()
    {
        var office = await GetMyOfficeAsync();
        if (office is null) return NotFound(new { message = "No office is linked to this account." });
        if (office.Status == OfficeStatus.Suspended)
            return StatusCode(StatusCodes.Status403Forbidden,
                new { message = "This office is suspended. Please contact support.", code = "OFFICE_SUSPENDED" });
        if (office.SealUrl is null)
            return NotFound(new { message = "No seal has been uploaded.", code = "NO_SEAL" });

        var oldPath = office.SealUrl;
        office.SealUrl = null;
        Db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            ActorUserId = CurrentUserId!.Value,
            OfficeId = office.Id,
            Action = "OfficeSealRemoved",
            CreatedAt = DateTime.UtcNow
        });
        await Db.SaveChangesAsync();

        try { _files.DeleteFile(oldPath); }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not delete seal {Path}", oldPath); }

        await RefreshOfficeStatusAsync(office);   // Active -> Incomplete
        return Ok(await BuildResultAsync(office));
    }

    private async Task<object> BuildResultAsync(Office office) => new
    {
        status = office.Status.ToString(),
        completeness = await Status.GetCompletenessAsync(office)
    };
}