using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Controllers.Engineers;

[ApiController]
[Authorize(Roles = "Engineer")]
public abstract class EngineerApiController : ControllerBase
{
    protected readonly AppDbContext Db;

    protected EngineerApiController(AppDbContext db) => Db = db;

    protected Guid? CurrentUserId =>
        Guid.TryParse(User.FindFirst("sub")?.Value, out var id) ? id : null;

    /// The logged-in engineer, only if both the engineer record and the login are still active
    /// (a token lives for 2 hours, a deactivation must apply at once).
    protected async Task<Engineer?> GetMyEngineerAsync()
    {
        var userId = CurrentUserId;
        if (userId is null) return null;

        return await Db.Engineers.AsNoTracking()
            .Include(e => e.User)
            .FirstOrDefaultAsync(e => e.UserId == userId
                && e.Status == EngineerStatus.Active && e.User.Status == UserStatus.Active);
    }

    protected IActionResult EngineerInactive() =>
        StatusCode(StatusCodes.Status403Forbidden,
            new { message = "Your engineer account is not active.", code = "ENGINEER_INACTIVE" });
}