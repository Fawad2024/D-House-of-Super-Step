using Apex.SolePOS.Application.Common;

namespace Apex.SolePOS.UnitTests.Application;

public sealed class DisplayTimeZoneTests
{
    private readonly DisplayTimeZone _zone = new();

    [Fact]
    public void Utc_evening_is_next_morning_in_Karachi()
    {
        var utc = new DateTime(2026, 12, 13, 19, 30, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 12, 14, 0, 30, 0), _zone.ToLocal(utc));
    }

    [Fact]
    public void Karachi_offset_is_plus_five_hours_without_daylight_saving()
    {
        var winter = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        var summer = new DateTime(2026, 7, 15, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(TimeSpan.FromHours(5), _zone.ToLocal(winter) - winter);
        Assert.Equal(TimeSpan.FromHours(5), _zone.ToLocal(summer) - summer);
    }

    [Fact]
    public void Local_day_maps_to_a_24_hour_utc_range()
    {
        var (start, end) = _zone.LocalDayToUtcRange(new DateOnly(2026, 12, 14));
        Assert.Equal(new DateTime(2026, 12, 13, 19, 0, 0, DateTimeKind.Utc), start);
        Assert.Equal(TimeSpan.FromHours(24), end - start);
        Assert.Equal(DateTimeKind.Utc, start.Kind);
    }

    [Fact]
    public void Round_trip_between_local_and_utc()
    {
        var utc = new DateTime(2026, 12, 13, 4, 45, 0, DateTimeKind.Utc);
        Assert.Equal(utc, _zone.ToUtc(_zone.ToLocal(utc)));
    }

    [Fact]
    public void Unknown_time_zone_is_rejected()
    {
        Assert.Throws<TimeZoneNotFoundException>(() => new DisplayTimeZone("Not/AZone"));
    }
}
