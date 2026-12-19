using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Accounts;

/// The logged-in person's own profile. Same endpoints for every role (client, office, engineer, admin).
[ApiController]
[Authorize]
[Route("api/profile")]
public class ProfileController : ControllerBase
{
    private const long MaxAvatarBytes = 2 * 1024 * 1024;   // 2 MB

    private readonly AppDbContext _db;
    private readonly IFileStorage _files;
    private readonly ILogger<ProfileController> _logger;
    private readonly PasswordHasher<User> _hasher = new();

    public ProfileController(AppDbContext db, IFileStorage files, ILogger<ProfileController> logger)
    {
        _db = db;
        _files = files;
        _logger = logger;
    }

    private Guid? CurrentUserId =>
        Guid.TryParse(User.FindFirst("sub")?.Value, out var id) ? id : null;

    private async Task<User?> GetMeAsync()
    {
        var id = CurrentUserId;
        if (id is null) return null;
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
        return user is null || user.Status != UserStatus.Active ? null : user;
    }

    private static ProfileDto ToDto(User u) => new()
    {
        Id = u.Id,
        Role = u.Role.ToString(),
        Email = u.Email,
        FullName = u.FullName,
        Nickname = u.Nickname,
        Phone = u.Phone,
        Bio = u.Bio,
        HasAvatar = u.AvatarUrl != null,
        CreatedAt = u.CreatedAt
    };

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>My profile.</summary>
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var user = await GetMeAsync();
        return user is null ? Unauthorized() : Ok(ToDto(user));
    }

    /// <summary>Edits my name, nickname, phone and "about me". The email can't be changed here.</summary>
    [HttpPut]
    public async Task<IActionResult> Update(UpdateProfileRequest req)
    {
        var user = await GetMeAsync();
        if (user is null) return Unauthorized();

        var fullName = req.FullName.Trim();
        if (fullName.Length < 2)
            return BadRequest(new { message = "The name is too short.", code = "NAME_TOO_SHORT" });

        user.FullName = fullName;
        user.Nickname = Clean(req.Nickname);
        user.Phone = Clean(req.Phone);
        user.Bio = Clean(req.Bio);
        await _db.SaveChangesAsync();
        return Ok(ToDto(user));
    }

    /// <summary>Changes my password. Needs the current one.</summary>
    /// <remarks>Error codes: WRONG_PASSWORD, SAME_PASSWORD.</remarks>
    [HttpPost("change-password")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest req)
    {
        var user = await GetMeAsync();
        if (user is null) return Unauthorized();

        if (string.IsNullOrEmpty(user.PasswordHash) ||
            _hasher.VerifyHashedPassword(user, user.PasswordHash, req.CurrentPassword) == PasswordVerificationResult.Failed)
            return BadRequest(new { message = "The current password is wrong.", code = "WRONG_PASSWORD" });

        if (req.CurrentPassword == req.NewPassword)
            return BadRequest(new { message = "The new password is the same as the current one.", code = "SAME_PASSWORD" });

        user.PasswordHash = _hasher.HashPassword(user, req.NewPassword);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>My profile photo.</summary>
    /// <remarks>Error codes: NO_AVATAR.</remarks>
    [HttpGet("avatar")]
    public async Task<IActionResult> GetAvatar()
    {
        var user = await GetMeAsync();
        if (user is null) return Unauthorized();

        var fullPath = user.AvatarUrl is null ? null : _files.ResolvePath(user.AvatarUrl);
        var contentType = fullPath is null ? null : FileSignature.DetectImage(fullPath);
        if (fullPath is null || contentType is null)
            return NotFound(new { message = "No profile photo.", code = "NO_AVATAR" });

        Response.Headers.CacheControl = "no-store";
        return PhysicalFile(fullPath, contentType);
    }

    /// <summary>Uploads or replaces my profile photo (JPG or PNG, up to 2 MB).</summary>
    /// <remarks>Error codes: EMPTY_FILE, FILE_TOO_LARGE, NOT_AN_IMAGE.</remarks>
    [HttpPut("avatar")]
    [EnableRateLimiting("photo-upload")]
    [RequestSizeLimit(MaxAvatarBytes + 64 * 1024)]
    public async Task<IActionResult> UploadAvatar([FromForm] UploadAvatarForm form)
    {
        var user = await GetMeAsync();
        if (user is null) return Unauthorized();

        if (form.File.Length == 0)
            return BadRequest(new { message = "The file is empty.", code = "EMPTY_FILE" });
        if (form.File.Length > MaxAvatarBytes)
            return BadRequest(new { message = "The photo is larger than 2 MB.", code = "FILE_TOO_LARGE" });
        if (await FileSignature.DetectImageAsync(form.File) is null)
            return BadRequest(new { message = "Only JPG or PNG images are allowed.", code = "NOT_AN_IMAGE" });

        var oldPath = user.AvatarUrl;
        var newPath = await _files.SaveAsync(form.File, $"avatars/{user.Id}");
        user.AvatarUrl = newPath;

        try
        {
            await _db.SaveChangesAsync();
        }
        catch
        {
            _files.DeleteFile(newPath);   // nothing points to it: don't leave an orphan file
            throw;
        }

        if (oldPath is not null)
        {
            try { _files.DeleteFile(oldPath); }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not delete old avatar {Path}", oldPath); }
        }
        return Ok(ToDto(user));
    }

    /// <summary>Removes my profile photo.</summary>
    [HttpDelete("avatar")]
    public async Task<IActionResult> DeleteAvatar()
    {
        var user = await GetMeAsync();
        if (user is null) return Unauthorized();
        if (user.AvatarUrl is null) return Ok(ToDto(user));

        var oldPath = user.AvatarUrl;
        user.AvatarUrl = null;
        await _db.SaveChangesAsync();

        try { _files.DeleteFile(oldPath); }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not delete avatar {Path}", oldPath); }
        return Ok(ToDto(user));
    }
}
