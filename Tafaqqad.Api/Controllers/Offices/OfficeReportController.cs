using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Offices;

[Route("api/office/orders/{bookingId:guid}/report")]
public class OfficeReportController : OfficeApiController
{
    public OfficeReportController(AppDbContext db) : base(db) { }

    /// <summary>The report of one of the office's bookings, read-only (Draft or Issued).</summary>
    /// <remarks>
    /// Error codes: REPORT_NOT_READY (the booking is yours but the engineer hasn't started the report).
    /// Another office's booking gives a plain 404.
    /// </remarks>
    /// <param name="bookingId">The booking id.</param>
    [HttpGet]
    public async Task<IActionResult> Get(Guid bookingId)
    {
        var office = await GetMyOfficeAsync(track: false);
        if (office is null) return NotFound(new { message = "No office is linked to this account." });

        var officeId = office.Id;
        var report = await ReportViewQuery.FindAsync(Db, r =>
            r.BookingId == bookingId && r.Booking.OfficeId == officeId);

        if (report is null)
        {
            var ours = await Db.Bookings.AnyAsync(b => b.Id == bookingId && b.OfficeId == officeId);
            if (!ours) return NotFound(new { message = "Booking not found." });
            return NotFound(new { message = "The report has not been started yet.", code = "REPORT_NOT_READY" });
        }

        Response.Headers.CacheControl = "no-store";
        return Ok(report);
    }
}