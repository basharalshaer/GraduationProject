namespace Tafaqqad.Api.Dtos;

public class OfficeOrderListItemDto
{
    public Guid Id { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Tab { get; set; } = string.Empty;          // new, awaiting-client, upcoming, in-progress, completed, closed
    public bool IsExpired { get; set; }                       // unpaid and its day has passed (shown in "closed")
    public bool NeedsDecision { get; set; }                   // the office must accept or reject
    public DateOnly ScheduledDate { get; set; }
    public string? TimeSlot { get; set; }                     // task 5: Morning, Afternoon, or null = any time
    public DateTime CreatedAt { get; set; }
    public decimal InitialPrice { get; set; }
    public decimal? FinalPrice { get; set; }
    public string ClientName { get; set; } = string.Empty;
    public string PropertyType { get; set; } = string.Empty;
    public decimal AreaM2 { get; set; }
    public string Address { get; set; } = string.Empty;
    public string? EngineerName { get; set; }
}

public class OfficeOrderListResponse : PagedResult<OfficeOrderListItemDto>
{
    public Dictionary<string, int> Counts { get; set; } = new();
}

public class OfficeOrderClientDto
{
    public string FullName { get; set; } = string.Empty;
    public string? Phone { get; set; }
}

public class OfficeOrderEngineerDto
{
    public Guid Id { get; set; }                              // Engineer.Id (not the user id)
    public string FullName { get; set; } = string.Empty;
    public string Specialty { get; set; } = string.Empty;
    public int YearsExperience { get; set; }
}

public class OfficeOrderReportDto
{
    public string ReportNo { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;        // Draft or Issued
    public int? OverallScore { get; set; }
    public DateTime? IssuedAt { get; set; }
}

/// CM1: what the client sees, plus the platform's commission (only the office sees it)
public class OfficeOrderPaymentDto : BookingPaymentDto
{
    public decimal CommissionPercent { get; set; }
    public decimal CommissionAmount { get; set; }
    public decimal NetAmount { get; set; }                    // the office's share: paid - refunded - commission
}

public class OfficeOrderDetailsDto
{
    public Guid Id { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Tab { get; set; } = string.Empty;
    public bool IsExpired { get; set; }                       // unpaid and its day has passed: no actions
    public bool NeedsDecision { get; set; }
    public bool CanCancel { get; set; }                       // PC2: accepted, not started yet: show "cancel booking"
    public DateOnly ScheduledDate { get; set; }
    public string? TimeSlot { get; set; }                     // task 5: Morning, Afternoon, or null = any time
    public DateTime CreatedAt { get; set; }
    public decimal InitialPrice { get; set; }
    public decimal? FinalPrice { get; set; }
    public string? PriceReason { get; set; }
    public string? RejectionReason { get; set; }
    public string? CancelledBy { get; set; }                  // PC2: "Client", "Office" or "System" (nobody replied in time)
    public string? CancellationReason { get; set; }

    public OfficeOrderClientDto Client { get; set; } = new();
    public BookingPropertyDto Property { get; set; } = new();
    public OfficeOrderEngineerDto? Engineer { get; set; }
    public OfficeOrderPaymentDto? Payment { get; set; }
    public OfficeOrderReportDto? Report { get; set; }
    public List<BookingHistoryItemDto> History { get; set; } = new();
}

public class AvailableEngineerDto
{
    public Guid Id { get; set; }                              // send this as engineerId when accepting
    public string FullName { get; set; } = string.Empty;
    public string Specialty { get; set; } = string.Empty;
    public int YearsExperience { get; set; }
    public int MaxDailyInspections { get; set; }              // Task 4: the engineer's limit per day
    public int AssignedThatDay { get; set; }                  // live bookings already on that day (not this one)
    public int Remaining { get; set; }                        // how many more he can take that day
    public bool IsAvailable { get; set; }                     // false = the day is full for him
}

public class AvailableEngineersResponse
{
    public DateOnly Date { get; set; }
    public List<AvailableEngineerDto> Items { get; set; } = new();
}

public class AcceptOrderRequest
{
    /// Engineer.Id from GET api/office/orders/{id}/available-engineers
    [System.ComponentModel.DataAnnotations.Required]
    public Guid? EngineerId { get; set; }

    [System.ComponentModel.DataAnnotations.Range(typeof(decimal), "1", "10000")]
    public decimal FinalPrice { get; set; }

    /// Required when FinalPrice differs from the booking's initial (list) price.
    [System.ComponentModel.DataAnnotations.StringLength(500)]
    public string? PriceReason { get; set; }
}

public class RejectOrderRequest
{
    /// R1: DateUnavailable, ScheduleConflict, NoEngineerAvailable or Other
    /// (the list with the Arabic texts: GET api/office/orders/rejection-reasons)
    [System.ComponentModel.DataAnnotations.Required]
    public string? Code { get; set; }
}

public class RejectionReasonDto
{
    public string Code { get; set; } = string.Empty;
    public string TextAr { get; set; } = string.Empty;
    public bool AllowsRebook { get; set; }
}
public class OfficeCancelOrderRequest
{
    /// PC2: EngineerUnavailable, OfficeEmergency or Other (GET api/office/orders/cancel-reasons)
    [System.ComponentModel.DataAnnotations.Required]
    public string? Code { get; set; }
}

public class OfficeCancelReasonDto
{
    public string Code { get; set; } = string.Empty;
    public string TextAr { get; set; } = string.Empty;
}