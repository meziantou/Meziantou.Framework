using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Email.Calendar;

/// <summary>Reads and writes the durations of iCalendar ([RFC 5545] 3.3.6): <c>P1W</c>, <c>PT1H30M</c>, <c>-P1D</c>.</summary>
internal static class CalendarDuration
{
    // The largest number of seconds of a TimeSpan
    private const long MaxSeconds = long.MaxValue / TimeSpan.TicksPerSecond;

    /// <summary>Reads a duration as a <see cref="TimeSpan"/>, where a day is 24 hours.</summary>
    /// <returns>The duration, or <see langword="null"/> when the value is malformed or out of the range of <see cref="TimeSpan"/>.</returns>
    public static TimeSpan? Parse(string? value) => ParseParts(value) is { } parts ? parts.Days + parts.Time : null;

    /// <summary>Reads a duration as its nominal days, weeks included, and its exact time ([RFC 5545] 3.3.6): a day can have 23 or 25 hours in a time zone.</summary>
    /// <returns>The days and the time, both with the sign of the duration, or <see langword="null"/> when the value is malformed or their sum is out of the range of <see cref="TimeSpan"/>.</returns>
    public static (TimeSpan Days, TimeSpan Time)? ParseParts(string? value)
    {
        var text = value.AsSpan().Trim();
        var sign = text is ['-', ..] ? -1 : 1;
        if (text is ['+' or '-', ..])
        {
            text = text[1..];
        }

        if (text is not ['P' or 'p', .. var rest])
        {
            return null;
        }

        // Either weeks, or days and a time: each unit can only be followed by smaller ones. A skipped unit (PT1H30S) is accepted.
        var days = 0L;
        var seconds = 0L;
        var lastUnit = 0;
        var isTime = false;
        while (!rest.IsEmpty)
        {
            if (!isTime && rest is ['T' or 't', .. var time])
            {
                isTime = true;
                rest = time;
                if (rest.IsEmpty)
                {
                    return null;
                }
            }

            var length = rest.IndexOfAnyExceptInRange('0', '9');
            if (length <= 0)
            {
                return null;
            }

            var (unit, factor) = (rest[length], isTime) switch
            {
                ('W' or 'w', false) => (1, 7 * 86400L),
                ('D' or 'd', false) => (2, 86400L),
                ('H' or 'h', true) => (3, 3600L),
                ('M' or 'm', true) => (4, 60L),
                ('S' or 's', true) => (5, 1L),
                _ => (0, 0L),
            };

            if (unit <= lastUnit || !long.TryParse(rest[..length], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number > (MaxSeconds - days - seconds) / factor)
            {
                return null;
            }

            if (isTime)
            {
                seconds += number * factor;
            }
            else
            {
                days += number * factor;
            }

            lastUnit = unit;
            rest = rest[(length + 1)..];
            if (unit == 1 && !rest.IsEmpty)
            {
                return null;
            }
        }

        return lastUnit == 0 ? null : (new TimeSpan(sign * days * TimeSpan.TicksPerSecond), new TimeSpan(sign * seconds * TimeSpan.TicksPerSecond));
    }

    /// <exception cref="ArgumentException">The duration has a fraction of a second: the durations of iCalendar are integer numbers of seconds.</exception>
    public static string Format(TimeSpan value)
    {
        if (value.Ticks % TimeSpan.TicksPerSecond != 0)
        {
            throw new ArgumentException("A duration of iCalendar cannot have a fraction of a second.", nameof(value));
        }

        var builder = new StringBuilder();
        if (value < TimeSpan.Zero)
        {
            builder.Append('-');
            value = value.Duration();
        }

        builder.Append('P');
        if (value.Days > 0)
        {
            builder.Append(value.Days.ToString(CultureInfo.InvariantCulture)).Append('D');
        }

        if (value.Hours > 0 || value.Minutes > 0 || value.Seconds > 0 || value == TimeSpan.Zero)
        {
            builder.Append('T');
            if (value.Hours > 0)
            {
                builder.Append(value.Hours.ToString(CultureInfo.InvariantCulture)).Append('H');
            }

            // The minutes cannot be skipped between the hours and the seconds
            if (value.Minutes > 0 || (value.Hours > 0 && value.Seconds > 0))
            {
                builder.Append(value.Minutes.ToString(CultureInfo.InvariantCulture)).Append('M');
            }

            if (value.Seconds > 0 || value == TimeSpan.Zero)
            {
                builder.Append(value.Seconds.ToString(CultureInfo.InvariantCulture)).Append('S');
            }
        }

        return builder.ToString();
    }
}
