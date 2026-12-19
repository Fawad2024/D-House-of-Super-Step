namespace Apex.SolePOS.Application.Common;

/// <summary>
/// Converts stored UTC timestamps to the business's display time zone (Asia/Karachi by default)
/// and back. Storage is always UTC; only the user interface and printed documents use local time.
/// </summary>
public sealed class DisplayTimeZone
{
    public const string DefaultTimeZoneId = "Asia/Karachi";
    private const string WindowsFallbackId = "Pakistan Standard Time";

    public DisplayTimeZone(string? timeZoneId = null)
    {
        TimeZone = Resolve(string.IsNullOrWhiteSpace(timeZoneId) ? DefaultTimeZoneId : timeZoneId);
    }

    public TimeZoneInfo TimeZone { get; }

    public DateTime ToLocal(DateTime utc)
    {
        var value = utc.Kind switch
        {
            DateTimeKind.Utc => utc,
            DateTimeKind.Unspecified => DateTime.SpecifyKind(utc, DateTimeKind.Utc),
            _ => utc.ToUniversalTime(),
        };
        return TimeZoneInfo.ConvertTimeFromUtc(value, TimeZone);
    }

    public DateTime ToUtc(DateTime local) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeZone);

    /// <summary>The UTC range covering one local calendar day, for "today" style queries.</summary>
    public (DateTime StartUtc, DateTime EndUtc) LocalDayToUtcRange(DateOnly localDate)
    {
        var start = ToUtc(localDate.ToDateTime(TimeOnly.MinValue));
        var end = ToUtc(localDate.AddDays(1).ToDateTime(TimeOnly.MinValue));
        return (start, end);
    }

    public string Format(DateTime utc, string format = "dd-MMM-yyyy hh:mm tt") =>
        ToLocal(utc).ToString(format, System.Globalization.CultureInfo.InvariantCulture);

    private static TimeZoneInfo Resolve(string id)
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
        {
            return zone;
        }

        if (id == DefaultTimeZoneId && TimeZoneInfo.TryFindSystemTimeZoneById(WindowsFallbackId, out zone))
        {
            return zone;
        }

        // Pakistan has observed a fixed UTC+05:00 offset without daylight saving since 2009.
        return id == DefaultTimeZoneId
            ? TimeZoneInfo.CreateCustomTimeZone(DefaultTimeZoneId, TimeSpan.FromHours(5), "Pakistan Standard Time", "Pakistan Standard Time")
            : throw new TimeZoneNotFoundException($"Time zone '{id}' is not available on this computer.");
    }
}
