using System.Globalization;

namespace Meziantou.Framework.Email.Calendar;

/// <summary>The definition of a time zone of an iCalendar object (<c>VTIMEZONE</c>): its observances (<c>STANDARD</c> and <c>DAYLIGHT</c>), with their offsets and the rules of their onsets.</summary>
public sealed class VTimeZone : CalendarComponent
{
    // A time zone changes its offset a few times a year: the onsets of an observance are searched from its start for each
    // time, so a rule with more onsets than that before the time (such as a daily rule over centuries) is not supported.
    private const int MaxOnsets = 10_000;

    /// <summary>Creates a time zone.</summary>
    public VTimeZone()
        : base("VTIMEZONE")
    {
    }

    /// <summary>Gets or sets the identifier of the time zone (<c>TZID</c>), which the local times refer to.</summary>
    public string? Id
    {
        get => GetProperty("TZID")?.Value;
        set => SetValue("TZID", value);
    }

    /// <summary>Returns the offset from UTC of a local time: the offset of the observance whose last onset is before the time. A local time that an onset skips (a forward transition) has the offset before the onset, and a local time that an onset repeats is the first one, also with the offset before the onset ([RFC 5545] 3.3.5).</summary>
    /// <param name="localTime">The local time.</param>
    /// <returns>The offset, or <see langword="null"/> when the time zone has no observance with an offset.</returns>
    /// <exception cref="NotSupportedException">The recurrence rule of an observance has parts <see cref="RecurrenceRule.GetOccurrences(DateTime)"/> does not support. <c>BYHOUR</c>, <c>BYMINUTE</c> and <c>BYSECOND</c> are supported when their value is the one of the <c>DTSTART</c> of the observance. Or the rule has more than 10,000 onsets before the time.</exception>
    public TimeSpan? GetUtcOffset(DateTime localTime) => GetOffsets(localTime.Ticks, isUtc: false)?.Offset;

    /// <summary>Returns the offset from UTC at a time in UTC, and the offset before the last transition.</summary>
    internal (TimeSpan Offset, TimeSpan PreviousOffset)? GetOffsetsAtUtc(DateTime utcTime) => GetOffsets(utcTime.Ticks, isUtc: true);

    private (TimeSpan Offset, TimeSpan PreviousOffset)? GetOffsets(long ticks, bool isUtc)
    {
        long? bestOnset = null;
        (TimeSpan Offset, TimeSpan PreviousOffset)? best = null;
        TimeSpan? earliestFrom = null;
        DateTime? earliestStart = null;
        foreach (var observance in Components)
        {
            if (observance.Name is not ("STANDARD" or "DAYLIGHT") || ParseOffset(observance.GetProperty("TZOFFSETTO")?.Value) is not { } offsetTo)
            {
                continue;
            }

            if (observance.GetDateTime("DTSTART") is not { } start)
            {
                continue;
            }

            var offsetFrom = ParseOffset(observance.GetProperty("TZOFFSETFROM")?.Value) ?? offsetTo;
            if (earliestStart is null || start.Value < earliestStart)
            {
                earliestStart = start.Value;
                earliestFrom = offsetFrom;
            }

            // The onsets are local times with the offset before the transition. A local time in a gap (from the onset to the onset plus the difference of the offsets) is before the transition.
            var limit = isUtc ? ticks + offsetFrom.Ticks : ticks - Math.Max(0, offsetTo.Ticks - offsetFrom.Ticks);
            if (GetLastOnset(observance, start.Value, offsetFrom, limit) is { } onset)
            {
                var onsetUtc = onset.Ticks - offsetFrom.Ticks;
                if (bestOnset is null || onsetUtc > bestOnset)
                {
                    bestOnset = onsetUtc;
                    best = (offsetTo, offsetFrom);
                }
            }
        }

        if (best is null && earliestFrom is { } offset)
        {
            best = (offset, offset);
        }

        return best;
    }

    /// <summary>Returns the last onset of an observance that is not after a local time, which has the offset before the transition.</summary>
    private static DateTime? GetLastOnset(CalendarComponent observance, DateTime start, TimeSpan offsetFrom, long limitTicks)
    {
        if (start.Ticks > limitTicks)
        {
            return null;
        }

        var limit = new DateTime(Math.Min(limitTicks, DateTime.MaxValue.Ticks), DateTimeKind.Unspecified);
        var last = start;
        if (observance.GetProperty("RRULE") is { } rrule && RecurrenceRule.Parse(rrule.Value) is { } rule)
        {
            RemoveTimeOfStart(rule, "BYHOUR", start.Hour);
            RemoveTimeOfStart(rule, "BYMINUTE", start.Minute);
            RemoveTimeOfStart(rule, "BYSECOND", start.Second);

            if (rule.Until is { IsUtc: true } until)
            {
                // The end of the rule is in UTC, and the onsets are local times with the offset before the transition
                rule.Until = new CalendarDateTime(new DateTime(Math.Clamp(until.Value.Ticks + offsetFrom.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), DateTimeKind.Unspecified));
            }

            // A rule without an occurrence before the limit must not be searched up to its end
            if (rule.Until is not { } end || end.Value > limit)
            {
                rule.Until = new CalendarDateTime(limit);
            }

            var count = 0;
            foreach (var onset in rule.GetOccurrences(DateTime.SpecifyKind(start, DateTimeKind.Unspecified)))
            {
                if (onset > limit)
                {
                    break;
                }

                if (++count > MaxOnsets)
                {
                    throw new NotSupportedException($"The rule of an observance of the time zone has more than {MaxOnsets} onsets before the time.");
                }

                last = onset;
            }
        }

        foreach (var rdate in observance.GetProperties("RDATE"))
        {
            foreach (var value in rdate.Value.Split(','))
            {
                if (CalendarDateTime.Parse(value) is { } date && date.Value <= limit && date.Value > last)
                {
                    last = date.Value;
                }
            }
        }

        return last;
    }

    /// <summary>Removes a part of the rule that has only the value of the start, as it does not change the occurrences.</summary>
    private static void RemoveTimeOfStart(RecurrenceRule rule, string name, int value)
    {
        if (rule.OtherParts.TryGetValue(name, out var text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number == value)
        {
            rule.OtherParts.Remove(name);
        }
    }

    /// <summary>Reads an offset such as <c>+0100</c>, <c>-0500</c> or <c>+053000</c>.</summary>
    internal static TimeSpan? ParseOffset(string? value)
    {
        value = value?.Trim();
        if (value is null || value.Length is not (5 or 7) || value[0] is not ('+' or '-'))
        {
            return null;
        }

        if (!int.TryParse(value.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var hours) || !int.TryParse(value.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
        {
            return null;
        }

        var seconds = 0;
        if (value.Length == 7 && !int.TryParse(value.AsSpan(5, 2), NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
        {
            return null;
        }

        if (hours > 23 || minutes > 59 || seconds > 59)
        {
            return null;
        }

        var offset = new TimeSpan(hours, minutes, seconds);
        return value[0] == '-' ? -offset : offset;
    }
}
