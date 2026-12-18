namespace Meziantou.Framework.Temporal;

/// <summary>Gets the current date and time (<c>Temporal.Now</c>), from a <see cref="TimeProvider"/> (<see cref="TimeProvider.System"/> by default).</summary>
public static class TemporalNow
{
    /// <summary>Gets the current instant (with the precision of <see cref="TimeProvider.GetUtcNow"/>).</summary>
    public static Instant GetInstant(TimeProvider? timeProvider = null) => Instant.FromDateTimeOffset((timeProvider ?? TimeProvider.System).GetUtcNow());

    /// <summary>Gets the time zone of the time provider (<see cref="TimeProvider.LocalTimeZone"/>).</summary>
    public static TemporalTimeZone GetTimeZone(TimeProvider? timeProvider = null) => TemporalTimeZone.FromTimeZoneInfo((timeProvider ?? TimeProvider.System).LocalTimeZone);

    /// <summary>Gets the current date and time in a time zone (the time zone of the time provider by default).</summary>
    public static ZonedDateTime GetZonedDateTime(TemporalTimeZone? timeZone = null, TemporalCalendar? calendar = null, TimeProvider? timeProvider = null)
    {
        return GetInstant(timeProvider).ToZonedDateTime(timeZone ?? GetTimeZone(timeProvider), calendar);
    }

    /// <summary>Gets the current date and time shown by the clocks of a time zone (the time zone of the time provider by default).</summary>
    public static PlainDateTime GetPlainDateTime(TemporalTimeZone? timeZone = null, TimeProvider? timeProvider = null) => GetZonedDateTime(timeZone, calendar: null, timeProvider).ToPlainDateTime();

    /// <summary>Gets the current date in a time zone (the time zone of the time provider by default).</summary>
    public static PlainDate GetPlainDate(TemporalTimeZone? timeZone = null, TimeProvider? timeProvider = null) => GetZonedDateTime(timeZone, calendar: null, timeProvider).ToPlainDate();

    /// <summary>Gets the current time in a time zone (the time zone of the time provider by default).</summary>
    public static PlainTime GetPlainTime(TemporalTimeZone? timeZone = null, TimeProvider? timeProvider = null) => GetZonedDateTime(timeZone, calendar: null, timeProvider).ToPlainTime();
}
