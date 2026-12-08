using System.Security.Cryptography;
using System.Text;

namespace Linkbase.Core.Refresh;

// When a record's field is next asked about. Each record gets a fixed place in the cycle, from a hash of its id and the
// field's key, so asking is spread evenly and a record's time doesn't move between runs or between instances. Pure maths on
// instants and a zone, so it is tested without a database or a clock.
public static class RefreshSlots
{
    // Slots with no window count from here, so every instance agrees without storing anything.
    private static readonly DateTimeOffset Origin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // A number from 0 up to but not including 1, the same for the same record and field every time.
    public static double Fraction(string nodeId, string fieldKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(nodeId + "\n" + fieldKey));
        var bits = BitConverter.ToUInt64(hash, 0) >> 11; // 53 bits, which a double holds exactly
        return bits / (double)(1UL << 53);
    }

    // The first slot after `after`.
    public static DateTimeOffset Next(DateTimeOffset after, double fraction, TimeSpan every, RefreshWindow? window, TimeZoneInfo zone) =>
        window is null ? NextOpen(after, fraction, every) : NextWindowed(after, fraction, (int)Math.Max(1, every.Ticks / TimeSpan.TicksPerDay), window, zone);

    // Whether asking is allowed at this moment.
    public static bool IsOpen(DateTimeOffset now, RefreshWindow? window, TimeZoneInfo zone)
    {
        if (window is null)
        {
            return true;
        }

        var time = TimeOnly.FromTimeSpan(TimeZoneInfo.ConvertTime(now, zone).TimeOfDay);
        return window.From < window.To ? time >= window.From && time < window.To : time >= window.From || time < window.To;
    }

    // The first moment at or after `at` that the window is open: `at` itself when it is, else the next time the window opens.
    public static DateTimeOffset NextOpen(DateTimeOffset at, RefreshWindow? window, TimeZoneInfo zone)
    {
        if (IsOpen(at, window, zone))
        {
            return at;
        }

        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).Date);
        for (var d = 0; d <= 2; d++)
        {
            var opens = Instant(first.AddDays(d), window!.From, zone);
            if (opens > at)
            {
                return opens;
            }
        }

        return at;
    }

    // How many records a window can serve at a given pace: used to warn that a source can't keep up.
    public static TimeSpan Length(RefreshWindow window) =>
        window.To > window.From ? window.To - window.From : TimeSpan.FromDays(1) - (window.From - window.To);

    private static DateTimeOffset NextOpen(DateTimeOffset after, double fraction, TimeSpan every)
    {
        var offset = TimeSpan.FromTicks((long)(fraction * every.Ticks));
        var cycles = Math.Floor((double)(after - Origin - offset).Ticks / every.Ticks) + 1;
        return Origin + offset + TimeSpan.FromTicks((long)cycles * every.Ticks);
    }

    // With a window and `days` = N, a record has one slot in every N days: on the day number `floor(f * N)` of the cycle, and
    // that far through the window as the rest of f * N says. Days are the zone's local dates, so a clock change moves no one.
    private static DateTimeOffset NextWindowed(DateTimeOffset after, double fraction, int days, RefreshWindow window, TimeZoneInfo zone)
    {
        var scaled = fraction * days;
        var slotDay = Math.Min(days - 1, (int)Math.Floor(scaled));
        var through = scaled - Math.Floor(scaled);
        var localAfter = TimeZoneInfo.ConvertTime(after, zone);
        var first = DateOnly.FromDateTime(localAfter.Date).AddDays(-1);
        for (var d = 0; d <= days + 2; d++)
        {
            var date = first.AddDays(d);
            if (date.DayNumber % days != slotDay)
            {
                continue;
            }

            var start = Instant(date, window.From, zone);
            var end = Instant(window.To > window.From ? date : date.AddDays(1), window.To, zone);
            var slot = start + TimeSpan.FromTicks((long)((end - start).Ticks * through));
            if (slot > after)
            {
                return slot;
            }
        }

        throw new InvalidOperationException("No slot found; this can't happen for a window and a whole number of days.");
    }

    // A wall-clock time as an instant: a time skipped by a clock change moves on by the gap, and a repeated time is the first.
    private static DateTimeOffset Instant(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}

// The hours a refresh may call in, in the app's zone. To is before From when the window crosses midnight.
public sealed record RefreshWindow(TimeOnly From, TimeOnly To);
