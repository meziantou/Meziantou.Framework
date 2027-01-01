using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>
/// Converts a <see cref="TimeZoneInfo"/> whose identifier is not in the time zone database (such as a zone created by
/// <see cref="TimeZoneInfo.CreateCustomTimeZone(string, TimeSpan, string, string)"/>) to a zone of the engine. A zone
/// without daylight saving time is an offset time zone ("+05:00"). Otherwise, the transitions of the adjustment rules are
/// read from the <see cref="TimeZoneInfo"/>, and the last rule, when it never ends, repeats every year.
/// </summary>
internal static class TimeZoneInfoConverter
{
    private const long SecondsPerDay = CalendarMath.SecondsPerDay;

    /// <summary>The last second of the range of <see cref="DateTimeOffset"/>, which is the range of the offsets of a <see cref="TimeZoneInfo"/>.</summary>
    private const long MaxEpochSeconds = 253_402_300_799; // 9999-12-31T23:59:59Z

    /// <summary>The range of the transitions read from a zone whose last rule cannot be expressed as a recurring rule.</summary>
    private const int FallbackFirstYear = 1900;

    private const int FallbackLastYear = 2200;

    private static readonly ConditionalWeakTable<TimeZoneInfo, NamedTimeZone> Cache = [];

    /// <summary>Gets the zone of a <see cref="TimeZoneInfo"/>; the result is cached for the lifetime of the instance.</summary>
    public static TimeZoneIdentifier Convert(TimeZoneInfo timeZone)
    {
        var zone = Cache.GetValue(timeZone, CreateZone);
        return new TimeZoneIdentifier(zone.Id, zone.Id, zone);
    }

    /// <summary>
    /// Gets whether a zone is an offset time zone created by <see cref="Convert"/>. The identifier is not enough: a
    /// <see cref="TimeZoneInfo"/> with daylight saving time can have an identifier such as "+01:00".
    /// </summary>
    public static bool IsOffsetTimeZone(TimeZoneIdentifier timeZone) => timeZone.Identifier is ['+' or '-', ..] && timeZone.Zone.IsFixed;

    private static NamedTimeZone CreateZone(TimeZoneInfo timeZone)
    {
        var rules = timeZone.GetAdjustmentRules();
        var baseOffset = ToSeconds(timeZone.BaseUtcOffset);
        if (!timeZone.SupportsDaylightSavingTime || rules.Length == 0)
            return new NamedTimeZone(FormatOffset(baseOffset), [new TimeZoneLocalTimeType(baseOffset, IsDaylightSavingTime: false, "")], initialType: 0, [], [], rule: null);

        var builder = new Builder(timeZone);
        var firstYear = Math.Max(DateTime.MinValue.Year + 1, rules[0].DateStart.Year - 1);
        var lastRule = rules[^1];
        TimeZoneRecurringRule? recurringRule = null;
        int lastYear;
        if (lastRule.DateEnd.Year == DateTime.MaxValue.Year)
        {
            var ruleFirstYear = Math.Max(firstYear, lastRule.DateStart.Year) + 1;
            recurringRule = CreateRecurringRule(timeZone, lastRule, ruleFirstYear, builder);
            if (recurringRule is null)
            {
                firstYear = Math.Max(firstYear, FallbackFirstYear);

                // The rules that start in the last years of the range have no recurring rule: read them up to the year 9999
                lastYear = Math.Max(FallbackLastYear, ruleFirstYear + 2);
            }
            else
            {
                lastYear = ruleFirstYear - 1;
            }
        }
        else
        {
            lastYear = lastRule.DateEnd.Year + 1;
        }

        // A transition of the last local year can be in the first day of the next year of UTC
        var start = DaysFromYear(firstYear) * SecondsPerDay;
        var end = Math.Min((DaysFromYear(lastYear + 1) + 1) * SecondsPerDay, MaxEpochSeconds);
        var initialType = builder.GetTypeIndex(start);
        var times = new List<long>();
        var transitionTypes = new List<byte>();
        try
        {
            ReadTransitions(builder, start, end, GetRuleTimes(timeZone, rules, firstYear, lastYear), times, transitionTypes);
        }
        catch (ArgumentOutOfRangeException) when (end == MaxEpochSeconds)
        {
            // .NET 10 has no offset for the year 9999 when one of its transitions is after the range: keep the transitions before it
        }

        return new NamedTimeZone(timeZone.Id, [.. builder.Types], initialType, [.. times], [.. transitionTypes], recurringRule);
    }

    /// <summary>
    /// Reads the transitions after <paramref name="start"/>, up to <paramref name="end"/>. The offset is read every day, and at
    /// the instants of the adjustment rules (<paramref name="ruleTimes"/>): two transitions can be on the same day.
    /// </summary>
    private static void ReadTransitions(Builder builder, long start, long end, List<long> ruleTimes, List<long> times, List<byte> transitionTypes)
    {
        var ruleTimeIndex = 0;
        var nextRuleTime = GetNextRuleTime(start);
        var nextDay = start + SecondsPerDay;
        var previousTime = start;
        var previousOffset = builder.GetOffset(start);
        while (previousTime < end)
        {
            var time = Math.Min(nextDay, end);
            if (nextRuleTime <= time)
            {
                time = nextRuleTime;
                nextRuleTime = GetNextRuleTime(time);
            }

            if (time == nextDay)
            {
                nextDay += SecondsPerDay;
            }

            var low = previousTime;
            previousTime = time;
            var offset = builder.GetOffset(time);
            if (offset == previousOffset)
                continue;

            // The transition is the first second after the previous time whose offset is the new one
            var high = time;
            while (high - low > 1)
            {
                var middle = low + ((high - low) / 2);
                if (builder.GetOffset(middle) == previousOffset)
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }

            times.Add(high);
            transitionTypes.Add(checked((byte)builder.GetTypeIndex(high)));
            previousOffset = offset;
        }

        long GetNextRuleTime(long time)
        {
            while (ruleTimeIndex < ruleTimes.Count && ruleTimes[ruleTimeIndex] <= time)
            {
                ruleTimeIndex++;
            }

            return ruleTimeIndex < ruleTimes.Count ? ruleTimes[ruleTimeIndex] : long.MaxValue;
        }
    }

    /// <summary>
    /// Gets the instants, sorted, where the offset can change according to the adjustment rules: the bounds of the rules, and
    /// the start and the end of the daylight saving time of each year. The instant of a local time depends on the offset in
    /// effect, so each local time gives two instants: the <see cref="TimeZoneInfo"/> tells which one is a transition.
    /// </summary>
    private static List<long> GetRuleTimes(TimeZoneInfo timeZone, TimeZoneInfo.AdjustmentRule[] rules, int firstYear, int lastYear)
    {
        var result = new List<long>();
        foreach (var rule in rules)
        {
            var standardOffset = ToSeconds(timeZone.BaseUtcOffset + rule.BaseUtcOffsetDelta);
            var daylightOffset = standardOffset + ToSeconds(rule.DaylightDelta);
            AddLocalTime(CalendarMath.DaysFromCivil(rule.DateStart.Year, rule.DateStart.Month, rule.DateStart.Day) * SecondsPerDay);
            AddLocalTime((CalendarMath.DaysFromCivil(rule.DateEnd.Year, rule.DateEnd.Month, rule.DateEnd.Day) + 1) * SecondsPerDay);
            if (rule.DaylightDelta == TimeSpan.Zero || !TryCreateEntry(rule.DaylightTransitionStart, saveSeconds: 0, typeIndex: 0, out var startEntry) || !TryCreateEntry(rule.DaylightTransitionEnd, saveSeconds: 0, typeIndex: 0, out var endEntry))
                continue;

            var ruleLastYear = Math.Min(rule.DateEnd.Year, lastYear + 1);
            for (var year = Math.Max(rule.DateStart.Year, firstYear - 1); year <= ruleLastYear; year++)
            {
                AddTransition(startEntry, year);
                AddTransition(endEntry, year);
            }

            void AddTransition(TimeZoneRuleEntry entry, int year)
            {
                // February 29 is the last day of February in the other years
                if (entry.DayKind is TimeZoneRuleDayKind.DayOfMonth)
                {
                    entry = entry with { Day = (byte)Math.Min(entry.Day, CalendarMath.DaysInMonth(year, entry.Month)) };
                }

                AddLocalTime(entry.GetLocalSeconds(year));
            }

            void AddLocalTime(long localSeconds)
            {
                result.Add(localSeconds - standardOffset);
                result.Add(localSeconds - daylightOffset);
            }
        }

        result.Sort();
        return result;
    }

    /// <summary>Expresses an adjustment rule that never ends as a recurring rule, or returns null when the rule does not give the offsets of the zone.</summary>
    private static TimeZoneRecurringRule? CreateRecurringRule(TimeZoneInfo timeZone, TimeZoneInfo.AdjustmentRule rule, int firstYear, Builder builder)
    {
        if (rule.DaylightDelta == TimeSpan.Zero || firstYear + 2 > DateTime.MaxValue.Year)
            return null;

        var standardOffset = ToSeconds(timeZone.BaseUtcOffset + rule.BaseUtcOffsetDelta);
        var save = ToSeconds(rule.DaylightDelta);
        var daylightType = builder.GetTypeIndex(standardOffset + save, isDaylightSavingTime: true);
        var standardType = builder.GetTypeIndex(standardOffset, isDaylightSavingTime: false);
        if (!TryCreateEntry(rule.DaylightTransitionStart, save, daylightType, out var startEntry) || !TryCreateEntry(rule.DaylightTransitionEnd, saveSeconds: 0, standardType, out var endEntry))
            return null;

        var result = new TimeZoneRecurringRule(firstYear, standardOffset, [startEntry, endEntry]);

        // Check the rule against the TimeZoneInfo, which knows the exact semantics of its adjustment rules
        Span<long> times = stackalloc long[2];
        Span<int> types = stackalloc int[2];
        for (var year = firstYear; year <= firstYear + 1; year++)
        {
            var count = result.GetTransitions(year, times, types);
            for (var i = 0; i < count; i++)
            {
                var expectedBefore = i == 0 ? (types[1] == daylightType ? standardOffset + save : standardOffset) : builder.Types[types[i - 1]].OffsetSeconds;
                if (builder.GetOffset(times[i]) != builder.Types[types[i]].OffsetSeconds || builder.GetOffset(times[i] - 1) != expectedBefore)
                    return null;
            }
        }

        return result;
    }

    private static bool TryCreateEntry(TimeZoneInfo.TransitionTime transition, int saveSeconds, int typeIndex, out TimeZoneRuleEntry entry)
    {
        // A transition at a fractional second (such as 23:59:59.999) happens at the next second
        var atSeconds = (int)((transition.TimeOfDay.TimeOfDay.Ticks + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond);
        var month = (byte)transition.Month;
        var weekday = (byte)transition.DayOfWeek;

        // The times of the adjustment rules are the local wall clock times
        entry = transition switch
        {
            { IsFixedDateRule: true } => new TimeZoneRuleEntry(month, TimeZoneRuleDayKind.DayOfMonth, (byte)transition.Day, Weekday: 0, atSeconds, TimeZoneTimeKind.Wall, saveSeconds, typeIndex),
            { Week: >= 5 } => new TimeZoneRuleEntry(month, TimeZoneRuleDayKind.LastWeekday, Day: 0, weekday, atSeconds, TimeZoneTimeKind.Wall, saveSeconds, typeIndex),
            _ => new TimeZoneRuleEntry(month, TimeZoneRuleDayKind.WeekdayOnOrAfter, (byte)(((transition.Week - 1) * 7) + 1), weekday, atSeconds, TimeZoneTimeKind.Wall, saveSeconds, typeIndex),
        };

        return transition.Month is >= 1 and <= 12;
    }

    private static long DaysFromYear(int year) => CalendarMath.DaysFromCivil(year, 1, 1);

    private static int ToSeconds(TimeSpan value) => (int)(value.Ticks / TimeSpan.TicksPerSecond);

    private static string FormatOffset(int offsetSeconds)
    {
        var minutes = Math.Abs(offsetSeconds) / 60;
        return string.Create(CultureInfo.InvariantCulture, $"{(offsetSeconds < 0 ? '-' : '+')}{minutes / 60:00}:{minutes % 60:00}");
    }

    /// <summary>Reads the offsets of a <see cref="TimeZoneInfo"/> and collects the local time types.</summary>
    private sealed class Builder(TimeZoneInfo timeZone)
    {
        public List<TimeZoneLocalTimeType> Types { get; } = [];

        public int GetOffset(long epochSeconds) => ToSeconds(timeZone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(epochSeconds)));

        public int GetTypeIndex(long epochSeconds)
        {
            var instant = DateTimeOffset.FromUnixTimeSeconds(epochSeconds);
            return GetTypeIndex(ToSeconds(timeZone.GetUtcOffset(instant)), timeZone.IsDaylightSavingTime(instant));
        }

        public int GetTypeIndex(int offsetSeconds, bool isDaylightSavingTime)
        {
            for (var i = 0; i < Types.Count; i++)
            {
                if (Types[i].OffsetSeconds == offsetSeconds && Types[i].IsDaylightSavingTime == isDaylightSavingTime)
                    return i;
            }

            Types.Add(new TimeZoneLocalTimeType(offsetSeconds, isDaylightSavingTime, ""));
            return Types.Count - 1;
        }
    }
}
