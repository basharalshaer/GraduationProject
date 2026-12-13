using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Controllers.Offices;

[Route("api/office/prices")]
public class OfficePricesController : OfficeApiController
{
    public OfficePricesController(AppDbContext db) : base(db) { }

    // GET api/office/prices
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var office = await GetMyOfficeAsync(track: false);
        if (office is null) return NotFound(new { message = "No office is linked to this account." });

        return Ok(await LoadAsync(office.Id));
    }

    // PUT api/office/prices  (replaces the whole list)
    [HttpPut]
    public async Task<IActionResult> Replace(UpdateOfficePricesRequest req)
    {
        var office = await GetMyOfficeAsync();
        if (office is null) return NotFound(new { message = "No office is linked to this account." });
        if (office.Status == OfficeStatus.Suspended)
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "This office is suspended. Please contact support." });

        // 1) Validate and normalise the incoming rows
        var incoming = new List<(PropertyType Type, decimal Price)>();
        var seen = new HashSet<string>();
        foreach (var item in req.Items)
        {
            if (!Enum.TryParse<PropertyType>(item.PropertyType, ignoreCase: true, out var type) || !Enum.IsDefined(type))
                return BadRequest(new { message = $"Unknown property type '{item.PropertyType}'." });

            if (!seen.Add(type.ToString()))
                return BadRequest(new { message = $"Duplicate price row: {type}." });

            // two decimals; a value that rounds below the minimum is refused
            var price = Math.Round(item.PricePerM2, 2, MidpointRounding.AwayFromZero);
            if (price < 0.05m)
                return BadRequest(new { message = "The price per square metre must be at least 0.05." });

            incoming.Add((type, price));
        }

        // 2) Compare with what is stored: update, add, remove
        var existing = await Db.OfficePrices.Where(p => p.OfficeId == office.Id).ToListAsync();
        var actor = CurrentUserId!.Value;

        foreach (var (type, price) in incoming)
        {
            var row = existing.FirstOrDefault(p => p.PropertyType == type);
            if (row is null)
            {
                Db.OfficePrices.Add(new OfficePrice { Id = Guid.NewGuid(), OfficeId = office.Id, PropertyType = type, PricePerM2 = price });
                Log(actor, office.Id, "PriceAdded", null, Describe(type, price));
            }
            else if (row.PricePerM2 != price)
            {
                Log(actor, office.Id, "PriceChanged", Describe(type, row.PricePerM2), Describe(type, price));
                row.PricePerM2 = price;
            }
        }

        foreach (var row in existing.Where(p => !incoming.Any(i => i.Type == p.PropertyType)))
        {
            Db.OfficePrices.Remove(row);
            Log(actor, office.Id, "PriceRemoved", Describe(row.PropertyType, row.PricePerM2), null);
        }

        await Db.SaveChangesAsync(); 
        await RefreshOfficeStatusAsync(office);
        return Ok(await LoadAsync(office.Id));
    }

    private async Task<List<OfficePriceDto>> LoadAsync(Guid officeId) =>
        (await Db.OfficePrices.AsNoTracking().Where(p => p.OfficeId == officeId).ToListAsync())
            .OrderBy(p => p.PropertyType)
            .Select(p => new OfficePriceDto { Id = p.Id, PropertyType = p.PropertyType.ToString(), PricePerM2 = p.PricePerM2 })
            .ToList();

    // audit text, e.g. "Apartment: 0.5 JOD/m2"
    private static string Describe(PropertyType type, decimal pricePerM2) => $"{type}: {pricePerM2:0.##} JOD/m2";

    private void Log(Guid actor, Guid officeId, string action, string? oldValue, string? newValue) =>
        Db.AuditLogs.Add(new AuditLog { Id = Guid.NewGuid(), ActorUserId = actor, OfficeId = officeId, Action = action, OldValue = oldValue, NewValue = newValue, CreatedAt = DateTime.UtcNow });
}