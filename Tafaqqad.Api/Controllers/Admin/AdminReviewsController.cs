using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Admin;

[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/admin/reviews")]
public class AdminReviewsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IAppEmailSender _email;
    private readonly ILogger<AdminReviewsController> _logger;

    public AdminReviewsController(AppDbContext db, IAppEmailSender email, ILogger<AdminReviewsController> logger)
    {
        _db = db;
        _email = email;
        _logger = logger;
    }

    private Guid AdminId =>
        Guid.Parse(User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>Hides the comment of a review (the stars stay). Used after an office reports an abusive comment.</summary>
    /// <remarks>
    /// The change, the admin and the reason are written to the audit log (action ReviewCommentHidden).
    /// The client and the office are emailed. The office email never names the client.
    /// Error codes: NO_COMMENT (nothing to hide, or already hidden).
    /// </remarks>
    /// <param name="id">The review id (the office sends it from its reviews list).</param>
    /// <param name="req">The reason (5 to 500 characters).</param>
    [HttpPost("{id:guid}/hide-comment")]
    public async Task<IActionResult> HideComment(Guid id, HideReviewCommentRequest req)
    {
        var review = await _db.Reviews.AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => new
            {
                r.Id,
                r.OfficeId,
                r.Rating,
                r.Comment,
                OfficeName = r.Office.Name,
                OfficeOwnerEmail = r.Office.OwnerUser.Email,
                OfficeOwnerName = r.Office.OwnerUser.FullName,
                ClientEmail = r.Client.Email,
                ClientName = r.Client.FullName
            })
            .FirstOrDefaultAsync();
        if (review is null) return NotFound(new { message = "Review not found." });

        if (string.IsNullOrEmpty(review.Comment))
            return Conflict(new { message = "This review has no comment to hide (it is empty or already hidden).", code = "NO_COMMENT" });

        var reason = req.Reason.Trim();

        await using (var tx = await _db.Database.BeginTransactionAsync())
        {
            // Only the row that still has a comment: two admins at the same moment can't both succeed
            var changed = await _db.Reviews
                .Where(r => r.Id == id && r.Comment != null)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Comment, (string?)null));
            if (changed == 0)
                return Conflict(new { message = "This review has no comment to hide (it is empty or already hidden).", code = "NO_COMMENT" });

            _db.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                ActorUserId = AdminId,
                OfficeId = review.OfficeId,
                Action = "ReviewCommentHidden",
                OldValue = review.Comment,                 // the removed text, kept for the record
                NewValue = $"{review.Id}: {reason}",       // review id, then the reason
                CreatedAt = DateTime.UtcNow
            });
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        // Tell both sides (after saving; a failed email never undoes the change)
        var clientEmailSent = await TrySendAsync(review.ClientEmail, "تم إخفاء تعليقك - تفقّد",
            $"مرحباً {review.ClientName}،{Environment.NewLine}" +
            $"أخفت إدارة المنصة تعليقك على مكتب {review.OfficeName} لمخالفته شروط الاستخدام.{Environment.NewLine}" +
            $"السبب: {reason}{Environment.NewLine}" +
            $"تقييمك بالنجوم ({review.Rating}/5) ما زال محفوظاً.");

        var officeEmailSent = await TrySendAsync(review.OfficeOwnerEmail, "تم إخفاء تعليق على مكتبكم - تفقّد",
            $"مرحباً {review.OfficeOwnerName}،{Environment.NewLine}" +
            $"بناءً على تواصلكم، أخفت إدارة المنصة التعليق في التقييم رقم {review.Id}.{Environment.NewLine}" +
            $"السبب: {reason}{Environment.NewLine}" +
            "تقييم النجوم لم يتغيّر.");

        return Ok(new
        {
            id = review.Id,
            officeId = review.OfficeId,
            rating = review.Rating,
            commentHidden = true,
            clientEmailSent,
            officeEmailSent,
            message = "The comment was hidden. The stars were kept."
        });
    }

    private async Task<bool> TrySendAsync(string to, string subject, string body)
    {
        try
        {
            await _email.SendAsync(to, subject, body);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not send email '{Subject}' to {To}", subject, to);
            return false;
        }
    }
}