using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Clients;

[Route("api/client/bookings/{bookingId:guid}/report")]
public class ClientReportController : ClientApiController
{
    public ClientReportController(AppDbContext db) : base(db) { }

    /// <summary>The issued report of one of the client's own bookings.</summary>
    /// <remarks>
    /// A draft is never shown to the client. Error codes: REPORT_NOT_READY (the booking is yours
    /// but its report is not issued yet). Someone else's booking gives a plain 404.
    /// </remarks>
    /// <param name="bookingId">The booking id.</param>
    [HttpGet]
    public async Task<IActionResult> Get(Guid bookingId)
    {
        var clientId = CurrentUserId;
        if (clientId is null) return Unauthorized();

        // Owner and "issued" are checked inside the query
        var report = await ReportViewQuery.FindAsync(Db, r =>
            r.BookingId == bookingId && r.Booking.ClientId == clientId && r.Status == ReportStatus.Issued);

        if (report is null)
        {
            // Only the booking's owner may learn that a report exists but isn't ready
            var mine = await Db.Bookings.AnyAsync(b => b.Id == bookingId && b.ClientId == clientId);
            if (!mine) return NotFound(new { message = "Booking not found." });
            return NotFound(new { message = "The report is not ready yet.", code = "REPORT_NOT_READY" });
        }

        Response.Headers.CacheControl = "no-store";      // personal data: never cached
        return Ok(report);
    }
}