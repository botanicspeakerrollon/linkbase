using Linkbase.Core.Refresh;

namespace Linkbase.Tests;

// Where in a cycle each record's turn falls: stable, even, inside the window, and right across midnight and clock changes.
public sealed class RefreshSlotsTests
{
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
    private static readonly RefreshWindow Night = new(new TimeOnly(22, 0), new TimeOnly(6, 0));

    [Fact]
    public void A_fraction_is_the_same_every_time_and_differs_between_records_and_fields()
    {
        Assert.Equal(RefreshSlots.Fraction("node-1", "rating"), RefreshSlots.Fraction("node-1", "rating"));
        Assert.NotEqual(RefreshSlots.Fraction("node-1", "rating"), RefreshSlots.Fraction("node-2", "rating"));
        Assert.NotEqual(RefreshSlots.Fraction("node-1", "rating"), RefreshSlots.Fraction("node-1", "is_running"));
    }

    [Fact]
    public void Fractions_of_a_hundred_thousand_ids_fill_ten_buckets_evenly()
    {
        var buckets = new int[10];
        for (var i = 0; i < 100_000; i++)
        {
            var f = RefreshSlots.Fraction($"id-{i}", "rating");
            Assert.InRange(f, 0d, 0.9999999999);
            buckets[(int)(f * 10)]++;
        }

        Assert.All(buckets, count => Assert.InRange(count, 9_500, 10_500));
    }

    [Fact]
    public void Without_a_window_the_next_slot_is_after_the_time_given_and_within_one_cycle()
    {
        var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
        foreach (var f in new[] { 0d, 0.25, 0.5, 0.999 })
        {
            var next = RefreshSlots.Next(now, f, TimeSpan.FromMinutes(1), null, TimeZoneInfo.Utc);
            Assert.InRange(next - now, TimeSpan.FromTicks(1), TimeSpan.FromMinutes(1));
        }
    }

    [Fact]
    public void Without_a_window_slots_are_one_cycle_apart_so_a_missed_cycle_does_not_stack_up()
    {
        var f = 0.3;
        var first = RefreshSlots.Next(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero), f, TimeSpan.FromHours(6), null, TimeZoneInfo.Utc);
        var second = RefreshSlots.Next(first, f, TimeSpan.FromHours(6), null, TimeZoneInfo.Utc);
        Assert.Equal(TimeSpan.FromHours(6), second - first);

        // Down for two days: the next slot is still just the next one, not one per missed cycle.
        var later = RefreshSlots.Next(first + TimeSpan.FromDays(2), f, TimeSpan.FromHours(6), null, TimeZoneInfo.Utc);
        Assert.InRange(later - (first + TimeSpan.FromDays(2)), TimeSpan.FromTicks(1), TimeSpan.FromHours(6));
    }

    [Fact]
    public void A_slot_in_a_midnight_crossing_window_is_always_inside_it()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 2_000; i++)
        {
            var slot = RefreshSlots.Next(now, RefreshSlots.Fraction($"id-{i}", "rating"), TimeSpan.FromDays(1), Night, London);
            Assert.True(RefreshSlots.IsOpen(slot, Night, London), $"{slot} is outside the window");
            Assert.InRange(slot - now, TimeSpan.Zero, TimeSpan.FromDays(1) + TimeSpan.FromHours(1));
        }
    }

    [Fact]
    public void Slots_in_a_window_spread_over_all_of_it()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var hours = new int[8];
        for (var i = 0; i < 8_000; i++)
        {
            var slot = RefreshSlots.Next(now, RefreshSlots.Fraction($"id-{i}", "rating"), TimeSpan.FromDays(1), Night, London);
            var local = TimeZoneInfo.ConvertTime(slot, London);
            hours[(local.Hour + 2) % 24]++; // 22:00 is bucket 0, 05:xx bucket 7
        }

        Assert.All(hours, count => Assert.InRange(count, 800, 1_200));
    }

    [Fact]
    public void With_a_multi_day_cycle_each_record_has_one_day_in_it_and_the_slot_is_stable()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var f = RefreshSlots.Fraction("order-system", "rating");
        var first = RefreshSlots.Next(now, f, TimeSpan.FromDays(7), Night, London);
        var second = RefreshSlots.Next(first, f, TimeSpan.FromDays(7), Night, London);
        Assert.InRange((second - first).TotalDays, 6.9, 7.1);
        Assert.Equal(first, RefreshSlots.Next(now, f, TimeSpan.FromDays(7), Night, London));
    }

    [Fact]
    public void Clock_changes_keep_slots_inside_the_window()
    {
        // The night the clocks go forward (2026-03-29) and back (2026-10-25) in London.
        foreach (var start in new[] { new DateTimeOffset(2026, 3, 27, 12, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.Zero) })
        {
            for (var i = 0; i < 300; i++)
            {
                var after = start;
                for (var day = 0; day < 4; day++)
                {
                    var slot = RefreshSlots.Next(after, RefreshSlots.Fraction($"id-{i}", "rating"), TimeSpan.FromDays(1), Night, London);
                    Assert.True(RefreshSlots.IsOpen(slot, Night, London), $"{slot} is outside the window");
                    Assert.True(slot > after);
                    after = slot;
                }
            }
        }
    }

    [Fact]
    public void A_window_inside_a_day_is_open_only_inside_it()
    {
        var day = new RefreshWindow(new TimeOnly(9, 0), new TimeOnly(17, 0));
        Assert.True(RefreshSlots.IsOpen(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero), day, TimeZoneInfo.Utc));
        Assert.False(RefreshSlots.IsOpen(new DateTimeOffset(2026, 12, 7, 17, 0, 0, TimeSpan.Zero), day, TimeZoneInfo.Utc));
        Assert.False(RefreshSlots.IsOpen(new DateTimeOffset(2026, 12, 7, 3, 0, 0, TimeSpan.Zero), day, TimeZoneInfo.Utc));
        Assert.True(RefreshSlots.IsOpen(new DateTimeOffset(2026, 12, 7, 3, 0, 0, TimeSpan.Zero), null, TimeZoneInfo.Utc));
        Assert.Equal(TimeSpan.FromHours(8), RefreshSlots.Length(day));
        Assert.Equal(TimeSpan.FromHours(8), RefreshSlots.Length(Night));
    }

    [Fact]
    public void The_window_is_read_in_the_apps_zone_not_utc()
    {
        var utcNoon = new DateTimeOffset(2026, 7, 1, 21, 30, 0, TimeSpan.Zero); // 22:30 in London in summer
        Assert.True(RefreshSlots.IsOpen(utcNoon, Night, London));
        Assert.False(RefreshSlots.IsOpen(utcNoon, Night, TimeZoneInfo.Utc));
    }
}
