using Microsoft.AspNetCore.RateLimiting;
using Tafaqqad.Api.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Engineers;

[Route("api/engineer/inspections/{bookingId:guid}/report")]
public class EngineerReportController : EngineerApiController
{
    private const long MaxPhotoBytes = 5 * 1024 * 1024;   // 5 MB
    private const int MaxPhotosPerSection = 6;

    private readonly IFileStorage _files;
    private readonly IAppEmailSender _email;
    private readonly IReportPdfService _pdf;   // C1c
    private readonly IReportExplainer _explainer;      // E1
    private readonly IAiExplanationQueue _aiQueue;     // E1
    private readonly ILogger<EngineerReportController> _logger;

    public EngineerReportController(AppDbContext db, IFileStorage files, IAppEmailSender email,
        IReportPdfService pdf, IReportExplainer explainer, IAiExplanationQueue aiQueue,
        ILogger<EngineerReportController> logger) : base(db)
    {
        _explainer = explainer;
        _aiQueue = aiQueue;
        _files = files;
        _email = email;
        _pdf = pdf;
        _logger = logger;
    }

    /// <summary>The report of one of my inspections (draft or issued).</summary>
    /// <remarks>Error codes: REPORT_NOT_STARTED.</remarks>
    [HttpGet]
    public async Task<IActionResult> Get(Guid bookingId)
    {
        var me = await GetMyEngineerAsync();
        if (me is null) return EngineerInactive();

        var booking = await FindMyBookingAsync(bookingId, me.Id);
        if (booking is null) return NotFound(new { message = "Inspection not found." });

        var report = await LoadReportAsync(bookingId, track: false);
        if (report is null)
            return NotFound(new { message = "The report hasn't been started yet.", code = "REPORT_NOT_STARTED" });

        return Ok(await BuildDtoAsync(report));
    }

    /// <summary>Starts the draft report. Calling it again returns the same draft.</summary>
    /// <remarks>Error codes: NOT_IN_PROGRESS.</remarks>
    [HttpPost]
    public async Task<IActionResult> Create(Guid bookingId)
    {
        var me = await GetMyEngineerAsync();
        if (me is null) return EngineerInactive();

        var booking = await FindMyBookingAsync(bookingId, me.Id);
        if (booking is null) return NotFound(new { message = "Inspection not found." });

        var existing = await LoadReportAsync(bookingId, track: false);
        if (existing is not null) return Ok(await BuildDtoAsync(existing));

        if (booking.Status != BookingStatus.InProgress)
            return Conflict(new
            {
                message = $"Start the inspection first (it is {booking.Status}).",
                code = "NOT_IN_PROGRESS"
            });

        var report = await CreateDraftAsync(bookingId, me.Id);
        return StatusCode(StatusCodes.Status201Created, await BuildDtoAsync(report));
    }

    /// <summary>Saves the summary and/or some sections of the draft (rating + notes). Safe for autosave.</summary>
    /// <remarks>Error codes: REPORT_NOT_STARTED, REPORT_ISSUED, NOT_IN_PROGRESS, UNKNOWN_SECTION, INVALID_RATING, DUPLICATE_SECTION.</remarks>
    [HttpPut]
    public async Task<IActionResult> Save(Guid bookingId, SaveReportRequest req)
    {
        var me = await GetMyEngineerAsync();
        if (me is null) return EngineerInactive();

        var booking = await FindMyBookingAsync(bookingId, me.Id);
        if (booking is null) return NotFound(new { message = "Inspection not found." });

        var report = await LoadReportAsync(bookingId, track: true);
        if (report is null)
            return NotFound(new { message = "The report hasn't been started yet.", code = "REPORT_NOT_STARTED" });
        if (report.Status == ReportStatus.Issued)
            return Conflict(new { message = "An issued report can't be changed.", code = "REPORT_ISSUED" });
        if (booking.Status != BookingStatus.InProgress)
            return Conflict(new { message = $"The inspection is {booking.Status}.", code = "NOT_IN_PROGRESS" });

        // 1) Validate everything before changing anything
        var types = await Db.SectionTypes.AsNoTracking().ToDictionaryAsync(t => t.Id);
        var parsed = new List<(Guid TypeId, SectionRating Rating, string? Notes)>();
        var seen = new HashSet<Guid>();

        foreach (var item in req.Sections ?? new List<SaveReportSectionItem>())
        {
            var typeId = item.SectionTypeId!.Value;
            if (!types.ContainsKey(typeId))
                return BadRequest(new { message = $"Unknown section '{typeId}'.", code = "UNKNOWN_SECTION" });
            if (!seen.Add(typeId))
                return BadRequest(new { message = "A section appears twice.", code = "DUPLICATE_SECTION" });
            if (!Enum.TryParse<SectionRating>(item.Rating, ignoreCase: true, out var rating) || !Enum.IsDefined(rating))
                return BadRequest(new
                {
                    message = $"Unknown rating '{item.Rating}'. Use Ok, NeedsMaintenance or Bad.",
                    code = "INVALID_RATING"
                });

            parsed.Add((typeId, rating, string.IsNullOrWhiteSpace(item.Notes) ? null : item.Notes.Trim()));
        }

        // 2) Upsert the sections
        foreach (var (typeId, rating, notes) in parsed)
        {
            var section = report.Sections.FirstOrDefault(s => s.SectionTypeId == typeId);
            if (section is null)
            {
                section = new ReportSection { Id = Guid.NewGuid(), ReportId = report.Id, SectionTypeId = typeId };
                Db.ReportSections.Add(section);   // explicit Add = INSERT (a set Id via the collection is treated as an existing row)
            }
            section.Rating = rating;
            section.Notes = notes;
        }

        // 3) The summary changes only when it's sent
        if (req.Summary is not null)
            report.Summary = string.IsNullOrWhiteSpace(req.Summary) ? null : req.Summary.Trim();

        await Db.SaveChangesAsync();
        return Ok(await BuildDtoAsync(report));
    }
    /// <summary>Uploads a photo (JPG or PNG, up to 5 MB) to a section that is already rated.</summary>
    /// <remarks>Error codes: REPORT_NOT_STARTED, REPORT_ISSUED, NOT_IN_PROGRESS, SECTION_NOT_SAVED,
    /// TOO_MANY_PHOTOS, EMPTY_FILE, FILE_TOO_LARGE, NOT_AN_IMAGE.</remarks>
    [HttpPost("sections/{sectionTypeId:guid}/photos")]
    [EnableRateLimiting("photo-upload")]
    [RequestSizeLimit(MaxPhotoBytes + 64 * 1024)]   // the file + the form fields
    public async Task<IActionResult> UploadPhoto(Guid bookingId, Guid sectionTypeId, [FromForm] UploadReportPhotoForm form)
    {
        var me = await GetMyEngineerAsync();
        if (me is null) return EngineerInactive();

        var booking = await FindMyBookingAsync(bookingId, me.Id);
        if (booking is null) return NotFound(new { message = "Inspection not found." });

        var report = await LoadReportAsync(bookingId, track: true);
        if (report is null)
            return NotFound(new { message = "The report hasn't been started yet.", code = "REPORT_NOT_STARTED" });
        if (report.Status == ReportStatus.Issued)
            return Conflict(new { message = "An issued report can't be changed.", code = "REPORT_ISSUED" });
        if (booking.Status != BookingStatus.InProgress)
            return Conflict(new { message = $"The inspection is {booking.Status}.", code = "NOT_IN_PROGRESS" });

        var section = report.Sections.FirstOrDefault(s => s.SectionTypeId == sectionTypeId);
        if (section is null)
            return Conflict(new { message = "Rate this section before adding photos.", code = "SECTION_NOT_SAVED" });
        if (section.Photos.Count >= MaxPhotosPerSection)
            return Conflict(new { message = $"A section can have up to {MaxPhotosPerSection} photos.", code = "TOO_MANY_PHOTOS" });

        // Check the file itself: size, then the real type from its first bytes
        if (form.File.Length == 0)
            return BadRequest(new { message = "The file is empty.", code = "EMPTY_FILE" });
        if (form.File.Length > MaxPhotoBytes)
            return BadRequest(new { message = "The photo is larger than 5 MB.", code = "FILE_TOO_LARGE" });
        if (await FileSignature.DetectImageAsync(form.File) is null)
            return BadRequest(new { message = "Only JPG or PNG photos are allowed.", code = "NOT_AN_IMAGE" });

        // Private folder per report; we choose the file name, never the user
        var storedPath = await _files.SaveAsync(form.File, $"reports/{report.Id}");

        var photo = new ReportPhoto
        {
            Id = Guid.NewGuid(),
            ReportSectionId = section.Id,
            FileUrl = storedPath,                                   // relative path inside Uploads/
            Caption = string.IsNullOrWhiteSpace(form.Caption) ? null : form.Caption.Trim(),
            SortOrder = section.Photos.Count == 0 ? 1 : section.Photos.Max(p => p.SortOrder) + 1
        };
        Db.ReportPhotos.Add(photo);                                 // explicit Add = INSERT (see B6a fix)

        try
        {
            await Db.SaveChangesAsync();
        }
        catch
        {
            _files.DeleteFile(storedPath);                          // no orphan files on disk
            throw;
        }

        return StatusCode(StatusCodes.Status201Created, new ReportPhotoDto
        {
            Id = photo.Id,
            Url = $"/api/report-photos/{photo.Id}",
            Caption = photo.Caption,
            SortOrder = photo.SortOrder
        });
    }

    /// <summary>Deletes a photo from the draft (the database row and the file).</summary>
    /// <remarks>Error codes: REPORT_NOT_STARTED, REPORT_ISSUED.</remarks>
    [HttpDelete("photos/{photoId:guid}")]
    public async Task<IActionResult> DeletePhoto(Guid bookingId, Guid photoId)
    {
        var me = await GetMyEngineerAsync();
        if (me is null) return EngineerInactive();

        var booking = await FindMyBookingAsync(bookingId, me.Id);
        if (booking is null) return NotFound(new { message = "Inspection not found." });

        var report = await LoadReportAsync(bookingId, track: true);
        if (report is null)
            return NotFound(new { message = "The report hasn't been started yet.", code = "REPORT_NOT_STARTED" });
        if (report.Status == ReportStatus.Issued)
            return Conflict(new { message = "An issued report can't be changed.", code = "REPORT_ISSUED" });

        var photo = report.Sections.SelectMany(s => s.Photos).FirstOrDefault(p => p.Id == photoId);
        if (photo is null) return NotFound(new { message = "Photo not found." });

        Db.ReportPhotos.Remove(photo);
        await Db.SaveChangesAsync();
        _files.DeleteFile(photo.FileUrl);                           // only after the row is gone

        return NoContent();
    }
    /// <summary>Issues the report. Checks it is complete, locks it, stores the final score,
    /// completes the booking and releases the payment to the office. This can't be undone.</summary>
    /// <remarks>
    /// Complete = every section rated, a note on every section that isn't Ok, and a summary.
    /// Error codes: REPORT_NOT_STARTED, REPORT_ISSUED, NOT_IN_PROGRESS, REPORT_INCOMPLETE (with "missing").
    /// </remarks>
    [HttpPost("issue")]
    public async Task<IActionResult> Issue(Guid bookingId)
    {
        var me = await GetMyEngineerAsync();
        if (me is null) return EngineerInactive();

        // Tracked: the booking, its payment and the report all change in this one save
        var booking = await Db.Bookings
            .Include(b => b.Payment)
            .Include(b => b.Client)
            .FirstOrDefaultAsync(b => b.Id == bookingId && b.EngineerId == me.Id
                && (b.Status == BookingStatus.Paid || b.Status == BookingStatus.InProgress || b.Status == BookingStatus.Completed));
        if (booking is null) return NotFound(new { message = "Inspection not found." });

        var report = await LoadReportAsync(bookingId, track: true);
        if (report is null)
            return NotFound(new { message = "The report hasn't been started yet.", code = "REPORT_NOT_STARTED" });
        if (report.Status == ReportStatus.Issued)
            return Conflict(new { message = "This report is already issued.", code = "REPORT_ISSUED" });
        if (booking.Status != BookingStatus.InProgress)
            return Conflict(new { message = $"The inspection is {booking.Status}.", code = "NOT_IN_PROGRESS" });

        // 1) Is it complete? (same rule as the live report in BuildDtoAsync)
        var types = await Db.SectionTypes.AsNoTracking().OrderBy(t => t.SortOrder).ToListAsync();
        var missing = FindMissing(types, report.Sections, report.Summary);

        if (missing.Count > 0)
            return Conflict(new { message = "The report is not complete yet.", code = "REPORT_INCOMPLETE", missing });

        // 2) Lock the report with its final score
        var now = DateTime.UtcNow;
        report.OverallScore = ReportScoring.Calculate(report.Sections
            .Select(s => (types.First(t => t.Id == s.SectionTypeId).Weight, s.Rating)));
        report.Status = ReportStatus.Issued;
        report.IssuedAt = now;
        if (_explainer.IsEnabled) report.AiStatus = AiExplanationStatus.Pending;   // E1: explained in the background

        // 3) Complete the booking (history row included)
        BookingWorkflow.Move(Db, booking, BookingStatus.Completed, me.UserId, $"Report {report.ReportNo} issued");

        // 4) The office gets the money only now
        if (booking.Payment is { Status: PaymentStatus.Paid } payment)
        {
            payment.Status = PaymentStatus.Released;
            payment.ReleasedAt = now;
        }

        // 5) Shows in the office's activity
        Db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            ActorUserId = me.UserId,
            OfficeId = booking.OfficeId,
            Action = "ReportIssued",
            NewValue = $"{report.ReportNo}: {report.OverallScore}/100",
            CreatedAt = now
        });

        // All of the above together, or none of it. RowVersion stops a double issue.
        await Db.SaveChangesAsync();

        // E1: the explanation is made in the background; issuing never waits for it
        if (report.AiStatus == AiExplanationStatus.Pending)
        {
            // The worker builds the final PDF (with the explanation) and emails the client when it is done
            _aiQueue.Enqueue(report.Id, notifyClient: true);
        }
        else
        {
            // C1c: build the PDF now so the first download is instant. The report is already issued and
            // saved, so a failure here only logs; the download endpoint creates the file when asked.
            try
            {
                await _pdf.EnsurePdfAsync(report.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not create the PDF of report {ReportNo} at issue time", report.ReportNo);
            }

            try
            {
                await _email.SendAsync(booking.Client.Email, ReportMessages.ClientReadySubject,
                    ReportMessages.ClientReadyBody(booking.Client.FullName, report.ReportNo, report.OverallScore, withExplanation: false));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not email client about issued report {ReportNo}", report.ReportNo);
            }
        }

        return Ok(await BuildDtoAsync(report));
    }

    /// <summary>Asks for the AI explanation of an issued report again, when there is none or it failed.</summary>
    /// <remarks>
    /// Returns 202 with aiStatus Pending; the explanation is made in the background.
    /// Error codes: REPORT_NOT_STARTED, REPORT_NOT_ISSUED, AI_NOT_AVAILABLE (no key is set),
    /// AI_ALREADY_REQUESTED (it is pending or already done).
    /// </remarks>
    [HttpPost("ai-explanation")]
    public async Task<IActionResult> RequestAiExplanation(Guid bookingId)
    {
        var me = await GetMyEngineerAsync();
        if (me is null) return EngineerInactive();

        var booking = await FindMyBookingAsync(bookingId, me.Id);
        if (booking is null) return NotFound(new { message = "Inspection not found." });

        var report = await LoadReportAsync(bookingId, track: false);
        if (report is null)
            return NotFound(new { message = "The report hasn't been started yet.", code = "REPORT_NOT_STARTED" });
        if (report.Status != ReportStatus.Issued)
            return Conflict(new { message = "Only an issued report gets an explanation.", code = "REPORT_NOT_ISSUED" });
        if (!_explainer.IsEnabled)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "The AI explanation is not available right now.", code = "AI_NOT_AVAILABLE" });

        // Only None or Failed can start again. One update with the condition, so two clicks start it once.
        var changed = await Db.InspectionReports
            .Where(r => r.Id == report.Id && (r.AiStatus == AiExplanationStatus.None || r.AiStatus == AiExplanationStatus.Failed))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.AiStatus, AiExplanationStatus.Pending));
        if (changed == 0)
            return Conflict(new { message = "The explanation is already being made or is done.", code = "AI_ALREADY_REQUESTED" });

        _aiQueue.Enqueue(report.Id, notifyClient: false);   // the client was emailed when it was issued
        return Accepted(new { aiStatus = AiExplanationStatus.Pending.ToString() });
    }

    // ---------- helpers ----------

    /// My booking, if it is confirmed work (Paid, InProgress or Completed).
    private Task<Booking?> FindMyBookingAsync(Guid bookingId, Guid engineerId) =>
        Db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bookingId && b.EngineerId == engineerId
            && (b.Status == BookingStatus.Paid || b.Status == BookingStatus.InProgress || b.Status == BookingStatus.Completed));

    private Task<InspectionReport?> LoadReportAsync(Guid bookingId, bool track)
    {
        var q = Db.InspectionReports.Include(r => r.Sections).ThenInclude(s => s.Photos).AsSplitQuery();
        if (!track) q = q.AsNoTracking();
        return q.FirstOrDefaultAsync(r => r.BookingId == bookingId);
    }

    /// RPT-YYYY-NNNN with a unique index + retry (same approach as REQ-YYYY-NNNN).
    private async Task<InspectionReport> CreateDraftAsync(Guid bookingId, Guid engineerId)
    {
        var prefix = $"RPT-{DateTime.UtcNow.Year}-";
        for (var attempt = 0; ; attempt++)
        {
            var count = await Db.InspectionReports.CountAsync(r => r.ReportNo.StartsWith(prefix));
            var report = new InspectionReport
            {
                Id = Guid.NewGuid(),
                BookingId = bookingId,
                EngineerId = engineerId,
                ReportNo = $"{prefix}{count + 1 + attempt:D4}",
                Status = ReportStatus.Draft
            };
            Db.InspectionReports.Add(report);

            try
            {
                await Db.SaveChangesAsync();
                return report;
            }
            catch (DbUpdateException) when (attempt < 3)
            {
                Db.Entry(report).State = EntityState.Detached;

                // Someone created this booking's report at the same moment: use theirs
                var theirs = await LoadReportAsync(bookingId, track: false);
                if (theirs is not null) return theirs;
            }
        }
    }

    private async Task<EngineerReportDto> BuildDtoAsync(InspectionReport report)
    {
        var types = await Db.SectionTypes.AsNoTracking().OrderBy(t => t.SortOrder).ToListAsync();
        var byType = report.Sections.ToDictionary(s => s.SectionTypeId);

        var rated = report.Sections
            .Where(s => types.Any(t => t.Id == s.SectionTypeId))
            .Select(s => (types.First(t => t.Id == s.SectionTypeId).Weight, s.Rating));

        var missing = FindMissing(types, report.Sections, report.Summary);

        var itemTypes = await Db.SectionItemTypes.AsNoTracking().OrderBy(i => i.SortOrder).ToListAsync();
        var savedItems = await Db.ReportItems.AsNoTracking()
            .Where(i => i.ReportSection.ReportId == report.Id)
            .OrderBy(i => i.CreatedAt).ThenBy(i => i.Id)
            .ToListAsync();
        var isDraft = report.Status == ReportStatus.Draft;

        return new EngineerReportDto
        {
            Id = report.Id,
            BookingId = report.BookingId,
            ReportNo = report.ReportNo,
            Status = report.Status.ToString(),
            Summary = report.Summary,
            Score = report.Status == ReportStatus.Issued ? report.OverallScore : ReportScoring.Calculate(rated),
            IsComplete = missing.Count == 0,
            Missing = missing,
            Sections = types.Select(t =>
            {
                byType.TryGetValue(t.Id, out var s);
                return new ReportSectionDto
                {
                    SectionTypeId = t.Id,
                    NameAr = t.NameAr,
                    Weight = t.Weight,
                    SortOrder = t.SortOrder,
                    Rating = s?.Rating.ToString(),
                    Notes = s?.Notes,
                    Photos = s is null ? new() : PhotoDtos(s.Photos),
                    Items = BuildItems(t.Id, s, itemTypes, savedItems, isDraft)
                };
            }).ToList()
        };
    }

    private static List<ReportPhotoDto> PhotoDtos(IEnumerable<ReportPhoto> photos) => photos
        .OrderBy(p => p.SortOrder)
        .Select(p => new ReportPhotoDto
        {
            Id = p.Id,
            Url = $"/api/report-photos/{p.Id}",
            Caption = p.Caption,
            SortOrder = p.SortOrder
        }).ToList();

    /// The items of one section: the checklist in its order, then the engineer's extra problems.
    /// A draft shows every checklist item; an issued report shows only the saved ones.
    private static List<ReportItemDto> BuildItems(Guid sectionTypeId, ReportSection? section,
        List<SectionItemType> itemTypes, List<ReportItem> savedItems, bool isDraft)
    {
        var saved = section is null
            ? new List<ReportItem>()
            : savedItems.Where(i => i.ReportSectionId == section.Id).ToList();

        ReportItemDto Map(ReportItem? item, SectionItemType? type) => new()
        {
            Id = item?.Id,
            ItemTypeId = type?.Id,
            NameAr = type?.NameAr ?? item?.CustomName ?? string.Empty,
            IsCustom = type is null,
            Rating = item?.Rating?.ToString(),
            Notes = item?.Notes,
            Photos = item is null ? new() : PhotoDtos(section!.Photos.Where(p => p.ReportItemId == item.Id))
        };

        var items = new List<ReportItemDto>();
        foreach (var type in itemTypes.Where(i => i.SectionTypeId == sectionTypeId))
        {
            var item = saved.FirstOrDefault(i => i.ItemTypeId == type.Id);
            if (item is not null || isDraft) items.Add(Map(item, type));
        }
        items.AddRange(saved.Where(i => i.ItemTypeId is null).Select(i => Map(i, null)));
        return items;
    }

    /// What is still missing before the report can be issued. One rule for the live report
    /// (GET/PUT, so the page can show it) and for Issue (which refuses while anything is missing):
    /// - a section that isn't rated  -> its Arabic name
    /// - a problem without a note     -> "NOTES:" + its Arabic name
    /// - no summary                   -> "SUMMARY"
    private static List<string> FindMissing(IEnumerable<SectionType> types,
        IEnumerable<ReportSection> sections, string? summary)
    {
        var missing = new List<string>();
        foreach (var t in types)
        {
            var s = sections.FirstOrDefault(x => x.SectionTypeId == t.Id);
            if (s is null) missing.Add(t.NameAr);
            else if (s.Rating != SectionRating.Ok && string.IsNullOrWhiteSpace(s.Notes))
                missing.Add($"NOTES:{t.NameAr}");          // a problem must be explained
        }
        if (string.IsNullOrWhiteSpace(summary)) missing.Add("SUMMARY");
        return missing;
    }
}