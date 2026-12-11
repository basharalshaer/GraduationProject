using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Shared;

/// The PDF of an issued report, for whoever may see the report.
[ApiController]
[Authorize]
[Route("api/reports")]
public class ReportPdfController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IReportPdfService _pdf;
    private readonly ILogger<ReportPdfController> _logger;

    public ReportPdfController(AppDbContext db, IReportPdfService pdf, ILogger<ReportPdfController> logger)
    {
        _db = db;
        _pdf = pdf;
        _logger = logger;
    }

    /// <summary>Downloads the PDF of an issued report (file name like RPT-2026-0001.pdf).</summary>
    /// <remarks>
    /// Allowed: an admin, the assigned engineer, the booking's office and the booking's client.
    /// Anyone else gets a plain 404. Error codes: REPORT_NOT_READY (the report isn't issued yet),
    /// PDF_FAILED (the file could not be created).
    /// </remarks>
    /// <param name="id">The report id (the "id" of the report view, not the booking id).</param>
    [HttpGet("{id:guid}/pdf")]
    public async Task<IActionResult> Download(Guid id)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId)) return Unauthorized();
        var role = User.FindFirst("role")?.Value;

        var r = await _db.InspectionReports.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new
            {
                x.ReportNo,
                x.Status,
                EngineerUserId = x.Engineer.UserId,
                ClientId = x.Booking.ClientId,
                OfficeOwnerId = x.Booking.Office.OwnerUserId
            })
            .FirstOrDefaultAsync();
        if (r is null) return NotFound();

        var allowed = role switch
        {
            "Admin" => true,
            "Engineer" => r.EngineerUserId == userId,
            "Office" => r.OfficeOwnerId == userId,
            "Client" => r.ClientId == userId,
            _ => false
        };
        if (!allowed) return NotFound();                  // not yours looks the same as not there

        // Only the people above get to know the report exists but isn't issued yet
        if (r.Status != ReportStatus.Issued)
            return NotFound(new { message = "The report is not issued yet.", code = "REPORT_NOT_READY" });

        string? path;
        try
        {
            path = await _pdf.EnsurePdfAsync(id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not create the PDF of report {ReportNo}", r.ReportNo);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { message = "Could not create the PDF. Try again later.", code = "PDF_FAILED" });
        }
        if (path is null) return NotFound();

        // Personal data: never cached
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return PhysicalFile(path, "application/pdf", $"{r.ReportNo}.pdf");
    }
}