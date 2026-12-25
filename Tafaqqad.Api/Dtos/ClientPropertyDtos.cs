namespace Tafaqqad.Api.Dtos;

/// P1: one property of the client, with every booking made for it (the "My properties" page).
public class ClientPropertyDto
{
    public Guid Id { get; set; }
    public BookingPropertyDto Property { get; set; } = new();
    public List<ClientPropertyBookingDto> Bookings { get; set; } = new();   // newest first
}

public class ClientPropertyBookingDto
{
    public Guid Id { get; set; }                              // the booking id: opens the booking and its report
    public string Status { get; set; } = string.Empty;
    public bool IsExpired { get; set; }                       // unpaid and its day has passed
    public DateOnly ScheduledDate { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid OfficeId { get; set; }
    public string OfficeName { get; set; } = string.Empty;
    public BookingReportSummaryDto? Report { get; set; }      // only once issued
}