using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

/// Task 5: the two parts of a working day a client can choose from. Morning is 9:00-13:00, afternoon is 13:00-17:00.
public static class TimeSlots
{
    private static readonly TimeOnly Noon = new(13, 0);

    /// Is the office open during (at least a part of) this slot? Hours that aren't set don't block it.
    public static bool IsOpen(BookingTimeSlot slot, TimeOnly? open, TimeOnly? close) =>
        slot == BookingTimeSlot.Morning
            ? open is null || open < Noon
            : close is null || close > Noon;

    /// The appointment for an email, e.g. "2026-12-30 صباحاً (من 9 إلى 1)"; only the date when no slot was chosen.
    public static string When(Booking b) => $"{b.ScheduledDate:yyyy-MM-dd}" + b.TimeSlot switch
    {
        BookingTimeSlot.Morning => " صباحاً (من 9 إلى 1)",
        BookingTimeSlot.Afternoon => " مساءً (من 1 إلى 5)",
        _ => ""
    };
}
