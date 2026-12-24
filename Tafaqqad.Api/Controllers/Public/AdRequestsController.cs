using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Public;

/// AD2: a maintenance company (no account) applies to advertise on the client report page.
[ApiController]
[Route("api/ad-requests")]
public class AdRequestsController : ControllerBase
{
    private const long MaxImageBytes = 5 * 1024 * 1024;   // 5 MB
    private static readonly string[] AllowedExtensions = { ".jpg", ".jpeg", ".png" };
    private static readonly Regex PhonePattern = new(@"^\+?[0-9]{7,15}$", RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    private readonly AppDbContext _db;
    private readonly IFileStorage _files;
    private readonly IAppEmailSender _email;
    private readonly ILogger<AdRequestsController> _log;

    public AdRequestsController(AppDbContext db, IFileStorage files, IAppEmailSender email,
        ILogger<AdRequestsController> log)
    {
        _db = db;
        _files = files;
        _email = email;
        _log = log;
    }

    // POST api/ad-requests  (public: the company has no account)
    [HttpPost]
    [RequestSizeLimit(10_000_000)]
    [EnableRateLimiting("public-form")]
    public async Task<IActionResult> Submit([FromForm] SubmitAdRequestForm form)
    {
        var email = form.Email.Trim().ToLowerInvariant();
        var phone = CleanPhone(form.Phone);
        var website = string.IsNullOrWhiteSpace(form.WebsiteUrl) ? null : form.WebsiteUrl.Trim();

        // 1. A phone number or a website link: at least one
        if (phone is null && website is null)
            return BadRequest(new { message = "Send a phone number or a website link.", code = "CONTACT_REQUIRED" });

        if (phone is not null && !PhonePattern.IsMatch(phone))
            return BadRequest(new
            {
                message = "The phone number is not valid. Use digits only, with an optional + at the start.",
                code = "INVALID_PHONE"
            });

        if (website is not null)
        {
            var websiteError = ValidateWebsite(website);
            if (websiteError is not null)
                return BadRequest(new { message = websiteError, code = "INVALID_WEBSITE" });
        }

        // 2. The image: the real content must match JPG or PNG
        var imageError = await ValidateImageAsync(form.Image);
        if (imageError is not null)
            return BadRequest(new { message = $"Image: {imageError}", code = "INVALID_IMAGE" });

        // 3. One open request per email
        if (await _db.AdRequests.AnyAsync(r => r.Email == email && r.Status == AdRequestStatus.Pending))
            return Conflict(new
            {
                message = "There is already an open request with this email.",
                code = "REQUEST_ALREADY_OPEN"
            });

        // 4. Save the image, then the database row (and remove the image if the row fails)
        var request = new AdRequest
        {
            Id = Guid.NewGuid(),
            CompanyName = form.CompanyName.Trim(),
            ContactName = form.ContactName.Trim(),
            Email = email,
            Phone = phone,
            WebsiteUrl = website,
            Description = Whitespace.Replace(form.Description.Trim(), " "),   // one line of plain text
            Status = AdRequestStatus.Pending
        };

        var folder = $"ad-requests/{request.Id:N}";
        try
        {
            request.ImagePath = await _files.SaveAsync(form.Image, folder);
            await SaveWithReferenceNumberAsync(request);
        }
        catch
        {
            _files.DeleteFolder(folder);      // do not leave an orphan image behind
            throw;
        }

        // The request is saved already, so a failed email must not turn this answer into an error
        try
        {
            await _email.SendAsync(email, "استلمنا طلب الإعلان في تفقّد",
                $"أهلاً {request.ContactName}،{Environment.NewLine}استلمنا طلب الإعلان لـ {request.CompanyName}.{Environment.NewLine}رقم الطلب: {request.ReferenceNo}{Environment.NewLine}سنراجع الطلب ونخبرك بالنتيجة على هذا البريد.");
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not send the confirmation email for ad request {ReferenceNo}", request.ReferenceNo);
        }

        return StatusCode(StatusCodes.Status201Created, new
        {
            referenceNo = request.ReferenceNo,
            message = "Request received. We will review it and email you the result."
        });
    }

    // Reference numbers look like ADR-2026-0001. The unique index protects against two requests
    // getting the same number at the same moment, so we simply try the next number.
    private async Task SaveWithReferenceNumberAsync(AdRequest request)
    {
        var prefix = $"ADR-{DateTime.UtcNow.Year}-";
        _db.AdRequests.Add(request);

        for (var attempt = 0; ; attempt++)
        {
            var count = await _db.AdRequests.CountAsync(r => r.ReferenceNo.StartsWith(prefix));
            request.ReferenceNo = $"{prefix}{count + 1 + attempt:D4}";
            try
            {
                await _db.SaveChangesAsync();
                return;
            }
            catch (DbUpdateException) when (attempt < 3)
            {
                // reference number collision: loop and try the next number
            }
        }
    }

    // Spaces and dashes are only for reading; the stored number has none
    private static string? CleanPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var cleaned = new string(phone.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
        return cleaned.Length == 0 ? null : cleaned;
    }

    // Only a full https link: this is shown as a button, so "javascript:" and the like must never get in
    private static string? ValidateWebsite(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return "The website link must be a full link that starts with https://.";
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return "The website link must not contain a user name or a password.";
        if (!uri.Host.Contains('.'))
            return "The website link is not valid.";
        return null;
    }

    private static async Task<string?> ValidateImageAsync(IFormFile file)
    {
        if (file.Length == 0) return "the file is empty.";
        if (file.Length > MaxImageBytes) return "the file is larger than 5 MB.";

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedExtensions.Contains(ext)) return "only JPG or PNG images are allowed.";

        // Check the real content, not only the name: the first bytes identify the file type
        var header = new byte[4];
        await using var stream = file.OpenReadStream();
        var read = await stream.ReadAtLeastAsync(header.AsMemory(), 4, throwOnEndOfStream: false);
        if (read < 4) return "the file is not a valid image.";

        var isJpeg = header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
        var isPng = header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47;

        var matches = ext == ".png" ? isPng : isJpeg;
        return matches ? null : "the file content does not match its type.";
    }
}