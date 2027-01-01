using System.Globalization;

namespace Meziantou.Framework.Email.Internals;

/// <summary>The onsets of the observances of a time zone (<c>VTIMEZONE</c>), in the order of their times in UTC. They are computed once, when a time after them is converted.</summary>
internal sealed class TimeZoneOnsets
{
    /// <summary>The maximum number of onsets before a time. A time zone changes its offset a few times a year: a rule with more onsets, such as a daily rule over centuries, is not the one of a time zone.</summary>
    public const int MaxOnsets = 10_000;

    // The days the rules are searched, to bound the time the rules with almost no onset take. 10,000 yearly onsets of a time zone with two observances are 3,650,000 days
    private const long MaxSearchedDays = 20_000_000;

    // A rule without an onset in this cycle of the Gregorian calendar has no other one
    private const long DaysPerCycle = 146_097;

    private readonly Lock _lock = new();
    private readonly List<Onset> _onsets = [];

    // The next onset of each observance. The first observance is the last one of the observances with the same onset, so that it is the one found from the end.
    private readonly PriorityQueue<Source, (long UtcTicks, int Index)> _next = new();
    private readonly (TimeSpan Offset, TimeSpan PreviousOffset)? _initialOffsets;
    private long _searchedDays;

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
            _onsets.Add(new Onset(priority.UtcTicks, source.OffsetTo, source.OffsetFrom, source.IsDaylight));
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
            _next.Enqueue(source, (source.Onsets.Current.Ticks - source.OffsetFrom.Ticks, -source.Index));
        }
    }

    /// <summary>Returns the onsets of an observance. The rules that are not supported are reported only for a time after the start: the times before it do not need the rule.</summary>
    private IEnumerable<DateTime> EnumerateRule(CalendarComponent observance, DateTime start, TimeSpan offsetFrom)
    {
        start = DateTime.SpecifyKind(start, DateTimeKind.Unspecified);
        yield return start;
        if (observance.GetProperty("RRULE")?.Value is not { } text)
        {
            yield break;
        }

        if (RecurrenceRules.Parse(text) is not { } rule)
        {
            if (RecurrenceRules.IsUnsupported(text))
            {
                throw new NotSupportedException($"The recurrence rule '{text}' is not supported.");
            }

            yield break;
        }

        // The time zones have at most one onset a day
        if (rule is HourlyRecurrenceRule or MinutelyRecurrenceRule or SecondlyRecurrenceRule || rule.ByHours?.Count > 1 || rule.ByMinutes?.Count > 1 || rule.BySeconds?.Count > 1)
        {
            throw new NotSupportedException($"The recurrence rule '{text}' has several onsets a day, which is not supported.");
        }

        if (rule.EndDate is { Kind: DateTimeKind.Utc } until)
        {
            // The end of the rule is in UTC, and the onsets are local times with the offset before the transition
            rule = rule with { EndDate = new DateTime(Math.Clamp(until.Ticks + offsetFrom.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), DateTimeKind.Unspecified) };
        }

        var previous = start;
        foreach (var onset in rule.GetEventOccurrences(start).Skip(1))
        {
            AddSearchedDays((onset - previous).Days);
            yield return onset;
            previous = onset;
        }

        // The rule is searched until its end, except when it has all the onsets of COUNT. A rule without an onset is searched in the whole cycle.
        if (rule.Occurrences is null || previous == start)
        {
            AddSearchedDays(rule.EndDate is { } end && previous != start ? Math.Clamp((end - previous).Days, 0, DaysPerCycle) : DaysPerCycle);
        }
    }

    private void AddSearchedDays(long days)
    {
        _searchedDays += days;
        if (_searchedDays > MaxSearchedDays)
        {
            throw new NotSupportedException("The rules of the observances of the time zone have too few onsets to be searched.");
        }
    }

    private static IEnumerable<DateTime> GetRecurrenceDates(CalendarComponent observance, DateTime start) => observance.GetProperties("RDATE")
        .SelectMany(property => property.Value.Split(','))
        .Select(value => CalendarDateTime.Parse(value)?.Value)
        .OfType<DateTime>()
        .Where(date => date > start)
        .Distinct()
        .Order();

    /// <summary>The start of an observance: a transition.</summary>
    /// <param name="UtcTicks">The time in UTC, which can be out of the range of <see cref="DateTime"/> by less than a day.</param>
    /// <param name="OffsetTo">The offset from UTC after the transition.</param>
    /// <param name="OffsetFrom">The offset from UTC before the transition.</param>
    /// <param name="IsDaylight">Whether the observance is <c>DAYLIGHT</c>.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    public readonly record struct Onset(long UtcTicks, TimeSpan OffsetTo, TimeSpan OffsetFrom, bool IsDaylight);

    private sealed record Source(int Index, bool IsDaylight, TimeSpan OffsetTo, TimeSpan OffsetFrom, IEnumerator<DateTime> Onsets);
}
