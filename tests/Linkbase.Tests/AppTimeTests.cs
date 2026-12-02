using Linkbase.Core.Time;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Tests;

// The app's one time zone: where it comes from, and what it does to times that are shown and days that start.
public sealed class AppTimeTests
{
    private static IConfiguration Config(string? zone) =>
        new ConfigurationBuilder().AddInMemoryCollection(zone is null ? [] : new Dictionary<string, string?> { ["Time:Zone"] = zone }).Build();

    private static TimeProvider In(string zone) => AppTime.Create(Config(zone));

    [Fact]
    public void The_zone_defaults_to_UTC_when_none_is_set()
    {
        Assert.Equal(TimeZoneInfo.Utc, AppTime.Create(Config(null)).LocalTimeZone);
        Assert.Equal(TimeZoneInfo.Utc, AppTime.Create(Config("  ")).LocalTimeZone);
    }

    [Fact]
    public void An_unknown_zone_stops_startup_with_a_message_naming_it()
    {
        var error = Assert.Throws<InvalidOperationException>(() => AppTime.Resolve(Config("Mars/Olympus")));
        Assert.Contains("Mars/Olympus", error.Message);
        Assert.Contains("Time:Zone", error.Message);
    }

    [Fact]
    public void Times_are_shown_in_the_zone_with_daylight_saving()
    {
        var london = In("Europe/London");
        var winter = new DateTimeOffset(2026, 1, 15, 23, 30, 0, TimeSpan.Zero);
        var summer = new DateTimeOffset(2026, 7, 15, 23, 30, 0, TimeSpan.Zero);

        Assert.Equal("2026-01-15 23:30", london.Format(winter, "yyyy-MM-dd HH:mm"));
        Assert.Equal("2026-07-16 00:30", london.Format(summer, "yyyy-MM-dd HH:mm"));
    }

    [Fact]
    public void A_picked_day_becomes_the_instant_it_starts_in_the_zone()
    {
        var instant = In("Europe/London").ToInstant(new DateTime(2026, 7, 16));

        Assert.Equal(new DateTimeOffset(2026, 7, 15, 23, 0, 0, TimeSpan.Zero), instant);
        Assert.Equal(TimeSpan.Zero, instant.Offset);
    }

    [Fact]
    public void Today_follows_the_zone_and_not_the_machine()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 3, 31, 23, 30, 0, TimeSpan.Zero), TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland"));

        Assert.Equal(new DateOnly(2026, 4, 1), clock.LocalDay());
        Assert.Equal(new DateTime(2026, 4, 1), clock.LocalToday());
    }

    [Fact]
    public void Postgres_is_told_the_zone_by_its_IANA_name()
    {
        Assert.Equal("Europe/London", In("Europe/London").SqlZone());
        Assert.Equal("UTC", In("UTC").SqlZone());
    }

    private sealed class FixedClock(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => zone;
        public override DateTimeOffset GetUtcNow() => now;
    }
}
