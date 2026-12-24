using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Admin;

/// AD3: the admin reviews the applications of maintenance companies that want to advertise.
[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/admin/ad-requests")]
public class AdminAdRequestsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IFileStorage _files;
    private readonly IAppEmailSender _email;
    private readonly ILogger<AdminAdRequestsController> _log;

    public AdminAdRequestsController(AppDbContext db, IFileStorage files, IAppEmailSender email,
        ILogger<AdminAdRequestsController> log)
    {
        _db = db;
        _files = files;
        _email = email;
        _log = log;
    }

    private Guid AdminId =>
        Guid.Parse(User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // GET api/admin/ad-requests?status=Pending&search=...&page=1&pageSize=20
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? search,
                                          [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var q = _db.AdRequests.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<AdRequestStatus>(status, ignoreCase: true, out var st) || !Enum.IsDefined(st))
                return BadRequest(new { message = "Unknown status. Use Pending, Approved or Rejected.", code = "INVALID_STATUS" });
            q = q.Where(r => r.Status == st);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(r => r.ReferenceNo.Contains(s) || r.CompanyName.Contains(s) || r.Email.Contains(s));
        }

        var total = await q.CountAsync();

        var items = await q
            .OrderBy(r => r.Status == AdRequestStatus.Pending ? 0 : 1)
            .ThenBy(r => r.CreatedAt)                        // oldest waiting request first
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new AdminAdRequestListItem
            {
                Id = r.Id,
                ReferenceNo = r.ReferenceNo,
                CompanyName = r.CompanyName,
                Email = r.Email,
                Status = r.Status.ToString(),
                SubmittedAt = r.CreatedAt
            })
            .ToListAsync();

        // Tab numbers ignore the filters, like the office requests page
        var raw = await _db.AdRequests.AsNoTracking()
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync();
        var counts = Enum.GetValues<AdRequestStatus>().ToDictionary(
            s => s.ToString(), s => raw.FirstOrDefault(x => x.Status == s)?.Count ?? 0);

        return Ok(new AdminAdRequestListResponse
        {
            Total = total,
            Page = page,
            PageSize = pageSize,
            Counts = counts,
            Items = items
        });
    }

    // GET api/admin/ad-requests/{id}
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Details(Guid id)
    {
        var r = await _db.AdRequests.AsNoTracking()
            .Include(x => x.ReviewedByUser)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound(new { message = "Request not found.", code = "NOT_FOUND" });

        return Ok(new AdminAdRequestDetails
        {
            Id = r.Id,
            ReferenceNo = r.ReferenceNo,
            Status = r.Status.ToString(),
            CompanyName = r.CompanyName,
            ContactName = r.ContactName,
            Email = r.Email,
            Phone = r.Phone,
            WebsiteUrl = r.WebsiteUrl,
            Description = r.Description,
            SubmittedAt = r.CreatedAt,
            AdminNotes = r.AdminNotes,
            ReviewedAt = r.ReviewedAt,
            ReviewedBy = r.ReviewedByUser?.FullName,
            CanReview = r.Status == AdRequestStatus.Pending
        });
    }

    // GET api/admin/ad-requests/{id}/image  (admin only: Uploads/ is private)
    [HttpGet("{id:guid}/image")]
    public async Task<IActionResult> Image(Guid id)
    {
        var imagePath = await _db.AdRequests.AsNoTracking()
            .Where(r => r.Id == id).Select(r => r.ImagePath).FirstOrDefaultAsync();
        if (imagePath is null) return NotFound(new { message = "Request not found.", code = "NOT_FOUND" });

        var path = _files.ResolvePath(imagePath);
        if (path is null) return NotFound(new { message = "The image is missing on the server.", code = "IMAGE_MISSING" });

        var contentType = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => "application/octet-stream"
        };

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return PhysicalFile(path, contentType);
    }

    // POST api/admin/ad-requests/{id}/reject   { "reason": "..." }
    [HttpPost("{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, ReasonBody body)
    {
        var request = await _db.AdRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (request is null) return NotFound(new { message = "Request not found.", code = "NOT_FOUND" });
        if (request.Status != AdRequestStatus.Pending)
            return Conflict(NotPending(request.Status));

        var reason = body.Reason.Trim();
        var adminId = AdminId;
        Guid? reviewer = adminId;
        DateTime? now = DateTime.UtcNow;

        await using (var tx = await _db.Database.BeginTransactionAsync())
        {
            // Only a row that is still pending: two admins at the same moment can't both succeed
            var changed = await _db.AdRequests
                .Where(r => r.Id == id && r.Status == AdRequestStatus.Pending)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, AdRequestStatus.Rejected)
                    .SetProperty(r => r.ReviewedByUserId, reviewer)
                    .SetProperty(r => r.ReviewedAt, now)
                    .SetProperty(r => r.AdminNotes, reason));
            if (changed == 0)
                return Conflict(NotPending(AdRequestStatus.Rejected));

            _db.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                ActorUserId = adminId,
                Action = "AdRequestRejected",
                NewValue = $"{request.ReferenceNo}: {reason}",
                CreatedAt = DateTime.UtcNow
            });
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        // After saving: a failed email never undoes the decision
        var emailSent = await TrySendAsync(request.Email, "نتيجة طلب الإعلان في تفقّد",
            $"أهلاً {request.ContactName}،{Environment.NewLine}" +
            $"نأسف، لم نتمكن من قبول إعلان {request.CompanyName} (رقم الطلب {request.ReferenceNo}).{Environment.NewLine}" +
            $"السبب: {reason}{Environment.NewLine}" +
            "يمكنك تقديم طلب جديد بعد معالجة السبب.");

        return Ok(new
        {
            emailSent,
            message = emailSent ? "Rejected. The company was emailed." : "Rejected, but the email could not be sent."
        });
    }

    private static object NotPending(AdRequestStatus current) => new
    {
        message = $"Only pending requests can be reviewed. This one is {current}.",
        code = "NOT_PENDING"
    };

    private async Task<bool> TrySendAsync(string to, string subject, string body)
    {
        try { await _email.SendAsync(to, subject, body); return true; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Could not send email to {Email}", to);
            return false;
        }
    }
}