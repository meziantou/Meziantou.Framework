using System.Globalization;

namespace Meziantou.Framework.Email.Internals;

/// <summary>The onsets of the observances of a time zone (<c>VTIMEZONE</c>), in the order of their times in UTC. They are computed once, when a time after them is converted.</summary>
internal sealed class TimeZoneOnsets
{
    /// <summary>The maximum number of onsets before a time. A time zone changes its offset a few times a year: a rule with more onsets, such as a daily rule over centuries, is not the one of a time zone.</summary>
    public const int MaxOnsets = 10_000;

    // The periods of a rule without a date (such as the 11 other months of a monthly rule with a BYMONTH part)
    private const int MaxEmptyPeriods = 500_000;

    private readonly Lock _lock = new();
    private readonly List<Onset> _onsets = [];

    // The next onset of each observance. The first observance is the last one of the observances with the same onset, so that it is the one found from the end.
    private readonly PriorityQueue<Source, (long UtcTicks, int Index)> _next = new();
    private readonly (TimeSpan Offset, TimeSpan PreviousOffset)? _initialOffsets;
    private int _emptyPeriods;

    // The rule of an observance cannot be evaluated after a time
    private (long UtcTicks, string Message)? _failure;

    private TimeZoneOnsets(CalendarComponent timeZone, ChangeTracker tracker)
    {
        Version = tracker.Version;
        IsTracked = timeZone.ComponentList.TryAttach(tracker);
        DateTime? earliestStart = null;
        for (var i = 0; i < timeZone.Components.Count; i++)
        {
            var observance = timeZone.Components[i];
            if (observance.Name is not ("STANDARD" or "DAYLIGHT"))
            {
                continue;
            }

            IsTracked &= observance.PropertyList.TryAttach(tracker);
            foreach (var property in observance.Properties)
            {
                IsTracked &= property.TryAttach(tracker);
            }

            if (VTimeZone.ParseOffset(observance.GetProperty("TZOFFSETTO")?.Value) is not { } offsetTo || observance.GetDateTime("DTSTART") is not { } start)
            {
                continue;
            }

            var offsetFrom = VTimeZone.ParseOffset(observance.GetProperty("TZOFFSETFROM")?.Value) ?? offsetTo;
            if (earliestStart is null || start.Value < earliestStart)
            {
                earliestStart = start.Value;
                _initialOffsets = (offsetFrom, offsetFrom);
            }

            Enqueue(new Source(i, observance.Name == "DAYLIGHT", offsetTo, offsetFrom, EnumerateRule(observance, start.Value, offsetFrom).GetEnumerator()));
            if (observance.GetProperty("RDATE") is not null)
            {
                Enqueue(new Source(i, observance.Name == "DAYLIGHT", offsetTo, offsetFrom, GetRecurrenceDates(observance, start.Value).GetEnumerator()));
            }
        }
    }

    /// <summary>Gets the version of the time zone the onsets are computed from.</summary>
    public int Version { get; }

    /// <summary>Gets whether the changes of the time zone change its version: when they do not, the onsets must not be cached.</summary>
    public bool IsTracked { get; }

    public static TimeZoneOnsets Create(CalendarComponent timeZone, ChangeTracker tracker) => new(timeZone, tracker);

    /// <summary>Returns the offset from UTC at a time (a local time or a time in UTC), and the offset before the last transition.</summary>
    /// <exception cref="NotSupportedException">A rule has parts that are not supported, or there are more than <see cref="MaxOnsets"/> onsets before the time.</exception>
    public (TimeSpan Offset, TimeSpan PreviousOffset)? GetOffsets(long ticks, bool isUtc)
    {
        lock (_lock)
        {
            // An offset is less than a day: the onsets before a local time are at most a day after it in UTC
            var count = GetCount(isUtc ? ticks : ticks + TimeSpan.TicksPerDay);
            for (var i = count - 1; i >= 0; i--)
            {
                var onset = _onsets[i];

                // The onsets are local times with the offset before the transition. A local time in a gap (from the onset to the onset plus the difference of the offsets) is before the transition.
                if (isUtc || onset.UtcTicks <= ticks - Math.Max(onset.OffsetFrom.Ticks, onset.OffsetTo.Ticks))
                {
                    return (onset.OffsetTo, onset.OffsetFrom);
                }
            }

            return _initialOffsets;
        }
    }

    /// <summary>Returns the onsets after a time in UTC, up to another one.</summary>
    /// <exception cref="NotSupportedException">A rule has parts that are not supported, or there are more than <see cref="MaxOnsets"/> onsets before the time.</exception>
    public IReadOnlyList<Onset> GetOnsets(DateTime afterUtc, DateTime untilUtc)
    {
        lock (_lock)
        {
            var count = GetCount(untilUtc.Ticks);
            return _onsets.GetRange(0, count).FindAll(onset => onset.UtcTicks > afterUtc.Ticks);
        }
    }

    /// <summary>Returns the number of onsets that are not after a time in UTC.</summary>
    private int GetCount(long utcTicks)
    {
        while (_failure is null && _onsets.Count <= MaxOnsets && _next.TryPeek(out var source, out var priority) && priority.UtcTicks <= utcTicks)
        {
            _next.Dequeue();
            if (source.Onsets.Current.IsOccurrence)
            {
                _onsets.Add(new Onset(priority.UtcTicks, source.OffsetTo, source.OffsetFrom, source.IsDaylight));
            }
            else if (++_emptyPeriods > MaxEmptyPeriods)
            {
                _failure = (priority.UtcTicks, $"The rules of the observances of the time zone have more than {MaxEmptyPeriods} periods without an onset before the time.");
                break;
            }

            try
            {
                Enqueue(source);
            }
            catch (NotSupportedException ex)
            {
                _failure = (priority.UtcTicks, ex.Message);
            }
        }

        if (_failure is { } failure && failure.UtcTicks <= utcTicks)
        {
            throw new NotSupportedException(failure.Message);
        }

        var low = 0;
        var high = _onsets.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_onsets[middle].UtcTicks <= utcTicks)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        if (low > MaxOnsets)
        {
            throw new NotSupportedException($"The observances of the time zone have more than {MaxOnsets} onsets before the time.");
        }

        return low;
    }

    private void Enqueue(Source source)
    {
        if (source.Onsets.MoveNext())
        {
            _next.Enqueue(source, (source.Onsets.Current.Date.Ticks - source.OffsetFrom.Ticks, -source.Index));
        }
    }

    private static IEnumerable<(DateTime Date, bool IsOccurrence)> EnumerateRule(CalendarComponent observance, DateTime start, TimeSpan offsetFrom)
    {
        if (observance.GetProperty("RRULE") is not { } rrule || RecurrenceRule.Parse(rrule.Value) is not { } rule)
        {
            return [(start, true)];
        }

        RemoveTimeOfStart(rule, "BYHOUR", start.Hour);
        RemoveTimeOfStart(rule, "BYMINUTE", start.Minute);
        RemoveTimeOfStart(rule, "BYSECOND", start.Second);
        if (rule.Until is { IsUtc: true } until)
        {
            // The end of the rule is in UTC, and the onsets are local times with the offset before the transition
            rule.Until = new CalendarDateTime(new DateTime(Math.Clamp(until.Value.Ticks + offsetFrom.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), DateTimeKind.Unspecified));
        }

        return EnumerateFromStart(rule, DateTime.SpecifyKind(start, DateTimeKind.Unspecified));
    }

    /// <summary>Returns the occurrences of a rule. The parts that are not supported are reported only for a time after the start: the times before it do not need the rule.</summary>
    private static IEnumerable<(DateTime Date, bool IsOccurrence)> EnumerateFromStart(RecurrenceRule rule, DateTime start)
    {
        yield return (start, true);
        foreach (var period in rule.GetPeriods(start).Skip(1))
        {
            yield return period;
        }
    }

    private static IEnumerable<(DateTime Date, bool IsOccurrence)> GetRecurrenceDates(CalendarComponent observance, DateTime start) => observance.GetProperties("RDATE")
        .SelectMany(property => property.Value.Split(','))
        .Select(value => CalendarDateTime.Parse(value)?.Value)
        .OfType<DateTime>()
        .Where(date => date > start)
        .Distinct()
        .Order()
        .Select(date => (date, true));

    /// <summary>Removes a part of the rule that has only the value of the start, as it does not change the occurrences.</summary>
    private static void RemoveTimeOfStart(RecurrenceRule rule, string name, int value)
    {
        if (rule.OtherParts.TryGetValue(name, out var text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number == value)
        {
            rule.OtherParts.Remove(name);
        }
    }

    /// <summary>The start of an observance: a transition.</summary>
    /// <param name="UtcTicks">The time in UTC, which can be out of the range of <see cref="DateTime"/> by less than a day.</param>
    /// <param name="OffsetTo">The offset from UTC after the transition.</param>
    /// <param name="OffsetFrom">The offset from UTC before the transition.</param>
    /// <param name="IsDaylight">Whether the observance is <c>DAYLIGHT</c>.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    public readonly record struct Onset(long UtcTicks, TimeSpan OffsetTo, TimeSpan OffsetFrom, bool IsDaylight);

    private sealed record Source(int Index, bool IsDaylight, TimeSpan OffsetTo, TimeSpan OffsetFrom, IEnumerator<(DateTime Date, bool IsOccurrence)> Onsets);
}
