using Tafaqqad.Api.Infrastructure;

namespace Tafaqqad.Api.Services;

/// AD3: the rules for how long an ad runs. The admin enters the LAST day (Jordan calendar), like for featured offices.
public static class AdSchedule
{
    /// Longest period the admin can set in one go.
    public const int MaxDays = 366;

    /// The last day must be today or later, and not more than MaxDays from today.
    public static bool IsValidLastDay(DateOnly lastDay)
    {
        var today = JordanClock.Today;
        return lastDay >= today && lastDay <= today.AddDays(MaxDays);
    }

    /// The ad runs through the whole last day (Jordan time): the cut-off is the start of the next day, in UTC.
    public static DateTime CutOffUtc(DateOnly lastDay) => JordanClock.StartOfDayUtc(lastDay.AddDays(1));

    /// Audit text for a stored UTC time. EF returns DateTime values with Kind Unspecified, so mark them as UTC first.
    public static string AsUtcText(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("O");
}