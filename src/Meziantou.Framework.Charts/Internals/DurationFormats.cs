using System.Globalization;

namespace Meziantou.Framework.Charts;

/// <summary>Formats the durations and the times of a day of the charts, in milliseconds, with the invariant culture.</summary>
internal static class DurationFormats
{
    private const double Second = 1000;
    private const double Minute = 60 * Second;
    private const double Hour = 60 * Minute;
    private const double Day = 24 * Hour;

    /// <summary>Formats a duration for a label: with its unit when it is a whole number of it (<c>15 s</c>, <c>5 min</c>, <c>3 h</c>, <c>2 d</c>), else as <c>1:30</c> (minutes and seconds) or <c>1:30:00</c> (hours, minutes and seconds).</summary>
    public static string Format(double milliseconds)
    {
        if (!double.IsFinite(milliseconds))
            return milliseconds.ToString(CultureInfo.InvariantCulture);

        var magnitude = Math.Abs(milliseconds);
        if (magnitude is 0)
            return "0";

        // Rounded to the microsecond, or to 6 digits under a second, to remove the noise of the computed values
        magnitude = magnitude < Second ? NumberFormats.RoundSignificant(magnitude, 6) : DecimalRounding.Round(magnitude, 3);
        var sign = milliseconds < 0 ? "-" : string.Empty;
        if (magnitude < Second)
            return sign + NumberFormats.Label(magnitude) + " ms";

        if (magnitude < Minute)
            return sign + FormatNumber(magnitude / Second, "0.######") + " s";

        foreach (var (duration, unit) in (ReadOnlySpan<(double, string)>)[(Day, " d"), (Hour, " h"), (Minute, " min")])
        {
            // 90 minutes are 1:30:00
            if (magnitude % duration is 0 && (duration > Minute || magnitude < Hour))
                return sign + FormatNumber(magnitude / duration, "#,##0") + unit;
        }

        var days = Math.Floor(magnitude / Day);
        magnitude -= days * Day;
        var hours = Math.Floor(magnitude / Hour);
        magnitude -= hours * Hour;
        var minutes = Math.Floor(magnitude / Minute);
        var seconds = FormatNumber(DecimalRounding.Round(magnitude - (minutes * Minute), 3) / Second, "00.######");
        if (days > 0)
            return sign + FormatNumber(days, "#,##0") + " d " + FormatNumber(hours, "0") + ":" + FormatNumber(minutes, "00") + ":" + seconds;

        if (hours > 0)
            return sign + FormatNumber(hours, "0") + ":" + FormatNumber(minutes, "00") + ":" + seconds;

        return sign + FormatNumber(minutes, "0") + ":" + seconds;
    }

    /// <summary>Formats a duration used as a category, as <see cref="TimeSpan"/> does (<c>01:30:00</c>), or returns <see langword="null"/> when it is out of its range.</summary>
    public static string? FormatCategory(double milliseconds) => ToTimeSpan(milliseconds)?.ToString("c", CultureInfo.InvariantCulture);

    /// <summary>Formats a time of a day, from <c>00:00</c> to <c>24:00</c>, with its seconds when it has some, or returns <see langword="null"/> when it is not finite.</summary>
    public static string? FormatTimeOfDay(double milliseconds)
    {
        if (ToTimeSpan(milliseconds) is not { } time)
            return null;

        var sign = time < TimeSpan.Zero ? "-" : string.Empty;
        time = time.Duration();
        var hours = Math.Floor(time.TotalHours).ToString("00", CultureInfo.InvariantCulture);
        var format = time.Ticks % TimeSpan.TicksPerMinute is 0 ? @"mm" : time.Ticks % TimeSpan.TicksPerSecond is 0 ? @"mm\:ss" : @"mm\:ss\.FFFFFFF";
        return sign + hours + ":" + time.ToString(format, CultureInfo.InvariantCulture);
    }

    private static string FormatNumber(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>Converts milliseconds to the roundest duration with the same milliseconds: a double can be less precise than a tick.</summary>
    private static TimeSpan? ToTimeSpan(double milliseconds)
    {
        var ticks = Math.Round(milliseconds * TimeSpan.TicksPerMillisecond, MidpointRounding.AwayFromZero);

        // The largest duration is 2^63 - 1 ticks, which rounds to 2^63: it stays as it is
        if (!(Math.Abs(ticks) <= long.MaxValue))
            return null;

        var closest = ticks >= long.MaxValue ? long.MaxValue : Math.Max((long)ticks, -long.MaxValue);
        foreach (var unit in (ReadOnlySpan<long>)[TimeSpan.TicksPerMillisecond, TimeSpan.TicksPerMicrosecond])
        {
            var rounded = (long)Math.Round(closest / (double)unit, MidpointRounding.AwayFromZero);
            if (Math.Abs(rounded) < long.MaxValue / unit && rounded * unit / (double)TimeSpan.TicksPerMillisecond == milliseconds)
                return new TimeSpan(rounded * unit);
        }

        return new TimeSpan(closest);
    }
}
