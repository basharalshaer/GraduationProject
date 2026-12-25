using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Admin;

/// CM1: how much the platform earned.
[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/admin/commission")]
public class AdminCommissionController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly CommissionOptions _commission;

    public AdminCommissionController(AppDbContext db, IOptions<CommissionOptions> commission)
    {
        _db = db;
        _commission = commission.Value;
    }

    /// <summary>The platform's commission: earned, still pending, and per office.</summary>
    /// <remarks>
    /// Earned means the report was issued, or the client cancelled late and only part of the price was refunded.
    /// from and to are days in Jordan (both included) and filter the earned part only.
    /// Payments made before the commission existed are not counted.
    /// Error codes: INVALID_PERIOD.
    /// </remarks>
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] DateOnly? from, [FromQuery] DateOnly? to)
    {
        if (from > to)
            return BadRequest(new { message = "'from' must be on or before 'to'.", code = "INVALID_PERIOD" });

        var payments = _db.Payments.AsNoTracking().Where(p => p.CommissionPercent > 0);

        // A full refund leaves nothing to share, so it isn't a commission
        var earned = payments.Where(p => p.Status == PaymentStatus.Released
            || (p.Status == PaymentStatus.Refunded && p.RefundAmount < p.Amount));

        // A payment is either released or refunded, never both
        if (from is not null)
        {
            var start = JordanClock.StartOfDayUtc(from.Value);
            earned = earned.Where(p => (p.ReleasedAt ?? p.RefundedAt) >= start);
        }
        if (to is not null && to < DateOnly.MaxValue)
        {
            var end = JordanClock.StartOfDayUtc(to.Value.AddDays(1));
            earned = earned.Where(p => (p.ReleasedAt ?? p.RefundedAt) < end);
        }

        var offices = await PerOfficeAsync(earned);
        var pending = await PerOfficeAsync(payments.Where(p => p.Status == PaymentStatus.Paid));

        return Ok(new AdminCommissionDto
        {
            CurrentPercent = _commission.Percent,
            From = from,
            To = to,
            Earned = Total(offices),
            Pending = Total(pending),
            Offices = offices.OrderByDescending(o => o.Commission).ThenBy(o => o.OfficeName).ToList()
        });
    }

    private static async Task<List<OfficeCommissionDto>> PerOfficeAsync(IQueryable<Payment> payments)
    {
        var rows = await payments
            .Select(p => new
            {
                p.Booking.OfficeId,
                OfficeName = p.Booking.Office.Name,
                Collected = p.Amount - (p.RefundAmount ?? 0m),
                Commission = p.CommissionAmount
            })
            .GroupBy(p => new { p.OfficeId, p.OfficeName })
            .Select(g => new
            {
                g.Key.OfficeId,
                g.Key.OfficeName,
                Bookings = g.Count(),
                Collected = g.Sum(p => p.Collected),
                Commission = g.Sum(p => p.Commission)
            })
            .ToListAsync();

        return rows.Select(r => new OfficeCommissionDto
        {
            OfficeId = r.OfficeId,
            OfficeName = r.OfficeName,
            Bookings = r.Bookings,
            Collected = r.Collected,
            Commission = r.Commission,
            OfficeNet = r.Collected - r.Commission
        }).ToList();
    }

    private static CommissionTotalsDto Total(List<OfficeCommissionDto> offices) => new()
    {
        Bookings = offices.Sum(o => o.Bookings),
        Collected = offices.Sum(o => o.Collected),
        Commission = offices.Sum(o => o.Commission),
        OfficeNet = offices.Sum(o => o.OfficeNet)
    };
}
