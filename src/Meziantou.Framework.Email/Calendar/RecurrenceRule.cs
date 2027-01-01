using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Email.Calendar;

/// <summary>A recurrence rule of an iCalendar object (<c>RRULE</c>, [RFC 5545] 3.3.10), such as <c>FREQ=WEEKLY;BYDAY=MO,WE;COUNT=10</c>.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Email.Tests/CalendarTests.cs" ref:region="RecurrenceRule_GetOccurrences" ref:dedent="true">
/// var rule = RecurrenceRule.Parse("FREQ=MONTHLY;BYDAY=-1FR;COUNT=3")!;
/// var occurrences = rule.GetOccurrences(new DateTime(2026, 1, 30, 17, 0, 0)).ToList();
/// Assert.Equal([new DateTime(2026, 1, 30, 17, 0, 0), new DateTime(2026, 2, 27, 17, 0, 0), new DateTime(2026, 3, 27, 17, 0, 0)], occurrences);
/// </code>
/// </example>
public sealed class RecurrenceRule
{
    // December 31st, 9999, as a number of days from January 1st of the year 1
    private const long LastDay = 3_652_058;

    /// <summary>Gets or sets the frequency.</summary>
    public RecurrenceFrequency Frequency { get; set; } = RecurrenceFrequency.Daily;

    /// <summary>Gets or sets the interval between the periods: 2 for every other week of a weekly rule.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int Interval
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 1;

    /// <summary>Gets or sets the number of occurrences, or <see langword="null"/>.</summary>
    public int? Count { get; set; }

    /// <summary>Gets or sets the last date of the occurrences, or <see langword="null"/>.</summary>
    public CalendarDateTime? Until { get; set; }

    /// <summary>Gets the days of the week (<c>BYDAY</c>).</summary>
    public IList<RecurrenceDay> ByDay { get; } = [];

    /// <summary>Gets the days of the month, negative from the end (<c>BYMONTHDAY</c>).</summary>
    public IList<int> ByMonthDay { get; } = [];

    /// <summary>Gets the months, from 1 to 12 (<c>BYMONTH</c>).</summary>
    public IList<int> ByMonth { get; } = [];

    /// <summary>Gets the positions of the occurrences in each period, negative from the end (<c>BYSETPOS</c>).</summary>
    public IList<int> BySetPosition { get; } = [];

    /// <summary>Gets or sets the first day of the week (<c>WKST</c>).</summary>
    public DayOfWeek WeekStart { get; set; } = DayOfWeek.Monday;

    /// <summary>Gets the parts the rule has that the members do not read, by name. They are written back. <see cref="GetOccurrences"/> throws for the ones that change the occurrences: <c>BYHOUR</c>, <c>BYMINUTE</c>, <c>BYSECOND</c>, <c>BYYEARDAY</c>, <c>BYWEEKNO</c>, and <c>RSCALE</c> and <c>SKIP</c> ([RFC 7529]) with other values than their defaults, <c>GREGORIAN</c> and <c>OMIT</c>. It ignores the extensions.</summary>
    public IDictionary<string, string> OtherParts { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads a rule.</summary>
    /// <param name="value">The rule, such as <c>FREQ=MONTHLY;BYDAY=-1FR</c>.</param>
    /// <returns>The rule, or <see langword="null"/> when it is malformed, has no <c>FREQ</c>, has a part more than once, has both <c>COUNT</c> and <c>UNTIL</c>, or has a position in <c>BYDAY</c> (<c>1MO</c>) with a frequency other than <c>MONTHLY</c> and <c>YEARLY</c>.</returns>
    public static RecurrenceRule? Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var rule = new RecurrenceRule();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equal = part.IndexOf('=', StringComparison.Ordinal);
            if (equal <= 0)
            {
                return null;
            }

            var name = part[..equal].ToUpperInvariant();
            var text = part[(equal + 1)..];

            // [RFC 5545] 3.3.10: the parts must be specified only once
            if (!names.Add(name))
            {
                return null;
            }

            switch (name)
            {
                case "FREQ":
                    if (!Enum.TryParse<RecurrenceFrequency>(text, ignoreCase: true, out var frequency) || !Enum.IsDefined(frequency) || int.TryParse(text, CultureInfo.InvariantCulture, out _))
                    {
                        return null;
                    }

                    rule.Frequency = frequency;
                    break;
                case "INTERVAL":
                    if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var interval) || interval < 1)
                    {
                        return null;
                    }

                    rule.Interval = interval;
                    break;
                case "COUNT":
                    if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1)
                    {
                        return null;
                    }

                    rule.Count = count;
                    break;
                case "UNTIL":
                    rule.Until = CalendarDateTime.Parse(text);
                    if (rule.Until is null)
                    {
                        return null;
                    }

                    break;
                case "WKST":
                    var index = Array.FindIndex(RecurrenceDay.Names, day => day.Equals(text, StringComparison.OrdinalIgnoreCase));
                    if (index < 0)
                    {
                        return null;
                    }

                    rule.WeekStart = (DayOfWeek)index;
                    break;
                case "BYDAY":
                    foreach (var item in text.Split(','))
                    {
                        if (RecurrenceDay.Parse(item) is not { } day)
                        {
                            return null;
                        }

                        rule.ByDay.Add(day);
                    }

                    break;
                case "BYMONTHDAY" when !ParseNumbers(text, rule.ByMonthDay, 31):
                case "BYMONTH" when !ParseNumbers(text, rule.ByMonth, 12) || rule.ByMonth.Any(month => month < 1):
                case "BYSETPOS" when !ParseNumbers(text, rule.BySetPosition, 366):
                    return null;
                case "BYMONTHDAY" or "BYMONTH" or "BYSETPOS":
                    break;
                default:
                    rule.OtherParts[name] = text;
                    break;
            }
        }

        // [RFC 5545] 3.3.10: a rule cannot have both ends, and the days have a position only in a month or a year
        if (!names.Contains("FREQ") || (rule.Count is not null && rule.Until is not null) || rule.HasUnsupportedPosition())
        {
            return null;
        }

        return rule;
    }

    /// <summary>Returns the rule as it is written in a <c>RRULE</c> property.</summary>
    /// <returns>The rule.</returns>
    public override string ToString()
    {
        var builder = new StringBuilder("FREQ=").Append(Frequency.ToString().ToUpperInvariant());
        if (Interval != 1)
        {
            builder.Append(";INTERVAL=").Append(Interval.ToString(CultureInfo.InvariantCulture));
        }

        if (Count is { } count)
        {
            builder.Append(";COUNT=").Append(count.ToString(CultureInfo.InvariantCulture));
        }

        if (Until is { } until)
        {
            builder.Append(";UNTIL=").Append(until.ToString());
        }

        Append(builder, "BYMONTH", ByMonth);
        Append(builder, "BYMONTHDAY", ByMonthDay);
        if (ByDay.Count > 0)
        {
            builder.Append(";BYDAY=").AppendJoin(',', ByDay);
        }

        Append(builder, "BYSETPOS", BySetPosition);
        foreach (var (name, value) in OtherParts)
        {
            builder.Append(';').Append(name.ToUpperInvariant()).Append('=').Append(value);
        }

        if (WeekStart != DayOfWeek.Monday)
        {
            builder.Append(";WKST=").Append(RecurrenceDay.Names[(int)WeekStart]);
        }

        return builder.ToString();
    }

    /// <summary>Returns the start times of the occurrences, from the first one: <paramref name="start"/> (the <c>DTSTART</c> of the component), then the dates the rule gives, until <see cref="Count"/> occurrences or <see cref="Until"/>. A rule without an end has infinitely many occurrences: take the ones you need.</summary>
    /// <param name="start">The start of the first occurrence. The occurrences have its time of day and its kind.</param>
    /// <returns>The start times of the occurrences, in order.</returns>
    /// <exception cref="NotSupportedException">The rule has a frequency of less than a day, or a part of <see cref="OtherParts"/> that changes the occurrences (<c>BYHOUR</c>, <c>BYMINUTE</c>, <c>BYSECOND</c>, <c>BYYEARDAY</c>, <c>BYWEEKNO</c>, <c>RSCALE</c> other than <c>GREGORIAN</c>, <c>SKIP</c> other than <c>OMIT</c>), or a position in <see cref="ByDay"/> with a frequency other than monthly and yearly.</exception>
    public IEnumerable<DateTime> GetOccurrences(DateTime start) => GetPeriods(start).Where(period => period.IsOccurrence).Select(period => period.Date);

    /// <summary>Returns the occurrences, and the start of each period that has none: a caller that needs the occurrences before a time can stop at a rule that has none.</summary>
    /// <exception cref="NotSupportedException">The rule is not supported, as <see cref="GetOccurrences"/> describes.</exception>
    internal IEnumerable<(DateTime Date, bool IsOccurrence)> GetPeriods(DateTime start)
    {
        if (Frequency < RecurrenceFrequency.Daily)
        {
            throw new NotSupportedException($"The occurrences of a {Frequency} rule are not supported.");
        }

        foreach (var (name, supportedValue) in new (string, string?)[] { ("BYHOUR", null), ("BYMINUTE", null), ("BYSECOND", null), ("BYYEARDAY", null), ("BYWEEKNO", null), ("RSCALE", "GREGORIAN"), ("SKIP", "OMIT") })
        {
            // RSCALE=GREGORIAN and SKIP=OMIT are the defaults ([RFC 7529] 4.1)
            if (OtherParts.TryGetValue(name, out var value) && !string.Equals(value, supportedValue, StringComparison.OrdinalIgnoreCase))
            {
                throw new NotSupportedException($"The occurrences of a rule with {name}={value} are not supported.");
            }
        }

        if (HasUnsupportedPosition())
        {
            throw new NotSupportedException($"The positions of the days of a {Frequency} rule are not supported.");
        }

        return Enumerate(start);
    }

    private bool HasUnsupportedPosition() => Frequency is not (RecurrenceFrequency.Monthly or RecurrenceFrequency.Yearly) && ByDay.Any(day => day.Position != 0);

    /// <summary>
    /// Returns the number of periods in 400 years, the cycle of the Gregorian calendar (146,097 days, which are 20,871 weeks).
    /// Whatever the interval is, this number of consecutive periods of the rule covers all the positions in the cycle the rule
    /// reaches: when none of them has a date, no period has.
    /// </summary>
    private int GetPeriodsInCalendarCycle() => Frequency switch
    {
        RecurrenceFrequency.Daily => 146_097,
        RecurrenceFrequency.Weekly => 20_871,
        RecurrenceFrequency.Monthly => 4_800,
        _ => 400,
    };

    private IEnumerable<(DateTime Date, bool IsOccurrence)> Enumerate(DateTime start)
    {
        var until = Until?.Value;
        var untilDate = Until?.IsDate ?? false;
        var emitted = 0;
        if (Count is not null && Count <= 0)
        {
            yield break;
        }

        // DTSTART is the first occurrence ([RFC 5545] 3.8.5.3)
        yield return (start, true);
        if (Count is { } total && ++emitted >= total)
        {
            yield break;
        }

        var parts = new ByParts(this);
        var maxEmptyPeriods = GetPeriodsInCalendarCycle();
        var emptyPeriods = 0;
        for (long period = 0; ; period++)
        {
            if (!TryGetPeriod(start, period, out var periodStart))
            {
                yield break;
            }

            // The dates of a period are not before its start
            if (until is { } end && periodStart > end.Date)
            {
                yield break;
            }

            var dates = GetDates(parts, start, period, periodStart);
            if (dates.Count == 0)
            {
                if (++emptyPeriods >= maxEmptyPeriods)
                {
                    yield break;
                }

                yield return (periodStart, false);
                continue;
            }

            emptyPeriods = 0;
            foreach (var date in dates)
            {
                if (date.Ticks + start.TimeOfDay.Ticks > DateTime.MaxValue.Ticks)
                {
                    yield break;
                }

                var occurrence = DateTime.SpecifyKind(date + start.TimeOfDay, start.Kind);
                if (occurrence <= start)
                {
                    continue;
                }

                if (until is { } last && (untilDate ? occurrence.Date > last.Date : occurrence > last))
                {
                    yield break;
                }

                yield return (occurrence, true);
                if (Count is { } count && ++emitted >= count)
                {
                    yield break;
                }
            }
        }
    }

    /// <summary>Returns the first day of a week of a weekly rule, as a number of days from January 1st of the year 1. It is negative when the first week starts in the year before.</summary>
    private long GetFirstDayOfWeek(DateTime start, long period) => (start.Ticks / TimeSpan.TicksPerDay) - (((int)start.DayOfWeek - (int)WeekStart + 7) % 7) + (period * Interval * 7);

    /// <summary>Gets the first date of a period, or the first date of the calendar for a week that starts before it. Returns <see langword="false"/> when the period is after the last date.</summary>
    private bool TryGetPeriod(DateTime start, long period, out DateTime periodStart)
    {
        periodStart = default;
        var step = period * Interval;
        try
        {
            switch (Frequency)
            {
                case RecurrenceFrequency.Daily:
                    periodStart = start.Date.AddDays(step);
                    break;
                case RecurrenceFrequency.Weekly:
                    var firstDay = GetFirstDayOfWeek(start, period);
                    if (firstDay > LastDay)
                    {
                        return false;
                    }

                    periodStart = new DateTime(Math.Max(firstDay, 0) * TimeSpan.TicksPerDay);
                    break;
                case RecurrenceFrequency.Monthly:
                    if (step > 120_000)
                    {
                        return false;
                    }

                    periodStart = new DateTime(start.Year, start.Month, 1).AddMonths((int)step);
                    break;
                default:
                    if (start.Year + step > 9999)
                    {
                        return false;
                    }

                    periodStart = new DateTime(start.Year + (int)step, 1, 1);
                    break;
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        return true;
    }

    /// <summary>Returns the dates of a period, in order, after the BYxxx parts and BYSETPOS.</summary>
    private List<DateTime> GetDates(ByParts parts, DateTime start, long period, DateTime periodStart)
    {
        var dates = new List<DateTime>();
        switch (Frequency)
        {
            case RecurrenceFrequency.Daily:
                if (parts.MatchesMonth(periodStart) && parts.MatchesMonthDay(periodStart) && (!parts.HasDays || parts.ContainsDay(periodStart.DayOfWeek)))
                {
                    dates.Add(periodStart);
                }

                break;
            case RecurrenceFrequency.Weekly:
                // The first and the last weeks can have days that are not in the calendar
                var firstDay = GetFirstDayOfWeek(start, period);
                for (var day = Math.Max(firstDay, 0); day < firstDay + 7 && day <= LastDay; day++)
                {
                    var date = new DateTime(day * TimeSpan.TicksPerDay);
                    var matchesDay = parts.HasDays ? parts.ContainsDay(date.DayOfWeek) : date.DayOfWeek == start.DayOfWeek;
                    if (matchesDay && parts.MatchesMonth(date) && parts.MatchesMonthDay(date))
                    {
                        dates.Add(date);
                    }
                }

                break;
            case RecurrenceFrequency.Monthly:
                if (parts.MatchesMonth(periodStart))
                {
                    dates.AddRange(GetDaysOfMonth(parts, start, periodStart.Year, periodStart.Month));
                }

                break;
            default:
                if (parts.Months.Length > 0)
                {
                    foreach (var month in parts.Months)
                    {
                        dates.AddRange(GetDaysOfMonth(parts, start, periodStart.Year, month));
                    }
                }
                else if (parts.HasDays)
                {
                    // The days of the week in the year, at their positions in the year
                    dates.AddRange(GetDaysOfWeek(parts, new DateTime(periodStart.Year, 1, 1), new DateTime(periodStart.Year, 12, 31)).Where(parts.MatchesMonthDay));
                }
                else if (parts.MonthDays.Length > 0)
                {
                    for (var month = 1; month <= 12; month++)
                    {
                        dates.AddRange(GetDaysOfMonth(parts, start, periodStart.Year, month));
                    }
                }
                else if (start.Day <= DateTime.DaysInMonth(periodStart.Year, start.Month))
                {
                    dates.Add(new DateTime(periodStart.Year, start.Month, start.Day));
                }

                break;
        }

        if (dates.Count == 0)
        {
            return dates;
        }

        dates = [.. dates.Distinct().Order()];
        if (parts.SetPositions.Length == 0)
        {
            return dates;
        }

        var selected = new List<DateTime>();
        foreach (var position in parts.SetPositions)
        {
            var index = position > 0 ? position - 1 : dates.Count + position;
            if (position != 0 && index >= 0 && index < dates.Count)
            {
                selected.Add(dates[index]);
            }
        }

        return [.. selected.Distinct().Order()];
    }

    private static List<DateTime> GetDaysOfMonth(ByParts parts, DateTime start, int year, int month)
    {
        var first = new DateTime(year, month, 1);
        var last = new DateTime(year, month, DateTime.DaysInMonth(year, month));
        var result = new List<DateTime>();
        if (parts.HasDays)
        {
            result.AddRange(GetDaysOfWeek(parts, first, last).Where(parts.MatchesMonthDay));
        }
        else if (parts.MonthDays.Length > 0)
        {
            foreach (var day in parts.MonthDays)
            {
                var value = day > 0 ? day : last.Day + day + 1;
                if (value >= 1 && value <= last.Day)
                {
                    result.Add(new DateTime(year, month, value));
                }
            }
        }
        else if (start.Day <= last.Day)
        {
            result.Add(new DateTime(year, month, start.Day));
        }

        return result;
    }

    /// <summary>Returns the days of BYDAY between two dates: all of them for a day without a position, else the day at its position (negative from the end).</summary>
    private static IEnumerable<DateTime> GetDaysOfWeek(ByParts parts, DateTime first, DateTime last)
    {
        for (var day = DayOfWeek.Sunday; day <= DayOfWeek.Saturday; day++)
        {
            if (!parts.ContainsDay(day))
            {
                continue;
            }

            var date = first.AddDays(((int)day - (int)first.DayOfWeek + 7) % 7);
            var count = ((last - date).Days / 7) + 1;
            for (var i = 0; i < count; i++)
            {
                if (parts.MatchesPosition(day, i, count))
                {
                    yield return date.AddDays(i * 7);
                }
            }
        }
    }

    private static bool ParseNumbers(string text, IList<int> values, int max)
    {
        foreach (var item in text.Split(','))
        {
            if (!int.TryParse(item.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) || value == 0 || value < -max || value > max)
            {
                return false;
            }

            values.Add(value);
        }

        return true;
    }

    private static void Append(StringBuilder builder, string name, IList<int> values)
    {
        if (values.Count > 0)
        {
            builder.Append(';').Append(name).Append('=').AppendJoin(',', values.Select(value => value.ToString(CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>
    /// The BYxxx parts of a rule, without the repeated values. The lists of a rule can be as long as its text and the parts are
    /// evaluated in each period: the work of a period must not depend on the lengths of the lists.
    /// </summary>
    private sealed class ByParts
    {
        // A year has at most 53 occurrences of a day of the week
        private const int MaxPosition = 53;

        // For each day of the week, the bit i is the position i + 1 (from the start or from the end)
        private readonly ulong[] _positionsFromStart = new ulong[7];
        private readonly ulong[] _positionsFromEnd = new ulong[7];
        private readonly bool[] _days = new bool[7];

        // The bit i is the day i of the month (from the start or from the end)
        private readonly uint _monthDaysFromStart;
        private readonly uint _monthDaysFromEnd;

        public ByParts(RecurrenceRule rule)
        {
            HasDays = rule.ByDay.Count > 0;
            foreach (var (day, position) in rule.ByDay)
            {
                if (!Enum.IsDefined(day))
                {
                    continue;
                }

                _days[(int)day] = true;
                switch (position)
                {
                    case 0:
                        _positionsFromStart[(int)day] = ulong.MaxValue;
                        break;
                    case > 0 and <= MaxPosition:
                        _positionsFromStart[(int)day] |= 1uL << (position - 1);
                        break;
                    case < 0 and >= -MaxPosition:
                        _positionsFromEnd[(int)day] |= 1uL << (-position - 1);
                        break;
                }
            }

            Months = [.. rule.ByMonth.Distinct().Order()];
            MonthDays = [.. rule.ByMonthDay.Distinct()];
            foreach (var day in MonthDays)
            {
                switch (day)
                {
                    case > 0 and <= 31:
                        _monthDaysFromStart |= 1u << day;
                        break;
                    case < 0 and >= -31:
                        _monthDaysFromEnd |= 1u << -day;
                        break;
                }
            }

            SetPositions = [.. rule.BySetPosition.Distinct()];
        }

        public bool HasDays { get; }

        public int[] Months { get; }

        public int[] MonthDays { get; }

        public int[] SetPositions { get; }

        public bool ContainsDay(DayOfWeek day) => _days[(int)day];

        /// <summary>Indicates whether BYDAY selects the day at an index among the <paramref name="count"/> occurrences of a day of the week in a month or a year.</summary>
        public bool MatchesPosition(DayOfWeek day, int index, int count) => (_positionsFromStart[(int)day] & (1uL << index)) != 0 || (_positionsFromEnd[(int)day] & (1uL << (count - index - 1))) != 0;

        public bool MatchesMonth(DateTime date) => Months.Length == 0 || Months.AsSpan().Contains(date.Month);

        public bool MatchesMonthDay(DateTime date)
        {
            if (MonthDays.Length == 0)
            {
                return true;
            }

            var dayFromEnd = DateTime.DaysInMonth(date.Year, date.Month) - date.Day + 1;
            return (_monthDaysFromStart & (1u << date.Day)) != 0 || (_monthDaysFromEnd & (1u << dayFromEnd)) != 0;
        }
    }
}
