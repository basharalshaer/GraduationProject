using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Controllers.Public;

/// V2: the page the QR on a report opens. Public on purpose: a buyer who was handed the PDF has no account.
[ApiController]
[AllowAnonymous]
[Route("api/reports/verify")]
public class ReportVerifyController : ControllerBase
{
    private const int TokenLength = 32;

    private readonly AppDbContext _db;
    public ReportVerifyController(AppDbContext db) => _db = db;

    /// <summary>Confirms that a report is genuine, from the code inside its QR.</summary>
    /// <remarks>
    /// Error codes: REPORT_NOT_FOUND (a wrong code and a report that isn't issued get the same answer).
    /// </remarks>
    [HttpGet("{token}")]
    public async Task<IActionResult> Verify(string token)
    {
        Response.Headers.CacheControl = "no-store";

        // Anything that can't be a code is refused without asking the database
        if (token.Length != TokenLength || !token.All(char.IsAsciiHexDigit)) return ReportNotFound();

        var report = await _db.InspectionReports.AsNoTracking()
            .Where(r => r.VerifyToken == token && r.Status == ReportStatus.Issued)
            .Select(r => new
            {
                r.ReportNo,
                OfficeName = r.Booking.Office.Name,
                OfficeCity = r.Booking.Office.City,
                EngineerName = r.Engineer.User.FullName,
                r.IssuedAt,
                r.OverallScore,
                r.Booking.Property.Type
            })
            .FirstOrDefaultAsync();
        if (report is null) return ReportNotFound();

        return Ok(new ReportVerifyDto
        {
            ReportNo = report.ReportNo,
            OfficeName = report.OfficeName,
            OfficeCity = report.OfficeCity,
            EngineerName = report.EngineerName,
            IssuedAt = report.IssuedAt,
            OverallScore = report.OverallScore,
            PropertyType = report.Type.ToString()
        });
    }

    private NotFoundObjectResult ReportNotFound() =>
        NotFound(new { message = "No report matches this code.", code = "REPORT_NOT_FOUND" });
}