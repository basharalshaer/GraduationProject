using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Controllers.Clients;

[Route("api/client/bookings")]
public class ClientBookingsController : ClientApiController
{
    private const int MinDaysAhead = 1;      // no same-day bookings: the office needs time to reply
    private const int MaxDaysAhead = 60;
    private const int MaxOpenBookings = 5;   // unpaid bookings a client may have at the same time
    private const int SlotLockTimeoutMs = 10_000;

    /// Bookings that are still waiting for the office or the client (not paid yet).
    private static readonly BookingStatus[] OpenStatuses =
    {
        BookingStatus.Requested, BookingStatus.Accepted,
        BookingStatus.PriceProposed, BookingStatus.PriceApproved
    };
    // PC1: the client may cancel until the inspection starts; a paid booking is refunded
    private static readonly BookingStatus[] ClientCancellable =
        OpenStatuses.Append(BookingStatus.Paid).ToArray();
    /// The tabs of the "My bookings" page, in display order. Each status belongs to exactly one tab.
    private static readonly (string Key, BookingStatus[] Statuses)[] Tabs =
    {
        ("awaiting-office", new[] { BookingStatus.Requested, BookingStatus.Accepted }),
        ("awaiting-me",     new[] { BookingStatus.PriceProposed, BookingStatus.PriceApproved }),
        ("in-progress",     new[] { BookingStatus.Paid, BookingStatus.InProgress }),
        ("completed",       new[] { BookingStatus.Completed }),
        ("closed",          new[] { BookingStatus.Rejected, BookingStatus.Cancelled })
    };

    private static string TabOf(BookingStatus status) =>
        Tabs.First(t => t.Statuses.Contains(status)).Key;

    /// An unpaid booking whose day has passed (Jordan calendar). Nothing can happen to it any more:
    /// the office can't accept it and the client can't approve or pay. It is worked out from the date
    /// (no status change, no background job): shown in the "closed" tab and not counted as open.
    internal static bool IsExpired(BookingStatus status, DateOnly date, DateOnly today) =>
        OpenStatuses.Contains(status) && date < today;

    /// The tab of a booking, taking expiry into account.
    private static string TabOf(BookingStatus status, DateOnly date, DateOnly today) =>
        IsExpired(status, date, today) ? "closed" : TabOf(status);

    /// The bookings of one tab, as a database query (the same rule as TabOf above).
    private static IQueryable<Booking> WhereTab(IQueryable<Booking> q, string key, DateOnly today)
    {
        var statuses = Tabs.First(t => t.Key == key).Statuses;
        if (key == "closed")
            return q.Where(b => statuses.Contains(b.Status)
                || (OpenStatuses.Contains(b.Status) && b.ScheduledDate < today));
        if (statuses.Any(s => OpenStatuses.Contains(s)))      // awaiting-office, awaiting-me
            return q.Where(b => statuses.Contains(b.Status) && b.ScheduledDate >= today);
        return q.Where(b => statuses.Contains(b.Status));
    }

    /// Payment methods a client may choose. "test-decline" makes the fake gateway refuse the
    /// payment, so it's allowed only while developing (to test the "declined" screen).
    private static readonly string[] PaymentMethods = { "card", "cliq" };
    private static readonly string[] DevPaymentMethods = { "card", "cliq", "test-decline" };

    private readonly IAppEmailSender _email;
    private readonly IPaymentGateway _payments;
    private readonly CommissionOptions _commission;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<ClientBookingsController> _logger;

    public ClientBookingsController(AppDbContext db, IAppEmailSender email,
        IPaymentGateway payments, IOptions<CommissionOptions> commission, IWebHostEnvironment env,
        ILogger<ClientBookingsController> logger) : base(db)
    {
        _email = email;
        _payments = payments;
        _commission = commission.Value;
        _env = env;
        _logger = logger;
    }

    /// <summary>Creates a booking request for an Active office.</summary>
    /// <remarks>
    /// The starting price is the office's price per m2 for the property type times the area, rounded to 2 decimals.
    /// The property is a new one (propertyType + property) or a saved one of this client (propertyId).
    /// Error codes: PROPERTY_NOT_FOUND, PRICE_NOT_FOUND (type unknown or not priced by this office), LOCATION_INCOMPLETE, INVALID_LOCATION_URL, LOCATION_REQUIRED, INVALID_TIME_SLOT, SLOT_CLOSED, DATE_TOO_SOON, DATE_TOO_FAR,
    /// OFFICE_CLOSED, TOO_MANY_OPEN_BOOKINGS, DUPLICATE_BOOKING, FULLY_BOOKED, SLOT_BUSY, ACCOUNT_NOT_ACTIVE.
    /// </remarks>
    [HttpPost]
    [EnableRateLimiting("create-booking")]
    public async Task<IActionResult> Create(CreateBookingRequest req)
    {
        var clientId = CurrentUserId;
        if (clientId is null) return Unauthorized();

        // The token can outlive a suspension, so check the account itself
        var client = await Db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == clientId);
        if (client is null || client.Status != UserStatus.Active)
            return StatusCode(StatusCodes.Status403Forbidden,
                new { message = "Your account is not active.", code = "ACCOUNT_NOT_ACTIVE" });

        // P2: booking again for a saved property. Someone else's property looks the same as an unknown one.
        Property? saved = null;
        if (req.PropertyId is Guid propertyId)
        {
            saved = await Db.Properties.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == propertyId && x.ClientId == clientId);
            if (saved is null)
                return NotFound(new { message = "Property not found.", code = "PROPERTY_NOT_FOUND" });
        }

        // From here on, a saved property goes through the same checks as a new one
        var p = saved is null ? req.Property! : InputOf(saved);
        if ((p.Lat is null) != (p.Lng is null))
            return BadRequest(new { message = "Send both latitude and longitude, or neither.", code = "LOCATION_INCOMPLETE" });

        // The optional map link: only well-known map sites. The server stores it and never opens it.
        string? locationUrl = null;
        if (!string.IsNullOrWhiteSpace(p.LocationUrl))
        {
            locationUrl = LocationLinks.Normalize(p.LocationUrl);
            if (locationUrl is null)
                return BadRequest(new { message = "The location link must be a Google Maps, Waze, Apple Maps or OpenStreetMap link.", code = "INVALID_LOCATION_URL" });
        }

        // The office and the engineer must be able to find the property: a pin or a link (or both) is required
        if (p.Lat is null && locationUrl is null)
            return BadRequest(new { message = "Send the property location: a pin on the map, a map link, or both.", code = "LOCATION_REQUIRED" });

        // 1) The office must be Active. Incomplete, Suspended or unknown all look the same.
        var office = await Db.Offices.AsNoTracking()
            .Include(o => o.OwnerUser)
            .FirstOrDefaultAsync(o => o.Id == req.OfficeId!.Value && o.Status == OfficeStatus.Active);
        if (office is null) return NotFound(new { message = "Office not found." });

        // 2) The office must price this property type
        if (!Enum.TryParse<PropertyType>(saved?.Type.ToString() ?? req.PropertyType, ignoreCase: true, out var propertyType) || !Enum.IsDefined(propertyType))
            return BadRequest(new { message = "This property type is not offered by this office.", code = "PRICE_NOT_FOUND" });
        var price = await Db.OfficePrices.AsNoTracking()
            .FirstOrDefaultAsync(x => x.PropertyType == propertyType && x.OfficeId == office.Id);
        if (price is null)
            return BadRequest(new { message = "This property type is not offered by this office.", code = "PRICE_NOT_FOUND" });
        // the starting price: price per m2 x area, 2 decimals (the server is the only place that calculates it)
        var initialPrice = Math.Round(price.PricePerM2 * p.AreaM2, 2, MidpointRounding.AwayFromZero);

        // 3) The date: from tomorrow (Jordan time) up to MaxDaysAhead
        var date = req.ScheduledDate!.Value;
        var today = JordanClock.Today;
        if (date < today.AddDays(MinDaysAhead))
            return BadRequest(new { message = "Choose a date from tomorrow onwards.", code = "DATE_TOO_SOON" });
        if (date > today.AddDays(MaxDaysAhead))
            return BadRequest(new { message = $"You can book up to {MaxDaysAhead} days ahead.", code = "DATE_TOO_FAR" });

        // Task 5: morning or afternoon (optional)
        BookingTimeSlot? timeSlot = null;
        if (!string.IsNullOrWhiteSpace(req.TimeSlot))
        {
            if (!Enum.TryParse<BookingTimeSlot>(req.TimeSlot, ignoreCase: true, out var chosen) || !Enum.IsDefined(chosen))
                return BadRequest(new { message = "The time slot must be Morning or Afternoon.", code = "INVALID_TIME_SLOT" });
            timeSlot = chosen;
        }

        // 4) The office must be open on that weekday, and in that part of the day
        var weekday = date.DayOfWeek;
        var hours = await Db.OfficeWorkingHours.AsNoTracking().FirstOrDefaultAsync(h =>
            h.OfficeId == office.Id && h.Weekday == weekday && !h.IsClosed);
        if (hours is null)
            return BadRequest(new { message = "The office is closed on this day.", code = "OFFICE_CLOSED" });
        if (timeSlot is not null && !TimeSlots.IsOpen(timeSlot.Value, hours.OpenTime, hours.CloseTime))
            return BadRequest(new { message = "The office is closed in this part of the day. Choose the other one.", code = "SLOT_CLOSED" });

        // 5) Limit unpaid bookings per client (expired ones, whose day has passed, don't count)
        var openCount = await Db.Bookings.CountAsync(b => b.ClientId == clientId
            && OpenStatuses.Contains(b.Status) && b.ScheduledDate >= today);
        if (openCount >= MaxOpenBookings)
            return Conflict(new
            {
                message = $"You already have {MaxOpenBookings} open requests. Finish or cancel one first.",
                code = "TOO_MANY_OPEN_BOOKINGS"
            });

        // 6) From here on, only one request at a time per office + day (see B1b)
        var now = DateTime.UtcNow;
        Property property;
        Booking booking;

        await using (var tx = await Db.Database.BeginTransactionAsync())
        {
            if (!await TryLockSlotAsync(office.Id, date))
                return Conflict(new { message = "Many people are booking this day right now. Please try again.", code = "SLOT_BUSY" });

            // Inside the lock, these counts can't change under our feet
            var duplicate = await Db.Bookings.AnyAsync(b => b.ClientId == clientId && b.OfficeId == office.Id
                && b.ScheduledDate == date && OpenStatuses.Contains(b.Status));
            if (duplicate)
                return Conflict(new { message = "You already have an open request with this office on this day.", code = "DUPLICATE_BOOKING" });

            var taken = await Db.Bookings.CountAsync(b => b.OfficeId == office.Id && b.ScheduledDate == date
                && b.Status != BookingStatus.Rejected && b.Status != BookingStatus.Cancelled);
            if (taken >= office.DailyCapacity)
                return Conflict(new { message = "The office is fully booked on this day. Choose another date.", code = "FULLY_BOOKED" });

            property = saved ?? new Property
            {
                Id = Guid.NewGuid(),
                ClientId = clientId.Value,
                Type = price.PropertyType,             // the type that was priced, so it always matches the price
                AreaM2 = Math.Round(p.AreaM2, 2),
                Floor = p.Floor,
                Bedrooms = p.Bedrooms,
                Bathrooms = p.Bathrooms,
                BuildingAge = p.BuildingAge,
                HasParking = p.HasParking,
                HasElevator = p.HasElevator,
                Address = p.Address.Trim(),
                Lat = p.Lat is null ? null : Math.Round(p.Lat.Value, 6),
                Lng = p.Lng is null ? null : Math.Round(p.Lng.Value, 6),
                LocationUrl = locationUrl
            };

            booking = new Booking
            {
                Id = Guid.NewGuid(),
                ClientId = clientId.Value,
                OfficeId = office.Id,
                PropertyId = property.Id,
                ScheduledDate = date,
                TimeSlot = timeSlot,
                Status = BookingStatus.Requested,
                InitialPrice = initialPrice,           // snapshot: later price changes don't affect it
                CreatedAt = now
            };

            if (saved is null) Db.Properties.Add(property);   // P2: a saved property already has its row
            Db.Bookings.Add(booking);
            Db.BookingStatusHistories.Add(new BookingStatusHistory
            {
                Id = Guid.NewGuid(),
                BookingId = booking.Id,
                FromStatus = null,                     // the very first entry
                ToStatus = BookingStatus.Requested,
                ChangedByUserId = clientId.Value,
                ChangedAt = now
            });

            await Db.SaveChangesAsync();
            await tx.CommitAsync();                    // releases the lock
        }                                              // any early return or error rolls back and releases it

        // 7) Tell the office (after saving; a failed email never undoes the booking)
        var emailSent = false;
        try
        {
            await _email.SendAsync(office.OwnerUser.Email, "طلب فحص جديد - تفقّد",
                $"مرحباً {office.OwnerUser.FullName}،{Environment.NewLine}" +
                $"وصلكم طلب فحص جديد من {client.FullName}.{Environment.NewLine}" +
                $"نوع العقار: {price.PropertyType}، الموعد: {TimeSlots.When(booking)}، العنوان: {property.Address}.{Environment.NewLine}" +
                "يرجى مراجعة الطلب من لوحة المكتب.");
            emailSent = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not email office {OfficeId} about booking {BookingId}", office.Id, booking.Id);
        }

        // 201 + a Location header pointing at GET api/client/bookings/{id}
        return CreatedAtAction(nameof(Details), new { id = booking.Id }, new CreateBookingResponse
        {
            Id = booking.Id,
            Status = booking.Status.ToString(),
            ScheduledDate = booking.ScheduledDate,
            TimeSlot = booking.TimeSlot?.ToString(),
            InitialPrice = booking.InitialPrice,
            PricePerM2 = price.PricePerM2,
            AreaM2 = p.AreaM2,
            OfficeName = office.Name,
            PropertyType = price.PropertyType.ToString(),
            EmailSent = emailSent,
            Message = "Your request was sent. The office will reply with the final price."
        });
    }

    /// P2: a saved property in the shape of the request, so Create has one path for both.
    private static BookingPropertyInput InputOf(Property p) => new()
    {
        AreaM2 = p.AreaM2,
        Floor = p.Floor,
        Bedrooms = p.Bedrooms,
        Bathrooms = p.Bathrooms,
        BuildingAge = p.BuildingAge,
        HasParking = p.HasParking,
        HasElevator = p.HasElevator,
        Address = p.Address,
        Lat = p.Lat,
        Lng = p.Lng,
        LocationUrl = p.LocationUrl
    };

    /// <summary> The client's own bookings, newest first, with counts per tab.</summary>
    /// <param name="tab">all (default), awaiting-office, awaiting-me, in-progress, completed or closed.</param>
    /// <param name="page">Page number, starting at 1.</param>
    /// <param name="pageSize">Items per page (1–50).</param>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? tab,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        var clientId = CurrentUserId;
        if (clientId is null) return Unauthorized();

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        var tabKey = string.IsNullOrWhiteSpace(tab) ? "all" : tab.Trim().ToLowerInvariant();
        var selected = Tabs.FirstOrDefault(t => t.Key == tabKey);
        if (tabKey != "all" && selected.Key is null)
            return BadRequest(new
            {
                message = $"Unknown tab '{tab}'. Use: all, {string.Join(", ", Tabs.Select(t => t.Key))}.",
                code = "UNKNOWN_TAB"
            });

        // Only this client's bookings - the id comes from the token
        var mine = Db.Bookings.AsNoTracking().Where(b => b.ClientId == clientId);
        var today = JordanClock.Today;

        // Badge numbers: one GROUP BY in the database (status + "is the day over?"),
        // then sum per tab in memory (at most 18 rows)
        var byStatus = await mine
            .GroupBy(b => new { b.Status, Past = b.ScheduledDate < today })
            .Select(g => new { g.Key.Status, g.Key.Past, Count = g.Count() })
            .ToListAsync();

        var counts = new Dictionary<string, int> { ["all"] = byStatus.Sum(x => x.Count) };
        foreach (var (key, _) in Tabs)
            counts[key] = byStatus
                .Where(x => (x.Past && OpenStatuses.Contains(x.Status) ? "closed" : TabOf(x.Status)) == key)
                .Sum(x => x.Count);

        var filtered = tabKey == "all" ? mine : WhereTab(mine, tabKey, today);

        var total = await filtered.CountAsync();

        var rows = await filtered
            .OrderByDescending(b => b.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(b => new
            {
                b.Id,
                b.Status,
                b.ScheduledDate,
                b.TimeSlot,
                b.InitialPrice,
                b.FinalPrice,
                b.CreatedAt,
                b.OfficeId,
                OfficeName = b.Office.Name,
                OfficeHasLogo = b.Office.LogoUrl != null && b.Office.LogoUrl != "",
                PropertyType = b.Property.Type,
                b.Property.Address,
                b.Property.AreaM2,
                EngineerName = b.Engineer != null ? b.Engineer.User.FullName : null,
                ReportIssued = b.Report != null && b.Report.Status == ReportStatus.Issued
            })
            .ToListAsync();

        return Ok(new ClientBookingListResponse
        {
            Total = total,
            Page = page,
            PageSize = pageSize,
            Counts = counts,
            Items = rows.Select(r => new ClientBookingListItemDto
            {
                Id = r.Id,
                Status = r.Status.ToString(),
                Tab = TabOf(r.Status, r.ScheduledDate, today),
                IsExpired = IsExpired(r.Status, r.ScheduledDate, today),
                ScheduledDate = r.ScheduledDate,
                TimeSlot = r.TimeSlot?.ToString(),
                InitialPrice = r.InitialPrice,
                FinalPrice = r.FinalPrice,
                CreatedAt = r.CreatedAt,
                OfficeId = r.OfficeId,
                OfficeName = r.OfficeName,
                OfficeLogoUrl = r.OfficeHasLogo ? $"/api/offices/{r.OfficeId}/logo" : null,  // public URL, never the stored path
                PropertyType = r.PropertyType.ToString(),
                Address = r.Address,
                AreaM2 = r.AreaM2,
                EngineerName = r.EngineerName,
                ReportIssued = r.ReportIssued
            }).ToList()
        });
    }
    /// <summary>One of the client's own bookings, with its status history. Another client's booking gives 404.</summary>
    /// <param name="id">The booking id.</param>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Details(Guid id)
    {
        var clientId = CurrentUserId;
        if (clientId is null) return Unauthorized();

        var b = await Db.Bookings.AsNoTracking()
            .Where(x => x.Id == id && x.ClientId == clientId)        // not mine = not found
            .Select(x => new
            {
                x.Id,
                x.Status,
                x.ScheduledDate,
                x.TimeSlot,
                x.InitialPrice,
                x.FinalPrice,
                x.PriceReason,
                x.RejectionReason,
                x.RejectionCode,
                x.CancelledByRole,
                x.CancellationReason,
                x.CreatedAt,
                Office = new
                {
                    x.Office.Id,
                    x.Office.Name,
                    x.Office.City,
                    x.Office.Phone,
                    IsActive = x.Office.Status == OfficeStatus.Active,
                    HasLogo = x.Office.LogoUrl != null && x.Office.LogoUrl != ""
                },
                x.Property,
                Engineer = x.Engineer == null ? null : new
                {
                    x.Engineer.User.FullName,
                    x.Engineer.Specialty,
                    x.Engineer.YearsExperience
                },
                Payment = x.Payment == null ? null : new { x.Payment.Status, x.Payment.Amount, x.Payment.PaidAt, x.Payment.RefundAmount, x.Payment.RefundedAt },
                Report = x.Report != null && x.Report.Status == ReportStatus.Issued
                    ? new { x.Report.ReportNo, x.Report.OverallScore, x.Report.IssuedAt }
                    : null,
                Review = x.Review == null
                    ? null
                    : new { x.Review.Id, x.Review.Rating, x.Review.Comment, x.Review.ReviewerName, x.Review.CreatedAt },   // C2c
                History = x.StatusHistory
                    .OrderBy(h => h.ChangedAt)
                    .Select(h => new { h.FromStatus, h.ToStatus, Role = (UserRole?)h.ChangedByUser!.Role, h.ChangedAt, h.Note })
                    .ToList()
            })
            .FirstOrDefaultAsync();

        if (b is null) return NotFound(new { message = "Booking not found." });

        // An expired booking (unpaid, day passed) is closed: no buttons
        var expired = IsExpired(b.Status, b.ScheduledDate, JordanClock.Today);

        return Ok(new ClientBookingDetailsDto
        {
            Id = b.Id,
            Status = b.Status.ToString(),
            Tab = expired ? "closed" : TabOf(b.Status),
            IsExpired = expired,
            CanCancel = ClientCancellable.Contains(b.Status) && !expired,
            CanApprovePrice = b.Status == BookingStatus.PriceProposed && !expired,
            CanPay = b.Status == BookingStatus.PriceApproved && !expired,
            CanReview = b.Status == BookingStatus.Completed && b.Review is null,   // C2c
            ScheduledDate = b.ScheduledDate,
            TimeSlot = b.TimeSlot?.ToString(),
            InitialPrice = b.InitialPrice,
            FinalPrice = b.FinalPrice,
            PriceReason = b.PriceReason,
            RejectionReason = b.RejectionReason,
            RejectionCode = b.RejectionCode?.ToString(),
            CanRebook = b.Status == BookingStatus.Rejected
                && RejectionReasons.Find(b.RejectionCode)?.AllowsRebook == true
                && b.Office.IsActive,
            RefundPreview = b.Status == BookingStatus.Paid && b.Payment is { Status: PaymentStatus.Paid }
                ? new RefundPreviewDto
                {
                    Percent = RefundPolicy.ClientCancelPercent(b.ScheduledDate, JordanClock.Today),
                    Amount = RefundPolicy.Amount(b.Payment.Amount,
                        RefundPolicy.ClientCancelPercent(b.ScheduledDate, JordanClock.Today))
                }
                : null,
            CancelledBy = b.CancelledByRole?.ToString()
                // Task 2: cancelled by nobody = the time to reply ran out
                ?? (b.Status == BookingStatus.Cancelled && b.History.LastOrDefault() is { Role: null } ? "System" : null),
            CancellationReason = b.CancellationReason,
            CreatedAt = b.CreatedAt,
            Office = new ClientBookingOfficeDto
            {
                Id = b.Office.Id,
                Name = b.Office.Name,
                City = b.Office.City,
                Phone = b.Office.Phone,
                LogoUrl = b.Office.HasLogo ? $"/api/offices/{b.Office.Id}/logo" : null
            },
            Property = new BookingPropertyDto
            {
                Type = b.Property.Type.ToString(),
                AreaM2 = b.Property.AreaM2,
                Floor = b.Property.Floor,
                Bedrooms = b.Property.Bedrooms,
                Bathrooms = b.Property.Bathrooms,
                BuildingAge = b.Property.BuildingAge,
                HasParking = b.Property.HasParking,
                HasElevator = b.Property.HasElevator,
                Address = b.Property.Address,
                Lat = b.Property.Lat,
                Lng = b.Property.Lng,
                LocationUrl = b.Property.LocationUrl
            },
            Engineer = b.Engineer is null ? null : new BookingEngineerDto
            {
                FullName = b.Engineer.FullName,
                Specialty = b.Engineer.Specialty,
                YearsExperience = b.Engineer.YearsExperience
            },
            Payment = b.Payment is null ? null : new BookingPaymentDto
            {
                Status = b.Payment.Status.ToString(),
                Amount = b.Payment.Amount,
                PaidAt = b.Payment.PaidAt,
                RefundAmount = b.Payment.RefundAmount,
                RefundedAt = b.Payment.RefundedAt

            },
            Report = b.Report is null ? null : new BookingReportSummaryDto
            {
                ReportNo = b.Report.ReportNo,
                OverallScore = b.Report.OverallScore,
                IssuedAt = b.Report.IssuedAt
            },
            Review = b.Review is null ? null : new ReviewDto   // C2c
            {
                Id = b.Review.Id,
                BookingId = b.Id,
                Rating = b.Review.Rating,
                Comment = b.Review.Comment,
                ReviewerName = b.Review.ReviewerName,
                CreatedAt = b.Review.CreatedAt
            },
            History = b.History.Select(h => new BookingHistoryItemDto
            {
                FromStatus = h.FromStatus?.ToString(),
                ToStatus = h.ToStatus.ToString(),
                ChangedBy = h.Role?.ToString() ?? "System",
                ChangedAt = h.ChangedAt,
                Note = h.Note
            }).ToList()
        });
    }

    /// <summary>Cancels one of the client's own bookings, before or after payment.</summary>
    /// <remarks>
    /// A paid booking is refunded: 100% up to two days before the inspection day, 50% on the day before or the day
    /// itself, 100% if the day passed and the inspection never started. Not allowed once the inspection has started.
    /// Error codes: CANNOT_CANCEL, CANCEL_IN_PROGRESS, REFUND_FAILED.
    /// A 409 without a code means someone changed the booking at the same moment.
    /// </remarks>
    /// <param name="id">The booking id.</param>
    /// <param name="req">Optional reason (up to 500 characters). Send {} if there's no reason.</param>
    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, [FromBody] CancelBookingRequest? req)
    {
        var clientId = CurrentUserId;
        if (clientId is null) return Unauthorized();

        var reason = string.IsNullOrWhiteSpace(req?.Reason) ? null : req!.Reason!.Trim();
        Booking booking;
        RefundPreviewDto? refund = null;

        await using (var tx = await Db.Database.BeginTransactionAsync())
        {
            // The same lock as Pay: a cancel and a payment of one booking never run at the same time
            if (!await SqlLocks.TryAcquireAsync(Db, $"booking-pay:{id}"))
                return Conflict(new { message = "This booking is being updated. Try again in a moment.", code = "CANCEL_IN_PROGRESS" });

            // Read AFTER taking the lock
            var found = await Db.Bookings
                .Include(b => b.Payment)
                .Include(b => b.Office).ThenInclude(o => o.OwnerUser)
                .Include(b => b.Engineer).ThenInclude(e => e!.User)
                .FirstOrDefaultAsync(b => b.Id == id && b.ClientId == clientId);
            if (found is null) return NotFound(new { message = "Booking not found." });
            booking = found;

            if (!ClientCancellable.Contains(booking.Status))
                return Conflict(new
                {
                    message = $"This booking can't be cancelled now (it is {booking.Status}).",
                    code = "CANNOT_CANCEL"
                });

            // A paid booking: give the money back first; if the refund fails, nothing is cancelled
            if (booking.Status == BookingStatus.Paid && booking.Payment is { Status: PaymentStatus.Paid } payment)
            {
                var percent = RefundPolicy.ClientCancelPercent(booking.ScheduledDate, JordanClock.Today);
                if (!await RefundPolicy.TryRefundAsync(_payments, payment, percent))
                    return StatusCode(StatusCodes.Status502BadGateway, new
                    {
                        message = "The refund could not be made. Please try again.",
                        code = "REFUND_FAILED"
                    });
                refund = new RefundPreviewDto { Percent = percent, Amount = payment.RefundAmount!.Value };
            }

            booking.CancelledByRole = UserRole.Client;
            booking.CancellationReason = reason;
            var note = refund is null ? reason : $"{reason ?? "Cancelled"} (refund {refund.Amount:0.##} JOD, {refund.Percent}%)";
            BookingWorkflow.Move(Db, booking, BookingStatus.Cancelled, clientId.Value, note);

            // RowVersion: if the office changed this booking since we read it, this throws and the handler returns 409
            await Db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        var emailSent = await TrySendAsync(booking.Office.OwnerUser.Email, "إلغاء طلب فحص - تفقّد",
            $"مرحباً {booking.Office.OwnerUser.FullName}،{Environment.NewLine}" +
            $"قام العميل بإلغاء طلب الفحص بتاريخ {booking.ScheduledDate:yyyy-MM-dd}." +
            (reason is null ? "" : $"{Environment.NewLine}السبب: {reason}") +
            (refund is null ? "" : $"{Environment.NewLine}تم استرجاع {refund.Amount:0.##} دينار للعميل ({refund.Percent}%)."));

        // The engineer's day is free again
        if (booking.Engineer is not null)
            await TrySendAsync(booking.Engineer.User.Email, "إلغاء فحص - تفقّد",
                $"مرحباً {booking.Engineer.User.FullName}،{Environment.NewLine}" +
                $"تم إلغاء الفحص بتاريخ {booking.ScheduledDate:yyyy-MM-dd}.");

        return Ok(new
        {
            id = booking.Id,
            status = booking.Status.ToString(),
            refund,
            emailSent,
            message = refund is null ? "The booking was cancelled." : "The booking was cancelled and refunded."
        });
    }

    /// <summary>The client accepts the final price set by the office. The next step is payment.</summary>
    /// <remarks>
    /// To decline the price, cancel the booking with a reason (POST {id}/cancel).
    /// Error codes: NOT_AWAITING_APPROVAL, BOOKING_DATE_PASSED.
    /// </remarks>
    /// <param name="id">The booking id.</param>
    [HttpPost("{id:guid}/approve-price")]
    public async Task<IActionResult> ApprovePrice(Guid id)
    {
        var clientId = CurrentUserId;
        if (clientId is null) return Unauthorized();

        var booking = await Db.Bookings
            .Include(b => b.Office).ThenInclude(o => o.OwnerUser)
            .FirstOrDefaultAsync(b => b.Id == id && b.ClientId == clientId);
        if (booking is null) return NotFound(new { message = "Booking not found." });

        if (booking.Status != BookingStatus.PriceProposed)
            return Conflict(new
            {
                message = $"There is no price waiting for your approval (the booking is {booking.Status}).",
                code = "NOT_AWAITING_APPROVAL"
            });

        if (booking.ScheduledDate < JordanClock.Today)
            return Conflict(new { message = "The booking date has already passed.", code = "BOOKING_DATE_PASSED" });

        BookingWorkflow.Move(Db, booking, BookingStatus.PriceApproved, clientId.Value);

        // RowVersion: if the office changed the booking meanwhile, this returns 409
        await Db.SaveChangesAsync();

        var emailSent = false;
        try
        {
            await _email.SendAsync(booking.Office.OwnerUser.Email, "وافق العميل على السعر - تفقّد",
                $"مرحباً {booking.Office.OwnerUser.FullName}،{Environment.NewLine}" +
                $"وافق العميل على السعر النهائي ({booking.FinalPrice:0.##} دينار) لطلب الفحص بتاريخ {booking.ScheduledDate:yyyy-MM-dd}.{Environment.NewLine}" +
                "الطلب الآن بانتظار الدفع.");
            emailSent = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not email office about approved price for booking {BookingId}", booking.Id);
        }

        return Ok(new
        {
            id = booking.Id,
            status = booking.Status.ToString(),
            finalPrice = booking.FinalPrice,
            emailSent,
            message = "Price approved. Please complete the payment."
        });
    }
    /// <summary>Pays the approved final price (simulated gateway). The booking becomes Paid.</summary>
    /// <remarks>
    /// Paying twice is impossible: one lock per booking, and the booking is re-read after the lock.
    /// Error codes: NOT_AWAITING_PAYMENT, ALREADY_PAID, BOOKING_DATE_PASSED, PAYMENT_IN_PROGRESS,
    /// PAYMENT_DECLINED (402), INVALID_PAYMENT_METHOD (400).
    /// </remarks>
    /// <param name="id">The booking id.</param>
    /// <param name="req">Optional: { "method": "card" }. Send {} for the default.</param>
    [HttpPost("{id:guid}/pay")]
    public async Task<IActionResult> Pay(Guid id, [FromBody] PayBookingRequest? req)
    {
        var clientId = CurrentUserId;
        if (clientId is null) return Unauthorized();

        if (!await Db.Bookings.AnyAsync(b => b.Id == id && b.ClientId == clientId))
            return NotFound(new { message = "Booking not found." });

        var method = string.IsNullOrWhiteSpace(req?.Method) ? "card" : req!.Method!.Trim().ToLowerInvariant();

        var allowedMethods = _env.IsDevelopment() ? DevPaymentMethods : PaymentMethods;
        if (!allowedMethods.Contains(method))
            return BadRequest(new
            {
                message = $"Unknown payment method '{method}'. Use: {string.Join(", ", allowedMethods)}.",
                code = "INVALID_PAYMENT_METHOD"
            });

        Booking booking;
        Payment payment;

        await using (var tx = await Db.Database.BeginTransactionAsync())
        {
            // One payment attempt at a time per booking
            if (!await SqlLocks.TryAcquireAsync(Db, $"booking-pay:{id}"))
                return Conflict(new { message = "A payment for this booking is already in progress.", code = "PAYMENT_IN_PROGRESS" });

            // Read AFTER taking the lock, so a payment that just finished is visible
            booking = await Db.Bookings
                .Include(b => b.Payment)
                .Include(b => b.Property)
                .Include(b => b.Office).ThenInclude(o => o.OwnerUser)
                .Include(b => b.Engineer).ThenInclude(e => e!.User)
                .FirstAsync(b => b.Id == id && b.ClientId == clientId);

            if (booking.Payment?.Status == PaymentStatus.Paid)
                return Conflict(new { message = "This booking is already paid.", code = "ALREADY_PAID" });

            if (booking.Status != BookingStatus.PriceApproved || booking.FinalPrice is null)
                return Conflict(new
                {
                    message = $"This booking is not waiting for payment (it is {booking.Status}).",
                    code = "NOT_AWAITING_PAYMENT"
                });

            if (booking.ScheduledDate < JordanClock.Today)
                return Conflict(new { message = "The booking date has already passed.", code = "BOOKING_DATE_PASSED" });

            var amount = booking.FinalPrice.Value;

            // The booking id is the idempotency key: a retry can never charge twice
            var result = await _payments.ChargeAsync(booking.Id, amount, method);
            if (!result.Success)
                return StatusCode(StatusCodes.Status402PaymentRequired, new
                {
                    message = "The payment was declined. Please try again or use another method.",
                    code = "PAYMENT_DECLINED"
                });

            var now = DateTime.UtcNow;
            payment = booking.Payment ?? new Payment { Id = Guid.NewGuid(), BookingId = booking.Id };
            payment.Amount = amount;
            payment.Status = PaymentStatus.Paid;
            payment.PaidAt = now;
            payment.ProviderRef = result.Reference;
            payment.CommissionPercent = _commission.Percent;   // CM1: fixed now, for this booking only
            CommissionPolicy.Apply(payment);
            if (booking.Payment is null) Db.Payments.Add(payment);

            BookingWorkflow.Move(Db, booking, BookingStatus.Paid, clientId.Value, $"Paid {amount:0.##} JOD by {method}");

            await Db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        // Tell the office and the assigned engineer (after saving; failures don't undo the payment)
        var officeEmailSent = await TrySendAsync(booking.Office.OwnerUser.Email, "تم دفع طلب فحص - تفقّد",
            $"مرحباً {booking.Office.OwnerUser.FullName}،{Environment.NewLine}" +
            $"تم دفع {payment.Amount:0.##} دينار لطلب الفحص بتاريخ {TimeSlots.When(booking)}.{Environment.NewLine}" +
            $"المهندس المكلّف: {booking.Engineer?.User.FullName}.");

        var engineerEmailSent = booking.Engineer is not null && await TrySendAsync(booking.Engineer.User.Email,
            "فحص جديد مؤكّد - تفقّد",
            $"مرحباً {booking.Engineer.User.FullName}،{Environment.NewLine}" +
            $"لديك فحص مؤكّد بتاريخ {TimeSlots.When(booking)}.{Environment.NewLine}" +
            $"نوع العقار: {booking.Property.Type}، العنوان: {booking.Property.Address}.{Environment.NewLine}" +
            "التفاصيل في صفحة فحوصاتي.");

        return Ok(new
        {
            id = booking.Id,
            status = booking.Status.ToString(),
            payment = new
            {
                status = payment.Status.ToString(),
                amount = payment.Amount,
                paidAt = payment.PaidAt,
                reference = payment.ProviderRef
            },
            officeEmailSent,
            engineerEmailSent,
            message = "Payment received. Your inspection is confirmed."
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
    /// One lock per office + day, so two clients can't take the last place together.
    private Task<bool> TryLockSlotAsync(Guid officeId, DateOnly date) =>
        SqlLocks.TryAcquireAsync(Db, $"booking-slot:{officeId}:{date:yyyy-MM-dd}", SlotLockTimeoutMs);
}