using Microsoft.Extensions.Configuration;

namespace Linkbase.Core.Time;

// The one place the app's time zone is decided. Stored times stay UTC instants (timestamptz); this zone is only for what a
// person sees and for where a "day" starts: the dates shown, "today", the month boundaries of the growth chart, file names.
// Code takes a TimeProvider and asks it, and never reads the server machine's own zone (ToLocalTime, DateTime.Today).
public sealed class AppTimeProvider(TimeZoneInfo zone) : TimeProvider
{
    public override TimeZoneInfo LocalTimeZone => zone;
}

public static class AppTime
{
    public const string ConfigKey = "Time:Zone";

    // Time:Zone holds an IANA id ("Europe/London") or a Windows one, and defaults to UTC. A name that isn't known stops
    // startup with a message that says so, because silently showing the wrong times would be worse.
    public static TimeZoneInfo Resolve(IConfiguration configuration)
    {
        var id = configuration[ConfigKey];
        if (string.IsNullOrWhiteSpace(id))
        {
            return TimeZoneInfo.Utc;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id.Trim());
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new InvalidOperationException($"{ConfigKey} is '{id}', which isn't a time zone this machine knows. Use an IANA name such as Europe/London, or leave it empty for UTC.", e);
        }
    }

    public static TimeProvider Create(IConfiguration configuration) => new AppTimeProvider(Resolve(configuration));

    // The zone's name as Postgres knows it, for AT TIME ZONE. UTC and IANA ids are used as they are.
    public static string SqlZone(this TimeProvider time) =>
        time.LocalTimeZone.HasIanaId ? time.LocalTimeZone.Id :
        TimeZoneInfo.TryConvertWindowsIdToIanaId(time.LocalTimeZone.Id, out var iana) ? iana : "UTC";

    // An instant as the wall-clock time in the app's zone.
    public static DateTimeOffset ToLocal(this TimeProvider time, DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, time.LocalTimeZone);

    // Today in the app's zone, as a DateTime at midnight (what the date pickers take) or a DateOnly.
    public static DateTime LocalToday(this TimeProvider time) => time.GetLocalNow().Date;

    public static DateOnly LocalDay(this TimeProvider time) => DateOnly.FromDateTime(time.GetLocalNow().Date);

    // The instant a wall-clock time in the app's zone falls on, for a date picked on a page. Npgsql wants it at offset 0.
    public static DateTimeOffset ToInstant(this TimeProvider time, DateTime local)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, time.LocalTimeZone.GetUtcOffset(unspecified)).ToUniversalTime();
    }

    public static string Format(this TimeProvider time, DateTimeOffset instant, string format) =>
        time.ToLocal(instant).ToString(format, System.Globalization.CultureInfo.InvariantCulture);
}
