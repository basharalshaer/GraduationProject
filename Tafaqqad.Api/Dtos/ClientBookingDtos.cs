using System.ComponentModel.DataAnnotations;

namespace Tafaqqad.Api.Dtos;

/// The property is either a saved one (propertyId, P2) or a new one (propertyType + property), never both.
public class CreateBookingRequest : IValidatableObject
{
    [Required] public Guid? OfficeId { get; set; }

    /// P2: one of the client's own properties (GET /api/client/properties). Its details are used as they were saved.
    public Guid? PropertyId { get; set; }

    /// Apartment, Villa, Commercial or Land. The office must have a price per m2 for it (GET /api/offices/{id} → prices).
    public string? PropertyType { get; set; }

    /// "yyyy-MM-dd", e.g. "2026-11-30"
    [Required] public DateOnly? ScheduledDate { get; set; }

    /// Task 5: Morning (9-13) or Afternoon (13-17). Optional for now: null means any time.
    public string? TimeSlot { get; set; }

    public BookingPropertyInput? Property { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (PropertyId is not null)
        {
            if (Property is not null || PropertyType is not null)
                yield return new ValidationResult("Send propertyId, or propertyType and property, but not both.",
                    new[] { nameof(PropertyId) });
            yield break;
        }

        if (string.IsNullOrWhiteSpace(PropertyType))
            yield return new ValidationResult("The PropertyType field is required.", new[] { nameof(PropertyType) });
        if (Property is null)
            yield return new ValidationResult("The Property field is required.", new[] { nameof(Property) });
    }
}

public class BookingPropertyInput
{
    [Range(typeof(decimal), "10", "100000")] public decimal AreaM2 { get; set; }
    [Range(-5, 100)] public int? Floor { get; set; }
    [Range(0, 50)] public int? Bedrooms { get; set; }
    [Range(0, 50)] public int? Bathrooms { get; set; }
    [Range(0, 200)] public int? BuildingAge { get; set; }
    public bool HasParking { get; set; }
    public bool HasElevator { get; set; }

    [Required, StringLength(300, MinimumLength = 5)]
    public string Address { get; set; } = string.Empty;

    [Range(typeof(decimal), "-90", "90")] public decimal? Lat { get; set; }
    [Range(typeof(decimal), "-180", "180")] public decimal? Lng { get; set; }

    /// A link from Google Maps, Waze, Apple Maps or OpenStreetMap (http/https, at most 500 characters).
    /// A booking needs this link, the pin (lat + lng), or both.
    [MaxLength(500)] public string? LocationUrl { get; set; }
}

public class CreateBookingResponse
{
    public Guid Id { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateOnly ScheduledDate { get; set; }
    public string? TimeSlot { get; set; }                     // task 5: Morning, Afternoon, or null = any time
    public decimal InitialPrice { get; set; }           // PricePerM2 x AreaM2, rounded to 2 decimals
    public decimal PricePerM2 { get; set; }
    public decimal AreaM2 { get; set; }
    public string OfficeName { get; set; } = string.Empty;
    public string PropertyType { get; set; } = string.Empty;
    public bool EmailSent { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class ClientBookingListItemDto
{
    public Guid Id { get; set; }
    public string Status { get; set; } = string.Empty;   // Requested, PriceProposed, ...
    public string Tab { get; set; } = string.Empty;      // awaiting-office, awaiting-me, in-progress, completed, closed
    public bool IsExpired { get; set; }                  // unpaid and its day has passed (shown in "closed")
    public DateOnly ScheduledDate { get; set; }
    public string? TimeSlot { get; set; }                     // task 5: Morning, Afternoon, or null = any time
    public decimal InitialPrice { get; set; }
    public decimal? FinalPrice { get; set; }
    public DateTime CreatedAt { get; set; }

    public Guid OfficeId { get; set; }
    public string OfficeName { get; set; } = string.Empty;
    public string? OfficeLogoUrl { get; set; }

    public string PropertyType { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public decimal AreaM2 { get; set; }

    public string? EngineerName { get; set; }            // null until the office assigns one
    public bool ReportIssued { get; set; }
}

public class ClientBookingListResponse : PagedResult<ClientBookingListItemDto>
{
    /// Number of bookings in each tab, for the badges: all, awaiting-office, awaiting-me, ...
    public Dictionary<string, int> Counts { get; set; } = new();
}

public class ClientBookingOfficeDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? LogoUrl { get; set; }
}

public class ClientBookingDetailsDto
{
    public Guid Id { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Tab { get; set; } = string.Empty;
    public bool IsExpired { get; set; }                  // unpaid and its day has passed: no actions
    public bool CanCancel { get; set; }
    public bool CanApprovePrice { get; set; }   // PriceProposed: show "approve price"
    public bool CanPay { get; set; }            // PriceApproved: show "pay"
    public bool CanReview { get; set; }         // C2c: Completed and not reviewed yet: show "rate the office"
    public DateOnly ScheduledDate { get; set; }
    public string? TimeSlot { get; set; }                     // task 5: Morning, Afternoon, or null = any time
    public decimal InitialPrice { get; set; }
    public decimal? FinalPrice { get; set; }
    public string? PriceReason { get; set; }
    public string? RejectionReason { get; set; }
    public string? RejectionCode { get; set; }   // R1
    public bool CanRebook { get; set; }          // R1: rejected for a date reason and the office still takes bookings: show "choose another date"
    public RefundPreviewDto? RefundPreview { get; set; }   // PC1: what comes back if the client cancels now (paid bookings only)
    public string? CancelledBy { get; set; }               // PC1: "Client", "Office" or "System" (nobody replied in time)
    public string? CancellationReason { get; set; }
    public DateTime CreatedAt { get; set; }

    public ClientBookingOfficeDto Office { get; set; } = new();
    public BookingPropertyDto Property { get; set; } = new();
    public BookingEngineerDto? Engineer { get; set; }        // after the office assigns one
    public BookingPaymentDto? Payment { get; set; }          // after paying
    public BookingReportSummaryDto? Report { get; set; }     // only once issued
    public ReviewDto? Review { get; set; }                   // C2c: the client's own review, once written
    public List<BookingHistoryItemDto> History { get; set; } = new();
}

public class CancelBookingRequest
{
    [System.ComponentModel.DataAnnotations.StringLength(500)]
    public string? Reason { get; set; }
}

public class PayBookingRequest
{
    /// card (default) or cliq. "test-decline" simulates a declined payment with the fake gateway.
    [System.ComponentModel.DataAnnotations.StringLength(30)]
    public string? Method { get; set; }
}
public class RefundPreviewDto
{
    public int Percent { get; set; }
    public decimal Amount { get; set; }
}