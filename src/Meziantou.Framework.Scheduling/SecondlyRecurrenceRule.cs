namespace Meziantou.Framework.Scheduling;

/// <summary>Represents a secondly recurrence rule.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Scheduling.Tests/RecurrenceRuleTests.cs" ref:region="SecondlyRecurrenceRule_Example" ref:dedent="true">
/// // Every 30 seconds, 10 times
/// var rrule = RecurrenceRule.Parse("FREQ=SECONDLY;INTERVAL=30;COUNT=10");
/// var nextOccurrences = rrule.GetNextOccurrences(new DateTime(2024, 01, 01, 09, 00, 00)).ToArray();
///
/// Assert.HasCount(10, nextOccurrences);
/// Assert.Equal(new DateTime(2024, 01, 01, 09, 00, 30), nextOccurrences[1]);
/// </code>
/// </example>
public sealed record SecondlyRecurrenceRule : RecurrenceRule
{
    internal SecondlyRecurrenceRule()
    {
    }

    /// <summary>Limits occurrences to specific days of the week.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public IReadOnlyList<DayOfWeek> ByWeekDays
    {
        get;
        init => field = CopyDays(value);
    } = [];

    /// <summary>Limits occurrences to specific days of the year (1-366, -1 to -366).</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public IReadOnlyList<int> ByYearDays
    {
        get;
        init => field = CopyValues(value, "BYYEARDAY", min: 1, max: 366, allowNegative: true);
    } = [];

    private protected override IEnumerable<DateTime> GetNextOccurrencesInternal(DateTime startDate, DateTime? endBound)
    {
        return RecurrenceRuleEvaluator.Evaluate(Frequency.Secondly, this, startDate, endBound, weekDays: ByWeekDays, months: ByMonths, monthDays: ByMonthDays, yearDays: ByYearDays);
    }

    /// <inheritdoc />
    public override string Text
    {
        get
        {
            var sb = new StringBuilder();
            sb.Append("FREQ=SECONDLY");

            if (Interval != 1)
            {
                sb.Append(";INTERVAL=");
                sb.Append(Interval.ToString(CultureInfo.InvariantCulture));
            }

            if (EndDate.HasValue)
            {
                sb.Append(";UNTIL=");
                sb.Append(EndDateText);
            }

            if (Occurrences.HasValue)
            {
                sb.Append(";COUNT=");
                sb.Append(Occurrences.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (WeekStart != DefaultFirstDayOfWeek)
            {
                sb.Append(";WKST=");
                sb.Append(Utilities.DayOfWeekToString(WeekStart));
            }

            if (!IsEmpty(ByMonths))
            {
                sb.Append(";BYMONTH=");
                AppendValues(sb, ByMonths);
            }

            if (!IsEmpty(ByYearDays))
            {
                sb.Append(";BYYEARDAY=");
                AppendValues(sb, ByYearDays);
            }

            if (!IsEmpty(ByMonthDays))
            {
                sb.Append(";BYMONTHDAY=");
                AppendValues(sb, ByMonthDays);
            }

            if (!IsEmpty(ByWeekDays))
            {
                sb.Append(";BYDAY=");
                sb.AppendJoin(',', ByWeekDays.Select(Utilities.DayOfWeekToString));
            }

            if (!IsEmpty(ByHours))
            {
                sb.Append(";BYHOUR=");
                AppendValues(sb, ByHours);
            }

            if (!IsEmpty(ByMinutes))
            {
                sb.Append(";BYMINUTE=");
                AppendValues(sb, ByMinutes);
            }

            if (!IsEmpty(BySeconds))
            {
                sb.Append(";BYSECOND=");
                AppendValues(sb, BySeconds);
            }

            if (!IsEmpty(BySetPositions))
            {
                sb.Append(";BYSETPOS=");
                AppendValues(sb, BySetPositions);
            }

            AppendExtensionParts(sb);
            return sb.ToString();
        }
    }

    /// <inheritdoc />
    public bool Equals([NotNullWhen(true)] SecondlyRecurrenceRule? other) => base.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => base.GetHashCode();
}
