namespace Meziantou.Framework.Scheduling;

/// <summary>Represents a yearly recurrence rule.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Scheduling.Tests/RecurrenceRuleTests.cs" ref:region="YearlyRecurrenceRule_Example" ref:dedent="true">
/// // Every January 1st
/// var rrule = RecurrenceRule.Parse("FREQ=YEARLY;BYMONTH=1;BYMONTHDAY=1");
/// var nextOccurrences = rrule.GetNextOccurrences(new DateTime(2024, 06, 01, 09, 00, 00)).Take(2).ToArray();
///
/// Assert.Equal(
///     [
///         new DateTime(2025, 01, 01, 09, 00, 00),
///         new DateTime(2026, 01, 01, 09, 00, 00),
///     ],
///     nextOccurrences);
/// </code>
/// </example>
public sealed record YearlyRecurrenceRule : RecurrenceRule
{
    internal YearlyRecurrenceRule()
    {
    }

    /// <summary>Limits occurrences to specific days of the week with optional ordinal positions.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public IReadOnlyList<ByDay>? ByWeekDays
    {
        get;
        init => field = CopyDays(value);
    }

    /// <summary>Limits occurrences to specific weeks of the year (1-53, -53 to -1), numbered as RFC 5545 defines using <see cref="RecurrenceRule.WeekStart"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public IReadOnlyList<int>? ByWeekNumbers
    {
        get;
        init => field = CopyValues(value, "BYWEEKNO", min: 1, max: 53, allowNegative: true);
    }

    /// <summary>Limits occurrences to specific days of the year (1-366).</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public IReadOnlyList<int>? ByYearDays
    {
        get;
        init => field = CopyValues(value, "BYYEARDAY", min: 1, max: 366, allowNegative: true);
    }

    private protected override IEnumerable<DateTime> GetNextOccurrencesInternal(DateTime startDate, DateTime? endBound)
    {
        return RecurrenceRuleEvaluator.Evaluate(Frequency.Yearly, this, startDate, endBound, byDays: ByWeekDays, months: ByMonths, monthDays: ByMonthDays, yearDays: ByYearDays, weekNumbers: ByWeekNumbers);
    }

    /// <inheritdoc />
    public override string Text
    {
        get
        {
            var sb = new StringBuilder();
            sb.Append("FREQ=YEARLY");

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

            if (!IsEmpty(ByWeekNumbers))
            {
                sb.Append(";BYWEEKNO=");
                AppendValues(sb, ByWeekNumbers);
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
                sb.AppendJoin(',', ByWeekDays);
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
    public bool Equals([NotNullWhen(true)] YearlyRecurrenceRule? other) => base.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => base.GetHashCode();
}
