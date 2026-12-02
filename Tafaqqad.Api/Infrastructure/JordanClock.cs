namespace Tafaqqad.Api.Infrastructure;

/// Business dates (booking days) follow Jordan's calendar, not the server clock or UTC.
public static class JordanClock
{
    private static readonly TimeZoneInfo Zone = FindZone();

    public static DateOnly Today =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone));

    private static TimeZoneInfo FindZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Asia/Amman");            // IANA name
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Jordan Standard Time");  // Windows name
        }
    }

    /// The UTC moment when this Jordan calendar day starts (00:00 in Amman).
    /// Use it to compare a Jordan date with UTC timestamps such as CreatedAt or IssuedAt.
    public static DateTime StartOfDayUtc(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), Zone);
}