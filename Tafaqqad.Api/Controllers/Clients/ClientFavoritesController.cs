using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Controllers.Clients;

/// The offices a client marked with a heart.
[Route("api/client/favorites")]
public class ClientFavoritesController : ClientApiController
{
    private const int MaxFavorites = 100;

    public ClientFavoritesController(AppDbContext db) : base(db) { }

    /// <summary>My favourite offices, newest first. Offices that are no longer Active are listed with isAvailable false.</summary>
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var userId = CurrentUserId;
        if (userId is null) return Unauthorized();

        var items = await Db.Favorites.AsNoTracking()
            .Where(f => f.UserId == userId)
            .OrderByDescending(f => f.CreatedAt)
            .Select(f => new FavoriteOfficeDto
            {
                Id = f.OfficeId,
                Name = f.Office.Name,
                City = f.Office.City,
                LogoUrl = f.Office.LogoUrl,
                RatingAvg = f.Office.RatingAvg,
                RatingCount = f.Office.RatingCount,
                IsAvailable = f.Office.Status == OfficeStatus.Active,
                AddedAt = f.CreatedAt
            })
            .ToListAsync();
        return Ok(items);
    }

    /// <summary>Adds an office to my favourites (safe to repeat).</summary>
    /// <remarks>Error codes: TOO_MANY_FAVORITES. An office that isn't Active looks like one that doesn't exist (404).</remarks>
    [HttpPut("{officeId:guid}")]
    public async Task<IActionResult> Add(Guid officeId)
    {
        var userId = CurrentUserId;
        if (userId is null) return Unauthorized();

        if (!await Db.Offices.AnyAsync(o => o.Id == officeId && o.Status == OfficeStatus.Active))
            return NotFound(new { message = "Office not found." });

        if (await Db.Favorites.AnyAsync(f => f.UserId == userId && f.OfficeId == officeId))
            return NoContent();

        if (await Db.Favorites.CountAsync(f => f.UserId == userId) >= MaxFavorites)
            return Conflict(new { message = $"You can keep up to {MaxFavorites} favourites.", code = "TOO_MANY_FAVORITES" });

        Db.Favorites.Add(new Favorite { UserId = userId.Value, OfficeId = officeId });
        try
        {
            await Db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // two taps at the same moment: the other one already saved it, which is what we wanted
        }
        return NoContent();
    }

    /// <summary>Removes an office from my favourites (safe to repeat).</summary>
    [HttpDelete("{officeId:guid}")]
    public async Task<IActionResult> Remove(Guid officeId)
    {
        var userId = CurrentUserId;
        if (userId is null) return Unauthorized();

        var row = await Db.Favorites.FirstOrDefaultAsync(f => f.UserId == userId && f.OfficeId == officeId);
        if (row is not null)
        {
            Db.Favorites.Remove(row);
            await Db.SaveChangesAsync();
        }
        return NoContent();
    }
}
