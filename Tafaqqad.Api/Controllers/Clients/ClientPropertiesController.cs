using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Controllers.Clients;

/// P1: "My properties": each property with its inspection history.
[Route("api/client/properties")]
public class ClientPropertiesController : ClientApiController
{
    public ClientPropertiesController(AppDbContext db) : base(db) { }

    /// <summary>The client's own properties with their bookings and issued reports. The last booked property comes first.</summary>
    /// <param name="page">Page number, starting at 1.</param>
    /// <param name="pageSize">Properties per page (1–50).</param>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        var clientId = CurrentUserId;
        if (clientId is null) return Unauthorized();

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        // Only this client's properties - the id comes from the token
        var mine = Db.Properties.AsNoTracking().Where(p => p.ClientId == clientId);
        var total = await mine.CountAsync();

        var rows = await mine
            .OrderByDescending(p => p.Bookings.Max(b => (DateTime?)b.CreatedAt))
            .ThenBy(p => p.Id)                                // a fixed order, so no property shows on two pages
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(p => new
            {
                Property = p,
                Bookings = p.Bookings
                    .OrderByDescending(b => b.CreatedAt)
                    .Select(b => new
                    {
                        b.Id,
                        b.Status,
                        b.ScheduledDate,
                        b.CreatedAt,
                        b.OfficeId,
                        OfficeName = b.Office.Name,
                        Report = b.Report != null && b.Report.Status == ReportStatus.Issued
                            ? new { b.Report.ReportNo, b.Report.OverallScore, b.Report.IssuedAt }
                            : null
                    })
                    .ToList()
            })
            .ToListAsync();

        var today = JordanClock.Today;
        return Ok(new PagedResult<ClientPropertyDto>
        {
            Total = total,
            Page = page,
            PageSize = pageSize,
            Items = rows.Select(r => new ClientPropertyDto
            {
                Id = r.Property.Id,
                Property = BookingPropertyDto.From(r.Property),
                Bookings = r.Bookings.Select(b => new ClientPropertyBookingDto
                {
                    Id = b.Id,
                    Status = b.Status.ToString(),
                    IsExpired = ClientBookingsController.IsExpired(b.Status, b.ScheduledDate, today),
                    ScheduledDate = b.ScheduledDate,
                    CreatedAt = b.CreatedAt,
                    OfficeId = b.OfficeId,
                    OfficeName = b.OfficeName,
                    Report = b.Report is null ? null : new BookingReportSummaryDto
                    {
                        ReportNo = b.Report.ReportNo,
                        OverallScore = b.Report.OverallScore,
                        IssuedAt = b.Report.IssuedAt
                    }
                }).ToList()
            }).ToList()
        });
    }
}