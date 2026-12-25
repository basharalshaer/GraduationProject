using System.Security.Cryptography;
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
    private const int MaxPhotosPerItem = 3;
    private const int MaxExtraItemsPerSection = 10;
    private const int MaxRepairCost = 1_000_000;          // K2: dinars; stops a typing mistake, not a real limit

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
    /// <remarks>Error codes: REPORT_NOT_STARTED, REPORT_ISSUED, NOT_IN_PROGRESS, UNKNOWN_SECTION, INVALID_RATING,
    /// DUPLICATE_SECTION, SECTION_HAS_ITEMS.</remarks>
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
        var types = (await SectionTypesOfAsync(report)).ToDictionary(t => t.Id);
        var withItems = await Db.ReportItems
            .Where(i => i.ReportSection.ReportId == report.Id)
            .Select(i => i.ReportSection.SectionTypeId)
            .Distinct()
            .ToListAsync();
        var parsed = new List<(Guid TypeId, SectionRating? Rating, string? Notes)>();
        var seen = new HashSet<Guid>();

        foreach (var item in req.Sections ?? new List<SaveReportSectionItem>())
        {
            var typeId = item.SectionTypeId!.Value;
            if (!types.ContainsKey(typeId))
                return BadRequest(new { message = $"Unknown section '{typeId}'.", code = "UNKNOWN_SECTION" });
            if (!seen.Add(typeId))
                return BadRequest(new { message = "A section appears twice.", code = "DUPLICATE_SECTION" });
            var notes = string.IsNullOrWhiteSpace(item.Notes) ? null : item.Notes.Trim();

            // Checklist items decide the rating of their section; only its notes are set here
            if (withItems.Contains(typeId))
            {
                if (!string.IsNullOrWhiteSpace(item.Rating))
                    return BadRequest(new
                    {
                        message = "This section is rated by its checklist items.",
                        code = "SECTION_HAS_ITEMS"
                    });
                parsed.Add((typeId, null, notes));
                continue;
            }

            if (!Enum.TryParse<SectionRating>(item.Rating, ignoreCase: true, out var rating) || !Enum.IsDefined(rating)
                || rating == SectionRating.NotApplicable)
                return BadRequest(new
                {
                    message = $"Unknown rating '{item.Rating}'. Use Ok, NeedsMaintenance or Bad.",
                    code = "INVALID_RATING"
                });

            parsed.Add((typeId, rating, notes));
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
            if (rating is not null) section.Rating = rating;
            section.Notes = notes;
            DropCostWithoutProblem(section);
        }

        // 3) The summary changes only when it's sent
        if (req.Summary is not null)
            report.Summary = string.IsNullOrWhiteSpace(req.Summary) ? null : req.Summary.Trim();

        await Db.SaveChangesAsync();
        return Ok(await BuildDtoAsync(report));
    }
    /// <summary>Saves one checklist item or extra problem (rating + notes). Returns the whole report.</summary>
    /// <remarks>
    /// The section's rating follows its items: the worst one wins, and «غير موجود» only when every item is.
    /// Error codes: REPORT_NOT_STARTED, REPORT_ISSUED, NOT_IN_PROGRESS, UNKNOWN_SECTION, UNKNOWN_ITEM,
    /// INVALID_RATING, NAME_REQUIRED, DUPLICATE_ITEM, TOO_MANY_ITEMS.
    /// </remarks>
    [HttpPut("sections/{sectionTypeId:guid}/items")]
    public async Task<IActionResult> SaveItem(Guid bookingId, Guid sectionTypeId, SaveReportItemRequest req)
    {
        var (report, error) = await FindDraftAsync(bookingId);
        if (error is not null) return error;

        if ((await SectionTypesOfAsync(report!)).All(t => t.Id != sectionTypeId))
            return BadRequest(new { message = $"Unknown section '{sectionTypeId}'.", code = "UNKNOWN_SECTION" });

        ItemRating? rating = null;
        if (!string.IsNullOrWhiteSpace(req.Rating))
        {
            if (!Enum.TryParse<ItemRating>(req.Rating, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                return BadRequest(new
                {
                    message = $"Unknown rating '{req.Rating}'. Use Ok, NeedsMaintenance, Bad or NotApplicable.",
                    code = "INVALID_RATING"
                });
            rating = parsed;
        }

        var itemTypes = await Db.SectionItemTypes.AsNoTracking()
            .Where(i => i.SectionTypeId == sectionTypeId).ToListAsync();
        if (req.ItemTypeId is not null && itemTypes.All(i => i.Id != req.ItemTypeId))
            return NotFound(new { message = "This item is not part of the section.", code = "UNKNOWN_ITEM" });

        var name = string.IsNullOrWhiteSpace(req.Name) ? null : req.Name.Trim();
        if (req.ItemTypeId is null && req.ItemId is null && name is null)
            return BadRequest(new { message = "Write the name of the problem.", code = "NAME_REQUIRED" });

        var notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim();

        // Quick clicks can save two items of a new section at once: the unique index refuses the
        // second insert, so read again and retry.
        for (var attempt = 0; ; attempt++)
        {
            var section = report!.Sections.FirstOrDefault(s => s.SectionTypeId == sectionTypeId);
            if (section is null)
            {
                section = new ReportSection { Id = Guid.NewGuid(), ReportId = report.Id, SectionTypeId = sectionTypeId };
                Db.ReportSections.Add(section);
            }
            var items = await Db.ReportItems.Where(i => i.ReportSectionId == section.Id).ToListAsync();

            var item = req.ItemTypeId is not null ? items.FirstOrDefault(i => i.ItemTypeId == req.ItemTypeId)
                : req.ItemId is not null ? items.FirstOrDefault(i => i.Id == req.ItemId)
                : null;
            if (req.ItemTypeId is null && req.ItemId is not null && item is null)
                return NotFound(new { message = "Item not found.", code = "UNKNOWN_ITEM" });

            // An extra problem: a new one needs room, and its name must be new in the section
            var isExtra = req.ItemTypeId is null && (item is null || item.ItemTypeId is null);
            if (isExtra && name is not null && items.Any(i => i != item && i.CustomName == name))
                return Conflict(new { message = "This problem is already in the section.", code = "DUPLICATE_ITEM" });
            if (isExtra && item is null && items.Count(i => i.ItemTypeId is null) >= MaxExtraItemsPerSection)
                return Conflict(new
                {
                    message = $"A section can have up to {MaxExtraItemsPerSection} extra problems.",
                    code = "TOO_MANY_ITEMS"
                });

            if (item is null)
            {
                item = new ReportItem
                {
                    Id = Guid.NewGuid(),
                    ReportSectionId = section.Id,
                    ItemTypeId = req.ItemTypeId,
                    CustomName = req.ItemTypeId is null ? name : null,
                    CreatedAt = DateTime.UtcNow
                };
                Db.ReportItems.Add(item);
                items.Add(item);
            }
            else if (isExtra && name is not null)
            {
                item.CustomName = name;
            }
            item.Rating = rating;
            item.Notes = notes;
            section.Rating = DeriveRating(itemTypes, items);
            DropCostWithoutProblem(section);

            try
            {
                await Db.SaveChangesAsync();
                return Ok(await BuildDtoAsync(report));
            }
            catch (DbUpdateException) when (attempt < 3)
            {
                Db.ChangeTracker.Clear();
                report = await LoadReportAsync(bookingId, track: true);
            }
        }
    }

    /// <summary>Deletes an extra problem and its photos. A checklist item can't be deleted (clear its rating).</summary>
    /// <remarks>Error codes: REPORT_NOT_STARTED, REPORT_ISSUED, NOT_IN_PROGRESS, UNKNOWN_ITEM, ITEM_NOT_CUSTOM.</remarks>
    [HttpDelete("items/{itemId:guid}")]
    public async Task<IActionResult> DeleteItem(Guid bookingId, Guid itemId)
    {
        var (report, error) = await FindDraftAsync(bookingId);
        if (error is not null) return error;

        var item = await Db.ReportItems
            .FirstOrDefaultAsync(i => i.Id == itemId && i.ReportSection.ReportId == report!.Id);
        if (item is null) return NotFound(new { message = "Item not found.", code = "UNKNOWN_ITEM" });
        if (item.ItemTypeId is not null)
            return BadRequest(new { message = "A checklist item can't be deleted.", code = "ITEM_NOT_CUSTOM" });

        var section = report!.Sections.First(s => s.Id == item.ReportSectionId);
        var photos = section.Photos.Where(p => p.ReportItemId == item.Id).ToList();
        var itemTypes = await Db.SectionItemTypes.AsNoTracking()
            .Where(i => i.SectionTypeId == section.SectionTypeId).ToListAsync();
        var rest = await Db.ReportItems.AsNoTracking()
            .Where(i => i.ReportSectionId == section.Id && i.Id != item.Id).ToListAsync();

        Db.ReportPhotos.RemoveRange(photos);
        Db.ReportItems.Remove(item);
        section.Rating = DeriveRating(itemTypes, rest);
        DropCostWithoutProblem(section);
        await Db.SaveChangesAsync();
        foreach (var photo in photos) _files.DeleteFile(photo.FileUrl);   // only after the rows are gone

        return Ok(await BuildDtoAsync(report));
    }

    /// <summary>Saves the engineer's rough repair cost of a section that has a problem. Returns the whole report.</summary>
    /// <remarks>
    /// Optional, in whole dinars. Send both min and max, or neither to remove it. It is removed by itself when the
    /// section has no problem any more, and it never changes the score.
    /// Error codes: REPORT_NOT_STARTED, REPORT_ISSUED, NOT_IN_PROGRESS, UNKNOWN_SECTION, INVALID_COST, SECTION_HAS_NO_PROBLEM.
    /// </remarks>
    [HttpPut("sections/{sectionTypeId:guid}/repair-cost")]
    public async Task<IActionResult> SaveRepairCost(Guid bookingId, Guid sectionTypeId, SaveRepairCostRequest req)
    {
        var (report, error) = await FindDraftAsync(bookingId);
        if (error is not null) return error;

        if ((await SectionTypesOfAsync(report!)).All(t => t.Id != sectionTypeId))
            return BadRequest(new { message = $"Unknown section '{sectionTypeId}'.", code = "UNKNOWN_SECTION" });

        var clearing = req.Min is null && req.Max is null;
        if (!clearing && (req.Min is null || req.Max is null
            || req.Min < 1 || req.Max > MaxRepairCost || req.Min > req.Max))
            return BadRequest(new
            {
                message = $"Send both min and max, from 1 to {MaxRepairCost} dinars, with min not above max.",
                code = "INVALID_COST"
            });

        var section = report!.Sections.FirstOrDefault(s => s.SectionTypeId == sectionTypeId);
        if (!clearing && !HasProblem(section?.Rating))
            return Conflict(new
            {
                message = "Only a section that needs maintenance or is bad can have a repair cost.",
                code = "SECTION_HAS_NO_PROBLEM"
            });

        if (section is not null)
        {
            section.RepairCostMin = req.Min;
            section.RepairCostMax = req.Max;
            await Db.SaveChangesAsync();
        }
        return Ok(await BuildDtoAsync(report));
    }

    /// <summary>Uploads a photo (JPG or PNG, up to 5 MB) to a saved section, or to one of its saved items.</summary>
    /// <remarks>Error codes: REPORT_NOT_STARTED, REPORT_ISSUED, NOT_IN_PROGRESS, SECTION_NOT_SAVED,
    /// UNKNOWN_ITEM, TOO_MANY_PHOTOS, EMPTY_FILE, FILE_TOO_LARGE, NOT_AN_IMAGE.</remarks>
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
        if (form.ItemId is not null
            && !await Db.ReportItems.AnyAsync(i => i.Id == form.ItemId && i.ReportSectionId == section.Id))
            return NotFound(new { message = "Item not found.", code = "UNKNOWN_ITEM" });

        // Counted separately: the section's own photos, and each item's photos
        var maxPhotos = form.ItemId is null ? MaxPhotosPerSection : MaxPhotosPerItem;
        if (section.Photos.Count(p => p.ReportItemId == form.ItemId) >= maxPhotos)
            return Conflict(new
            {
                message = $"A {(form.ItemId is null ? "section" : "item")} can have up to {maxPhotos} photos.",
                code = "TOO_MANY_PHOTOS"
            });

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
            ReportItemId = form.ItemId,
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
    /// With checklist items: every item rated, a note on every item that needs maintenance or is bad,
    /// at least one item that applies, and a summary.
    /// Error codes: REPORT_NOT_STARTED, REPORT_ISSUED, NOT_IN_PROGRESS, REPORT_INCOMPLETE (with "missing"),
    /// OFFICE_SEAL_MISSING.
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
        var types = await SectionTypesOfAsync(report);
        var itemTypes = await Db.SectionItemTypes.AsNoTracking().OrderBy(i => i.SortOrder).ToListAsync();
        var items = await Db.ReportItems.AsNoTracking()
            .Where(i => i.ReportSection.ReportId == report.Id)
            .OrderBy(i => i.CreatedAt).ThenBy(i => i.Id)
            .ToListAsync();
        ApplyItemRatings(report, itemTypes, items);   // saved with the report below
        foreach (var section in report.Sections) DropCostWithoutProblem(section);
        var missing = FindMissing(types, itemTypes, report, items);

        if (missing.Count > 0)
            return Conflict(new { message = "The report is not complete yet.", code = "REPORT_INCOMPLETE", missing });

        // 1b) S2: the office seal is printed on the report. Copy it now, so changing or deleting
        //     the office seal later never changes this issued report.
        var officeSeal = await Db.Offices.AsNoTracking()
            .Where(o => o.Id == booking.OfficeId)
            .Select(o => o.SealUrl)
            .FirstOrDefaultAsync();
        var sealCopy = officeSeal is null ? null : _files.CopyFile(officeSeal, $"reports/{report.Id}/seal");
        if (sealCopy is null)
            return Conflict(new
            {
                message = "The office has no seal. Ask the office to upload its seal, then issue the report.",
                code = "OFFICE_SEAL_MISSING"
            });
        report.SealUrl = sealCopy;

        // 2) Lock the report with its final score
        var now = DateTime.UtcNow;
        report.OverallScore = ReportScoring.Calculate(report.Sections
            .Select(s => (types.First(t => t.Id == s.SectionTypeId).Weight, s.Rating)));
        report.Status = ReportStatus.Issued;
        report.IssuedAt = now;
        report.VerifyToken = RandomNumberGenerator.GetHexString(32, lowercase: true);   // V1: 128 random bits for the QR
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
        try
        {
            await Db.SaveChangesAsync();
        }
        catch
        {
            _files.DeleteFile(sealCopy);   // the report wasn't issued: don't leave the copy behind
            throw;
        }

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

    /// My draft report of an inspection that is in progress (tracked), or the refusal to return.
    private async Task<(InspectionReport? Report, IActionResult? Error)> FindDraftAsync(Guid bookingId)
    {
        var me = await GetMyEngineerAsync();
        if (me is null) return (null, EngineerInactive());

        var booking = await FindMyBookingAsync(bookingId, me.Id);
        if (booking is null) return (null, NotFound(new { message = "Inspection not found." }));

        var report = await LoadReportAsync(bookingId, track: true);
        if (report is null)
            return (null, NotFound(new { message = "The report hasn't been started yet.", code = "REPORT_NOT_STARTED" }));
        if (report.Status == ReportStatus.Issued)
            return (null, Conflict(new { message = "An issued report can't be changed.", code = "REPORT_ISSUED" }));
        if (booking.Status != BookingStatus.InProgress)
            return (null, Conflict(new { message = $"The inspection is {booking.Status}.", code = "NOT_IN_PROGRESS" }));

        return (report, null);
    }

    /// A section's rating from its items. The worst one wins; «غير موجود» needs every item (the whole
    /// checklist and the extra problems) to be so; otherwise the section isn't rated yet.
    private static SectionRating? DeriveRating(IEnumerable<SectionItemType> itemTypes, List<ReportItem> items)
    {
        if (items.Any(i => i.Rating == ItemRating.Bad)) return SectionRating.Bad;
        if (items.Any(i => i.Rating == ItemRating.NeedsMaintenance)) return SectionRating.NeedsMaintenance;
        if (items.Any(i => i.Rating == ItemRating.Ok)) return SectionRating.Ok;

        var allNotApplicable = items.All(i => i.Rating == ItemRating.NotApplicable)
            && itemTypes.All(t => items.Any(i => i.ItemTypeId == t.Id));
        return allNotApplicable ? SectionRating.NotApplicable : null;
    }

    private static bool HasProblem(SectionRating? rating) =>
        rating is SectionRating.NeedsMaintenance or SectionRating.Bad;

    /// K2: a repair cost only makes sense beside a problem.
    private static void DropCostWithoutProblem(ReportSection section)
    {
        if (HasProblem(section.Rating)) return;
        section.RepairCostMin = null;
        section.RepairCostMax = null;
    }

    /// Sections that have items take their rating from them.
    private static void ApplyItemRatings(InspectionReport report, List<SectionItemType> itemTypes, List<ReportItem> items)
    {
        foreach (var section in report.Sections)
        {
            var own = items.Where(i => i.ReportSectionId == section.Id).ToList();
            if (own.Count > 0)
                section.Rating = DeriveRating(itemTypes.Where(t => t.SectionTypeId == section.SectionTypeId), own);
        }
    }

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

    /// L2: the sections this report has (land or building).
    private async Task<List<SectionType>> SectionTypesOfAsync(InspectionReport report)
    {
        var propertyType = await Db.Bookings.AsNoTracking()
            .Where(b => b.Id == report.BookingId)
            .Select(b => b.Property.Type)
            .FirstAsync();
        return await ReportSectionTypes.ForReportAsync(Db, propertyType,
            report.Sections.Select(s => s.SectionTypeId).ToList());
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
        var types = await SectionTypesOfAsync(report);
        var itemTypes = await Db.SectionItemTypes.AsNoTracking().OrderBy(i => i.SortOrder).ToListAsync();
        var savedItems = await Db.ReportItems.AsNoTracking()
            .Where(i => i.ReportSection.ReportId == report.Id)
            .OrderBy(i => i.CreatedAt).ThenBy(i => i.Id)
            .ToListAsync();
        var isDraft = report.Status == ReportStatus.Draft;

        if (isDraft) ApplyItemRatings(report, itemTypes, savedItems);
        var byType = report.Sections.ToDictionary(s => s.SectionTypeId);
        var rated = report.Sections
            .Where(s => types.Any(t => t.Id == s.SectionTypeId))
            .Select(s => (types.First(t => t.Id == s.SectionTypeId).Weight, s.Rating));
        var missing = FindMissing(types, itemTypes, report, savedItems);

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
            IsLand = types.Any(t => t.ForLand),
            Sections = types.Select(t =>
            {
                byType.TryGetValue(t.Id, out var s);
                return new ReportSectionDto
                {
                    SectionTypeId = t.Id,
                    NameAr = t.NameAr,
                    Weight = t.Weight,
                    SortOrder = t.SortOrder,
                    Rating = s?.Rating?.ToString(),
                    Notes = s?.Notes,
                    RepairCostMin = s?.RepairCostMin,
                    RepairCostMax = s?.RepairCostMax,
                    Photos = s is null ? new() : ReportItemMapper.Photos(s.Photos),
                    Items = ReportItemMapper.Items(t.Id, s, itemTypes, savedItems, withUnsaved: isDraft)
                };
            }).ToList()
        };
    }

    /// What is still missing before the report can be issued (the live report shows it, Issue refuses
    /// while anything is missing). A report with no items at all follows the section rule.
    private static List<string> FindMissing(List<SectionType> types, List<SectionItemType> itemTypes,
        InspectionReport report, List<ReportItem> items) => items.Count == 0
            ? FindMissingSections(types, report.Sections, report.Summary)
            : FindMissingItems(types, itemTypes, report, items);

    /// The checklist rule:
    /// - an item that isn't rated              -> "ITEM:section/item"
    /// - a problem item without a note         -> "ITEM_NOTES:section/item"
    /// - every item of every section is «غير موجود» -> "NOTHING_APPLICABLE"
    /// - no summary                            -> "SUMMARY"
    private static List<string> FindMissingItems(List<SectionType> types, List<SectionItemType> itemTypes,
        InspectionReport report, List<ReportItem> items)
    {
        var missing = new List<string>();
        var applies = false;
        foreach (var t in types)
        {
            var section = report.Sections.FirstOrDefault(x => x.SectionTypeId == t.Id);
            var own = items.Where(i => i.ReportSectionId == section?.Id).ToList();
            var rows = itemTypes.Where(x => x.SectionTypeId == t.Id)
                .Select(x => (Name: x.NameAr, Item: own.FirstOrDefault(i => i.ItemTypeId == x.Id)))
                .Concat(own.Where(i => i.ItemTypeId is null)
                    .Select(i => (Name: i.CustomName ?? string.Empty, Item: (ReportItem?)i)));

            foreach (var (name, item) in rows)
            {
                if (item?.Rating is not { } rating) { missing.Add($"ITEM:{t.NameAr}/{name}"); continue; }
                if (rating == ItemRating.NotApplicable) continue;
                applies = true;
                if (rating != ItemRating.Ok && string.IsNullOrWhiteSpace(item.Notes))
                    missing.Add($"ITEM_NOTES:{t.NameAr}/{name}");
            }
        }
        if (!applies && missing.Count == 0) missing.Add("NOTHING_APPLICABLE");
        if (string.IsNullOrWhiteSpace(report.Summary)) missing.Add("SUMMARY");
        return missing;
    }

    /// The section rule, for a report without checklist items:
    /// - a section that isn't rated  -> its Arabic name
    /// - a problem without a note     -> "NOTES:" + its Arabic name
    /// - no summary                   -> "SUMMARY"
    private static List<string> FindMissingSections(IEnumerable<SectionType> types,
        IEnumerable<ReportSection> sections, string? summary)
    {
        var missing = new List<string>();
        foreach (var t in types)
        {
            var s = sections.FirstOrDefault(x => x.SectionTypeId == t.Id);
            if (s?.Rating is null) missing.Add(t.NameAr);
            else if (s.Rating is SectionRating.NeedsMaintenance or SectionRating.Bad && string.IsNullOrWhiteSpace(s.Notes))
                missing.Add($"NOTES:{t.NameAr}");          // a problem must be explained
        }
        if (string.IsNullOrWhiteSpace(summary)) missing.Add("SUMMARY");
        return missing;
    }
}