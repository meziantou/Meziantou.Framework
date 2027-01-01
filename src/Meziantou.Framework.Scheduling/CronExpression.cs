#if NETCOREAPP3_0_OR_GREATER
using System.Numerics;
#endif
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Scheduling;

/// <summary>Represents a cron expression.</summary>
/// <remarks>
/// Two expressions are equal when their fields select the same values, whatever their text: <c>*/15 * * * *</c> is equal to
/// <c>0,15,30,45 * * * *</c>, and <c>@daily</c> to <c>0 0 * * *</c>. Expressions that are written with different special
/// values, such as <c>0 0 29 2 *</c> and <c>0 0 L 2 *</c>, are not equal even when they happen to match the same dates.
/// An expression holds no time zone: it is evaluated in the time zone given to <c>GetNextOccurrences</c>.
/// </remarks>
public sealed class CronExpression : IRecurrenceRule, IEquatable<CronExpression>
#if NET7_0_OR_GREATER
    , IParsable<CronExpression>, ISpanParsable<CronExpression>
#endif
{
    // The first year an explicit year field can contain
    private const int MinYear = 1970;

    // The last year representable by DateTime
    private const int MaxYear = 9999;

    // The special values of the day-of-month field are stored as bits: bits 0-30 are L-0 to L-30 (L is L-0),
    // bit 31 is LW, and bits 32-62 are 1W to 31W.
    private const int DayOfMonthLastOffsetBit = 0;
    private const int DayOfMonthLastWeekdayBit = 31;

    // The special values of the day-of-week field are stored as bits: bits 0-6 are 0L to 6L,
    // and bits 7-41 are 0#1 to 6#5, five bits per day of the week.
    private const int DayOfWeekLastBit = 0;
    private const int DayOfWeekNthBit = 7;

    private static readonly string[] MonthNames = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];
    private static readonly string[] DayOfWeekNames = ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT"];

    private readonly string _expression;
    private readonly CronField _seconds;
    private readonly CronField _minutes;
    private readonly CronField _hours;
    private readonly CronField _dayOfMonth;
    private readonly CronField _month;
    private readonly CronField _dayOfWeek;
    private readonly CronField _year;

    // The values of the time fields, where bit n is set when the value n matches. They are never empty.
    private readonly ulong _secondMask;
    private readonly ulong _minuteMask;
    private readonly ulong _hourMask;

    // Created by the first enumeration that needs more than the month following its start. Threads that race create equal calendars.
    private MatchingCalendar? _calendar;

    private CronExpression(string expression, CronField seconds, CronField minutes, CronField hours, CronField dayOfMonth, CronField month, CronField dayOfWeek, CronField year)
    {
        _expression = expression;
        _seconds = seconds;
        _minutes = minutes;
        _hours = hours;
        _dayOfMonth = dayOfMonth;
        _month = month;
        _dayOfWeek = dayOfWeek;
        _year = year;
        _secondMask = seconds.GetMask(maxValue: 59);
        _minuteMask = minutes.GetMask(maxValue: 59);
        _hourMask = hours.GetMask(maxValue: 23);
    }

    public static CronExpression Parse(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return Parse(expression.AsSpan());
    }

    public static bool TryParse([NotNullWhen(true)] string? expression, [NotNullWhen(true)] out CronExpression? cronExpression)
    {
        if (expression is null)
        {
            cronExpression = null;
            return false;
        }

        return TryParse(expression.AsSpan(), out cronExpression);
    }

    public static CronExpression Parse(ReadOnlySpan<char> expression)
    {
        if (TryParse(expression, out var cronExpression))
            return cronExpression;

        throw new FormatException($"The cron expression '{expression}' is not valid.");
    }

    public static bool TryParse(ReadOnlySpan<char> expression, [NotNullWhen(true)] out CronExpression? cronExpression)
    {
        cronExpression = null;

        if (expression.IsEmpty)
            return false;

        // Only the characters that separate the fields are trimmed, so that the fields and the ends of the expression accept the same whitespace
        expression = TrimFieldSeparators(expression);

        // Handle predefined schedules
        if (expression.Length > 0 && expression[0] == '@')
        {
            return TryParsePredefined(expression, out cronExpression);
        }

        // Split by spaces and tabs
        Span<Range> ranges = stackalloc Range[7];
        var count = 0;
        var index = 0;
        while (index < expression.Length)
        {
            if (IsFieldSeparator(expression[index]))
            {
                index++;
                continue;
            }

            if (count == ranges.Length)
                return false;

            var fieldStart = index;
            while (index < expression.Length && !IsFieldSeparator(expression[index]))
            {
                index++;
            }

            ranges[count] = new Range(fieldStart, index);
            count++;
        }

        if (count < 5)
            return false;

        CronField seconds;
        CronField minutes;
        CronField hours;
        CronField dayOfMonth;
        CronField month;
        CronField dayOfWeek;
        CronField year;

        if (count is 5)
        {
            // Standard: min hour dom month dow
            seconds = CronField.CreateValue(CronFieldKind.Seconds, 0);

            if (!TryParseField(expression[ranges[0]], CronFieldKind.Minutes, out minutes))
                return false;
            if (!TryParseField(expression[ranges[1]], CronFieldKind.Hours, out hours))
                return false;
            if (!TryParseField(expression[ranges[2]], CronFieldKind.DayOfMonth, out dayOfMonth))
                return false;
            if (!TryParseField(expression[ranges[3]], CronFieldKind.Month, out month))
                return false;
            if (!TryParseField(expression[ranges[4]], CronFieldKind.DayOfWeek, out dayOfWeek))
                return false;

            year = CronField.All;
        }
        else if (count is 6)
        {
            // With seconds: sec min hour dom month dow
            if (!TryParseField(expression[ranges[0]], CronFieldKind.Seconds, out seconds))
                return false;
            if (!TryParseField(expression[ranges[1]], CronFieldKind.Minutes, out minutes))
                return false;
            if (!TryParseField(expression[ranges[2]], CronFieldKind.Hours, out hours))
                return false;
            if (!TryParseField(expression[ranges[3]], CronFieldKind.DayOfMonth, out dayOfMonth))
                return false;
            if (!TryParseField(expression[ranges[4]], CronFieldKind.Month, out month))
                return false;
            if (!TryParseField(expression[ranges[5]], CronFieldKind.DayOfWeek, out dayOfWeek))
                return false;

            year = CronField.All;
        }
        else // count == 7
        {
            // With seconds and year: sec min hour dom month dow year
            if (!TryParseField(expression[ranges[0]], CronFieldKind.Seconds, out seconds))
                return false;
            if (!TryParseField(expression[ranges[1]], CronFieldKind.Minutes, out minutes))
                return false;
            if (!TryParseField(expression[ranges[2]], CronFieldKind.Hours, out hours))
                return false;
            if (!TryParseField(expression[ranges[3]], CronFieldKind.DayOfMonth, out dayOfMonth))
                return false;
            if (!TryParseField(expression[ranges[4]], CronFieldKind.Month, out month))
                return false;
            if (!TryParseField(expression[ranges[5]], CronFieldKind.DayOfWeek, out dayOfWeek))
                return false;
            if (!TryParseField(expression[ranges[6]], CronFieldKind.Year, out year))
                return false;
        }

        cronExpression = new CronExpression(expression.ToString(), seconds, minutes, hours, dayOfMonth, month, dayOfWeek, year);
        return true;
    }

    private static bool IsFieldSeparator(char c) => c is ' ' or '\t';

    private static ReadOnlySpan<char> TrimFieldSeparators(ReadOnlySpan<char> value)
    {
        var start = 0;
        while (start < value.Length && IsFieldSeparator(value[start]))
        {
            start++;
        }

        var end = value.Length;
        while (end > start && IsFieldSeparator(value[end - 1]))
        {
            end--;
        }

        return value[start..end];
    }

    // Compares the text with an upper-case ASCII literal. Only ASCII letters are folded, so that no culture or Unicode case
    // mapping can match a look-alike character, such as 'ſ' for 'S' or 'ı' for 'I', on any target framework.
    private static bool EqualsAsciiIgnoreCase(ReadOnlySpan<char> value, string upperCaseText)
    {
        if (value.Length != upperCaseText.Length)
            return false;

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is >= 'a' and <= 'z')
            {
                c = (char)(c - ('a' - 'A'));
            }

            if (c != upperCaseText[i])
                return false;
        }

        return true;
    }

    private static bool TryParsePredefined(ReadOnlySpan<char> expression, [NotNullWhen(true)] out CronExpression? cronExpression)
    {
        cronExpression = null;

        var text = expression.ToString();
        if (EqualsAsciiIgnoreCase(expression, "@YEARLY") ||
            EqualsAsciiIgnoreCase(expression, "@ANNUALLY"))
        {
            // 0 0 1 1 *
            cronExpression = new CronExpression(
                text,
                CronField.CreateValue(CronFieldKind.Seconds, 0),
                CronField.CreateValue(CronFieldKind.Minutes, 0),
                CronField.CreateValue(CronFieldKind.Hours, 0),
                CronField.CreateValue(CronFieldKind.DayOfMonth, 1),
                CronField.CreateValue(CronFieldKind.Month, 1),
                CronField.All,
                CronField.All);
            return true;
        }

        if (EqualsAsciiIgnoreCase(expression, "@MONTHLY"))
        {
            // 0 0 1 * *
            cronExpression = new CronExpression(
                text,
                CronField.CreateValue(CronFieldKind.Seconds, 0),
                CronField.CreateValue(CronFieldKind.Minutes, 0),
                CronField.CreateValue(CronFieldKind.Hours, 0),
                CronField.CreateValue(CronFieldKind.DayOfMonth, 1),
                CronField.All,
                CronField.All,
                CronField.All);
            return true;
        }

        if (EqualsAsciiIgnoreCase(expression, "@WEEKLY"))
        {
            // 0 0 * * 0 (Sunday)
            cronExpression = new CronExpression(
                text,
                CronField.CreateValue(CronFieldKind.Seconds, 0),
                CronField.CreateValue(CronFieldKind.Minutes, 0),
                CronField.CreateValue(CronFieldKind.Hours, 0),
                CronField.All,
                CronField.All,
                CronField.CreateValue(CronFieldKind.DayOfWeek, 0),
                CronField.All);
            return true;
        }

        if (EqualsAsciiIgnoreCase(expression, "@DAILY") ||
            EqualsAsciiIgnoreCase(expression, "@MIDNIGHT"))
        {
            // 0 0 * * *
            cronExpression = new CronExpression(
                text,
                CronField.CreateValue(CronFieldKind.Seconds, 0),
                CronField.CreateValue(CronFieldKind.Minutes, 0),
                CronField.CreateValue(CronFieldKind.Hours, 0),
                CronField.All,
                CronField.All,
                CronField.All,
                CronField.All);
            return true;
        }

        if (EqualsAsciiIgnoreCase(expression, "@HOURLY"))
        {
            // 0 * * * *
            cronExpression = new CronExpression(
                text,
                CronField.CreateValue(CronFieldKind.Seconds, 0),
                CronField.CreateValue(CronFieldKind.Minutes, 0),
                CronField.All,
                CronField.All,
                CronField.All,
                CronField.All,
                CronField.All);
            return true;
        }

        return false;
    }

    private static bool TryParseField(ReadOnlySpan<char> field, CronFieldKind kind, out CronField result)
    {
        result = default;

        if (field.IsEmpty)
            return false;

        // Handle ? (any), which is only valid as the whole field
        if (field is "?")
        {
            result = CronField.All;
            return true;
        }

        // Handle list (comma-separated)
        var builder = new CronFieldBuilder(kind);
        var remaining = field;
        while (true)
        {
            var commaIndex = remaining.IndexOf(',');
            var part = commaIndex >= 0 ? remaining[..commaIndex] : remaining;
            if (!TryParseFieldPart(part, kind, ref builder))
                return false;

            if (commaIndex < 0)
                break;

            remaining = remaining[(commaIndex + 1)..];
        }

        result = builder.Build();
        return true;
    }

    private static bool TryParseFieldPart(ReadOnlySpan<char> part, CronFieldKind kind, ref CronFieldBuilder builder)
    {
        if (part.IsEmpty)
            return false;

        // Handle * (all)
        if (part is "*")
        {
            builder.SetAll();
            return true;
        }

        // Handle */step
        if (part.Length > 2 && part[0] == '*' && part[1] == '/')
        {
            if (!TryParseInt(part[2..], out var allStep) || allStep <= 0)
                return false;

            builder.AddRange(GetMinValue(kind), GetMaxValue(kind), allStep);
            return true;
        }

        // Handle special day of month cases: L, LW, L-n, nW
        if (kind is CronFieldKind.DayOfMonth)
        {
            // L is the same as L-0
            if (EqualsAsciiIgnoreCase(part, "L"))
            {
                builder.AddSpecial(DayOfMonthLastOffsetBit);
                return true;
            }

            if (EqualsAsciiIgnoreCase(part, "LW"))
            {
                builder.AddSpecial(DayOfMonthLastWeekdayBit);
                return true;
            }

            if (part.Length > 2 && part[0] is 'L' or 'l' && part[1] == '-')
            {
                if (!TryParseInt(part[2..], out var offset) || offset > 30)
                    return false;

                builder.AddSpecial(DayOfMonthLastOffsetBit + offset);
                return true;
            }

            // Handle nW (nearest weekday)
            if (part.Length > 1 && part[^1] is 'W' or 'w')
            {
                if (!TryParseInt(part[..^1], out var day) || day is < 1 or > 31)
                    return false;

                builder.AddSpecial(DayOfMonthLastWeekdayBit + day);
                return true;
            }
        }

        // Handle special day of week cases: nL (last occurrence), n#m (nth occurrence)
        if (kind is CronFieldKind.DayOfWeek)
        {
            // Handle nL (last day of week in month)
            if (part.Length >= 2 && part[^1] is 'L' or 'l')
            {
                if (!TryParseDayOfWeek(part[..^1], out var dow))
                    return false;

                builder.AddSpecial(DayOfWeekLastBit + (dow % 7));
                return true;
            }

            // Handle n#m (nth occurrence of day)
            var hashIndex = part.IndexOf('#');
            if (hashIndex > 0 && hashIndex < part.Length - 1)
            {
                if (!TryParseDayOfWeek(part[..hashIndex], out var dow))
                    return false;
                if (!TryParseInt(part[(hashIndex + 1)..], out var nth) || nth < 1 || nth > 5)
                    return false;

                builder.AddSpecial(GetNthDayOfWeekBit(dow % 7, nth));
                return true;
            }
        }

        // Handle value or range with optional step: n, start-end, start-end/step or start/step
        var rangePart = part;
        var step = 1;
        var slashIndex = part.IndexOf('/');
        if (slashIndex >= 0)
        {
            if (!TryParseInt(part[(slashIndex + 1)..], out step) || step <= 0)
                return false;

            rangePart = part[..slashIndex];
        }

        int start;
        int end;
        var dashIndex = rangePart.IndexOf('-');
        if (dashIndex >= 0)
        {
            if (!TryParseValue(rangePart[..dashIndex], kind, out start))
                return false;
            if (!TryParseValue(rangePart[(dashIndex + 1)..], kind, out end))
                return false;

            // A reversed range wraps around the end of the field, except for years which do not cycle
            if (end < start && kind is CronFieldKind.Year)
                return false;
        }
        else
        {
            if (!TryParseValue(rangePart, kind, out start))
                return false;

            // n/step means n, n+step, n+2*step, ... up to the maximum value of the field. The day-of-week field
            // ends on 7, the other value of Sunday, so that n/step is the same as n-7/step.
            end = slashIndex < 0 ? start : kind is CronFieldKind.DayOfWeek ? 7 : GetMaxValue(kind);
        }

        builder.AddRange(start, end, step);
        return true;
    }

    private static bool TryParseValue(ReadOnlySpan<char> value, CronFieldKind kind, out int result)
    {
        if (kind is CronFieldKind.Month)
        {
            if (TryParseMonth(value, out result))
                return true;
        }

        if (kind is CronFieldKind.DayOfWeek)
        {
            if (TryParseDayOfWeek(value, out result))
                return true;
        }

        if (TryParseInt(value, out result))
        {
            var min = GetMinValue(kind);
            var max = GetMaxValue(kind);
            return result >= min && result <= max;
        }

        return false;
    }

    private static bool TryParseMonth(ReadOnlySpan<char> value, out int result)
    {
        if (TryParseName(value, MonthNames, out result))
        {
            result++;
            return true;
        }

        return TryParseInt(value, out result) && result >= 1 && result <= 12;
    }

    private static bool TryParseDayOfWeek(ReadOnlySpan<char> value, out int result)
    {
        if (TryParseName(value, DayOfWeekNames, out result))
            return true;

        // 0 and 7 both denote Sunday. 7 is kept as is so that a range such as 1-7 or 0-7/2 ends on it; the field stores it as 0.
        return TryParseInt(value, out result) && result >= 0 && result <= 7;
    }

    // Gets the index of the name in the list
    private static bool TryParseName(ReadOnlySpan<char> value, string[] names, out int result)
    {
        for (var i = 0; i < names.Length; i++)
        {
            if (EqualsAsciiIgnoreCase(value, names[i]))
            {
                result = i;
                return true;
            }
        }

        result = 0;
        return false;
    }

    // A value is made of ASCII digits only. int.TryParse also accepts trailing null characters, even with NumberStyles.None.
    private static bool TryParseInt(ReadOnlySpan<char> value, out int result)
    {
        result = 0;
        if (value.IsEmpty)
            return false;

        long number = 0;
        foreach (var c in value)
        {
            if (c is < '0' or > '9')
                return false;

            number = (number * 10) + (c - '0');
            if (number > int.MaxValue)
                return false;
        }

        result = (int)number;
        return true;
    }

    private static int GetMinValue(CronFieldKind kind) => kind switch
    {
        CronFieldKind.Seconds => 0,
        CronFieldKind.Minutes => 0,
        CronFieldKind.Hours => 0,
        CronFieldKind.DayOfMonth => 1,
        CronFieldKind.Month => 1,
        CronFieldKind.DayOfWeek => 0,
        CronFieldKind.Year => MinYear,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static int GetMaxValue(CronFieldKind kind) => kind switch
    {
        CronFieldKind.Seconds => 59,
        CronFieldKind.Minutes => 59,
        CronFieldKind.Hours => 23,
        CronFieldKind.DayOfMonth => 31,
        CronFieldKind.Month => 12,
        CronFieldKind.DayOfWeek => 6,
        CronFieldKind.Year => MaxYear,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Returns the text of the expression, as it was parsed without its leading and trailing spaces and tabs.</summary>
    /// <returns>The text of the expression.</returns>
    public override string ToString()
    {
        return _expression;
    }

    /// <summary>Determines whether this expression selects the same values as another one in every field.</summary>
    /// <param name="other">The expression to compare with.</param>
    /// <returns><see langword="true"/> if both expressions select the same values; otherwise, <see langword="false"/>.</returns>
    /// <remarks>The text of the expressions is not compared: <c>*/15 * * * *</c> is equal to <c>0,15,30,45 * * * *</c>.</remarks>
    public bool Equals([NotNullWhen(true)] CronExpression? other)
    {
        if (other is null)
            return false;

        if (ReferenceEquals(this, other))
            return true;

        return _seconds.FieldEquals(other._seconds)
            && _minutes.FieldEquals(other._minutes)
            && _hours.FieldEquals(other._hours)
            && _dayOfMonth.FieldEquals(other._dayOfMonth)
            && _month.FieldEquals(other._month)
            && _dayOfWeek.FieldEquals(other._dayOfWeek)
            && _year.FieldEquals(other._year);
    }

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj)
    {
        return Equals(obj as CronExpression);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        _seconds.AddToHashCode(ref hash);
        _minutes.AddToHashCode(ref hash);
        _hours.AddToHashCode(ref hash);
        _dayOfMonth.AddToHashCode(ref hash);
        _month.AddToHashCode(ref hash);
        _dayOfWeek.AddToHashCode(ref hash);
        _year.AddToHashCode(ref hash);
        return hash.ToHashCode();
    }

    /// <summary>Determines whether two expressions select the same values in every field.</summary>
    public static bool operator ==(CronExpression? left, CronExpression? right) => Equals(left, right);

    /// <summary>Determines whether two expressions select different values in at least one field.</summary>
    public static bool operator !=(CronExpression? left, CronExpression? right) => !Equals(left, right);

    public IEnumerable<DateTime> GetNextOccurrences(DateTime startDate)
    {
        var kind = startDate.Kind;
        var ticks = startDate.Ticks;

        // Occurrences are whole seconds, so a start with a fractional second begins at the next whole second
        var fraction = ticks % TimeSpan.TicksPerSecond;
        if (fraction is not 0)
        {
            if (DateTime.MaxValue.Ticks - ticks < TimeSpan.TicksPerSecond - fraction)
                yield break;

            ticks += TimeSpan.TicksPerSecond - fraction;
        }

        var cursor = new OccurrenceCursor(new DateTime(ticks, kind));
        if (!TryMoveToFirstOccurrence(ref cursor))
            yield break;

        do
        {
            yield return cursor.ToDateTime(kind);
        }
        while (TryMoveToNextSecond(ref cursor) || TryMoveToNextMinute(ref cursor));
    }

    /// <summary>Gets all occurrences of the expression, reading <paramref name="startDate"/> as a wall-clock time in <paramref name="timeZone"/>.</summary>
    /// <param name="startDate">The wall-clock time to start generating occurrences from. Its <see cref="DateTime.Kind"/> is ignored.</param>
    /// <param name="timeZone">The time zone the expression is evaluated in.</param>
    /// <returns>An enumerable sequence of occurrences, each carrying the UTC offset in effect at that occurrence.</returns>
    /// <remarks>
    /// <para>The occurrences keep their wall-clock time across a daylight saving transition, so their UTC offset changes.
    /// A local time made invalid or ambiguous by a transition is resolved as RFC 5545 section 3.3.5 requires: an ambiguous
    /// time keeps its first occurrence, and an invalid time is read with the UTC offset in effect before the gap.</para>
    /// <para>A time inside the gap of a forward transition therefore moves forward by the length of the gap, which can place
    /// its occurrence after the occurrences of the times that follow it: the occurrences are still returned in increasing
    /// order. An occurrence that denotes the same instant as another one, as the hour skipped by a forward transition does
    /// for an hourly expression, is returned once. Across a backward transition, the instants of the repeated hour are
    /// skipped.</para>
    /// <para>An occurrence outside the range of <see cref="DateTimeOffset"/> is not returned: the enumeration ends at the
    /// first one after the range.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="timeZone"/> is <see langword="null"/>.</exception>
    public IEnumerable<DateTimeOffset> GetNextOccurrences(DateTime startDate, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);

        return Utilities.ToDateTimeOffsets(GetNextOccurrences(DateTime.SpecifyKind(startDate, DateTimeKind.Unspecified)), timeZone);
    }

    /// <summary>Gets all occurrences of the expression, starting from the instant <paramref name="startDate"/> denotes.</summary>
    /// <param name="startDate">The instant to start generating occurrences from.</param>
    /// <param name="timeZone">The time zone the expression is evaluated in.</param>
    /// <returns>An enumerable sequence of occurrences, each carrying the UTC offset in effect at that occurrence.</returns>
    /// <remarks>
    /// <para>Every occurrence at or after <paramref name="startDate"/> is returned, and none before it. This includes an
    /// occurrence whose wall-clock time is before the reading of <paramref name="startDate"/>, but which a forward
    /// transition moves after it, and excludes the first reading of a wall-clock time in the hour repeated by a backward
    /// transition when <paramref name="startDate"/> is in its second pass.</para>
    /// <para>The resolution of invalid and ambiguous local times is the same as for the <see cref="DateTime"/> overload.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="timeZone"/> is <see langword="null"/>.</exception>
    public IEnumerable<DateTimeOffset> GetNextOccurrences(DateTimeOffset startDate, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);

        // An expression has no anchor, so starting from an earlier wall-clock time only produces occurrences that are skipped
        return Utilities.SkipBefore(GetNextOccurrences(Utilities.GetEarliestWallClock(startDate, timeZone), timeZone), startDate);
    }

    // Moves the cursor to the first occurrence at or after its current position. Returns false when there is none
    // up to the last year representable by DateTime.
    private bool TryMoveToFirstOccurrence(ref OccurrenceCursor cursor)
    {
        if (_year.GetNext(cursor.Year) != cursor.Year)
        {
            // No month of this year matches
            cursor.Month = 12;
        }
        else if (_month.GetNext(cursor.Month) == cursor.Month)
        {
            cursor.DayMask = GetDayMask(DateTime.DaysInMonth(cursor.Year, cursor.Month), cursor.FirstDayOfWeek);
            if (((cursor.DayMask >> cursor.Day) & 1) is not 0)
            {
                // Only the first day has a lower bound on its time. When the hour or the minute does not match, no smaller
                // field matters, so these fields move to their last value to make the search continue after them.
                if (((_hourMask >> cursor.Hour) & 1) is 0)
                {
                    cursor.Minute = 59;
                    cursor.Second = 59;
                }
                else if (((_minuteMask >> cursor.Minute) & 1) is 0)
                {
                    cursor.Second = 59;
                }
                else
                {
                    // The start itself may match, so the search begins after the previous second
                    cursor.Second--;
                }

                return TryMoveToNextSecond(ref cursor) || TryMoveToNextMinute(ref cursor);
            }

            return TryMoveToNextDay(ref cursor);
        }

        return TryMoveToNextMonth(ref cursor);
    }

    // Moves the cursor to the next matching second of the same minute. Returns false when there is none. The values of a field
    // that are greater than the current one are the bits above it.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryMoveToNextSecond(ref OccurrenceCursor cursor)
    {
        var seconds = _secondMask >> (cursor.Second + 1);
        if (seconds is 0)
            return false;

        cursor.Second += 1 + TrailingZeroCount(seconds);
        return true;
    }

    // Moves the cursor to the first occurrence after the current minute. A field without a greater value restarts at its first
    // value, and the next larger field moves.
    private bool TryMoveToNextMinute(ref OccurrenceCursor cursor)
    {
        cursor.Second = TrailingZeroCount(_secondMask);

        var minutes = _minuteMask >> (cursor.Minute + 1);
        if (minutes is not 0)
        {
            cursor.Minute += 1 + TrailingZeroCount(minutes);
            return true;
        }

        cursor.Minute = TrailingZeroCount(_minuteMask);

        var hours = _hourMask >> (cursor.Hour + 1);
        if (hours is not 0)
        {
            cursor.Hour += 1 + TrailingZeroCount(hours);
            return true;
        }

        return TryMoveToNextDay(ref cursor);
    }

    // Moves the cursor to the first occurrence of the first matching day after the current one
    private bool TryMoveToNextDay(ref OccurrenceCursor cursor)
    {
        var days = cursor.DayMask >> (cursor.Day + 1);
        if (days is 0)
            return TryMoveToNextMonth(ref cursor);

        cursor.Day += 1 + TrailingZeroCount(days);
        MoveToFirstTime(ref cursor);
        return true;
    }

    // Moves the cursor to the first occurrence of the first month after the current one that has a matching day
    private bool TryMoveToNextMonth(ref OccurrenceCursor cursor)
    {
        var calendar = _calendar;
        if (!cursor.HasYearData)
        {
            cursor.MoveToYear(cursor.Year);

            // The calendar costs more than a few months, so an enumeration that only needs the next selected month does not create it
            if (calendar is null)
            {
                if (!TryMoveToNextSelectedMonth(ref cursor))
                    return false;

                if (cursor.DayMask is not 0)
                {
                    MoveToFirstDay(ref cursor);
                    return true;
                }
            }
        }

        if (calendar is null)
        {
            calendar = new MatchingCalendar(this);
            _calendar = calendar;
        }

        var month = cursor.Month + 1;
        var months = calendar.GetMonths(cursor.YearType) >> month;
        if (months is 0)
        {
            // Without this check, an expression such as "0 0 30 2 *" would look at every year
            if (!calendar.HasMatchingMonth)
                return false;

            month = 0;
            do
            {
                var year = _year.GetNext(cursor.Year + 1);
                if (year is < 0 or > MaxYear)
                    return false;

                cursor.MoveToYear(year);
                months = calendar.GetMonths(cursor.YearType);
            }
            while (months is 0);
        }

        cursor.Month = month + TrailingZeroCount(months);
        var firstDayOfWeek = cursor.SetMonthStart();
        cursor.DayMask = calendar.GetDayMask(GetDaysInMonth(cursor.Month, cursor.IsLeapYear), firstDayOfWeek);
        MoveToFirstDay(ref cursor);
        return true;
    }

    // Moves the cursor to the next month of the month field, which may have no matching day. Returns false when there is no such month.
    private bool TryMoveToNextSelectedMonth(ref OccurrenceCursor cursor)
    {
        var selectedMonths = _month.GetMask(maxValue: 12) & ~1UL;
        var months = selectedMonths >> (cursor.Month + 1);
        if (months is not 0)
        {
            cursor.Month += 1 + TrailingZeroCount(months);
        }
        else
        {
            var year = _year.GetNext(cursor.Year + 1);
            if (year is < 0 or > MaxYear)
                return false;

            cursor.MoveToYear(year);
            cursor.Month = TrailingZeroCount(selectedMonths);
        }

        var firstDayOfWeek = cursor.SetMonthStart();
        cursor.DayMask = GetDayMask(GetDaysInMonth(cursor.Month, cursor.IsLeapYear), firstDayOfWeek);
        return true;
    }

    private void MoveToFirstDay(ref OccurrenceCursor cursor)
    {
        cursor.Day = TrailingZeroCount(cursor.DayMask);
        MoveToFirstTime(ref cursor);
    }

    private void MoveToFirstTime(ref OccurrenceCursor cursor)
    {
        cursor.Hour = TrailingZeroCount(_hourMask);
        cursor.Minute = TrailingZeroCount(_minuteMask);
        cursor.Second = TrailingZeroCount(_secondMask);
    }

    // The number of days of the year before each month, for the months 1 to 12
    private static ReadOnlySpan<ushort> DaysBeforeMonth => [0, 0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334];

    private static int GetDaysBeforeMonth(int month, bool isLeapYear) => DaysBeforeMonth[month] + (isLeapYear && month > 2 ? 1 : 0);

    // From March to July and from August to December, the months have 31 and 30 days in turn
    private static int GetDaysInMonth(int month, bool isLeapYear) => month is 2 ? (isLeapYear ? 29 : 28) : 30 + ((month + (month >> 3)) & 1);

    // Gets the days of the month matching both the day-of-month and the day-of-week fields. Bit n is set when day n matches.
    private ulong GetDayMask(int daysInMonth, int firstDayOfWeek)
    {
        var mask = (ulong.MaxValue >> (63 - daysInMonth)) & ~1UL;
        if (!_dayOfMonth.IsAll)
        {
            mask &= GetDayOfMonthMask(daysInMonth, firstDayOfWeek);
        }

        if (!_dayOfWeek.IsAll)
        {
            mask &= GetDayOfWeekMask(daysInMonth, firstDayOfWeek);
        }

        return mask;
    }

    private ulong GetDayOfMonthMask(int daysInMonth, int firstDayOfWeek)
    {
        var mask = _dayOfMonth.Bits;

        // Each special value is a distinct bit, so a repeated item is evaluated once and there are at most 63 of them
        var specials = _dayOfMonth.Specials;
        while (specials is not 0)
        {
            var bit = TrailingZeroCount(specials);
            specials &= specials - 1;

            var day = bit switch
            {
                < DayOfMonthLastWeekdayBit => daysInMonth - (bit - DayOfMonthLastOffsetBit),
                DayOfMonthLastWeekdayBit => GetLastWeekday(daysInMonth, firstDayOfWeek),
                _ => GetNearestWeekday(bit - DayOfMonthLastWeekdayBit, daysInMonth, firstDayOfWeek),
            };

            if (day >= 1)
            {
                mask |= 1UL << day;
            }
        }

        return mask;
    }

    private ulong GetDayOfWeekMask(int daysInMonth, int firstDayOfWeek)
    {
        // Rotate the weekly pattern so that bit n matches the (n+1)-th day of the month, then repeat it over 5 weeks
        var week = _dayOfWeek.Bits & 0x7F;
        var rotated = ((week >> firstDayOfWeek) | (week << (7 - firstDayOfWeek))) & 0x7F;
        var mask = (rotated | (rotated << 7) | (rotated << 14) | (rotated << 21) | (rotated << 28)) << 1;

        // Each special value is a distinct bit, so a repeated item is evaluated once and there are at most 42 of them
        var specials = _dayOfWeek.Specials;
        while (specials is not 0)
        {
            var bit = TrailingZeroCount(specials);
            specials &= specials - 1;

            int day;
            if (bit < DayOfWeekNthBit)
            {
                var dayOfWeek = bit - DayOfWeekLastBit;
                day = daysInMonth - ((GetDayOfWeek(daysInMonth, firstDayOfWeek) - dayOfWeek + 7) % 7);
            }
            else
            {
                var dayOfWeek = (bit - DayOfWeekNthBit) / 5;
                var nth = ((bit - DayOfWeekNthBit) % 5) + 1;
                day = 1 + ((dayOfWeek - firstDayOfWeek + 7) % 7) + (7 * (nth - 1));
            }

            if (day <= daysInMonth)
            {
                mask |= 1UL << day;
            }
        }

        return mask;
    }

    private static int GetNthDayOfWeekBit(int dayOfWeek, int nth) => DayOfWeekNthBit + (dayOfWeek * 5) + (nth - 1);

    private static int GetDayOfWeek(int day, int firstDayOfWeek) => (firstDayOfWeek + day - 1) % 7;

    private static int GetLastWeekday(int daysInMonth, int firstDayOfWeek)
    {
        return GetDayOfWeek(daysInMonth, firstDayOfWeek) switch
        {
            (int)DayOfWeek.Saturday => daysInMonth - 1,
            (int)DayOfWeek.Sunday => daysInMonth - 2,
            _ => daysInMonth,
        };
    }

    private static int GetNearestWeekday(int targetDay, int daysInMonth, int firstDayOfWeek)
    {
        // If the target day doesn't exist in this month, there is no match
        if (targetDay > daysInMonth)
            return -1;

        return GetDayOfWeek(targetDay, firstDayOfWeek) switch
        {
            // Move to Friday if possible, otherwise Monday
            (int)DayOfWeek.Saturday => targetDay > 1 ? targetDay - 1 : targetDay + 2,

            // Move to Monday if possible, otherwise Friday
            (int)DayOfWeek.Sunday => targetDay < daysInMonth ? targetDay + 1 : targetDay - 2,
            _ => targetDay,
        };
    }

    private static int TrailingZeroCount(ulong value)
    {
#if NETCOREAPP3_0_OR_GREATER
        return BitOperations.TrailingZeroCount(value);
#else
        // De Bruijn sequence lookup. The value is never 0.
        return DeBruijnBitPositions[(int)(unchecked((value & (~value + 1)) * 0x03F79D71B4CB0A89UL) >> 58)];
#endif
    }

#if !NETCOREAPP3_0_OR_GREATER
    private static ReadOnlySpan<byte> DeBruijnBitPositions =>
    [
        0, 1, 48, 2, 57, 49, 28, 3, 61, 58, 50, 42, 38, 29, 17, 4,
        62, 55, 59, 36, 53, 51, 43, 22, 45, 39, 33, 30, 24, 18, 12, 5,
        63, 47, 56, 27, 60, 41, 37, 16, 54, 35, 52, 21, 44, 32, 23, 11,
        46, 26, 40, 15, 34, 20, 31, 10, 25, 14, 19, 9, 13, 8, 7, 6,
    ];
#endif
#if NET7_0_OR_GREATER
    static CronExpression IParsable<CronExpression>.Parse(string s, IFormatProvider? provider) => Parse(s);
    static bool IParsable<CronExpression>.TryParse(string? s, IFormatProvider? provider, [NotNullWhen(true)] out CronExpression? result) => TryParse(s, out result);
    static CronExpression ISpanParsable<CronExpression>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => Parse(s);
    static bool ISpanParsable<CronExpression>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, [NotNullWhen(true)] out CronExpression? result) => TryParse(s, out result);
#endif

    private enum CronFieldKind
    {
        Seconds,
        Minutes,
        Hours,
        DayOfMonth,
        Month,
        DayOfWeek,
        Year,
    }

    [StructLayout(LayoutKind.Auto)]
    private struct OccurrenceCursor
    {
        public int Month;
        public int Day;
        public int Hour;
        public int Minute;
        public int Second;

        // The matching days of the month
        public ulong DayMask;

        // The number of days from 0001-01-01 to the first day of the year
        private int _yearStart;

        // The ticks of the first day of the month
        private long _monthStartTicks;

        public OccurrenceCursor(DateTime value)
        {
            Year = value.Year;
            Month = value.Month;
            Day = value.Day;
            Hour = value.Hour;
            Minute = value.Minute;
            Second = value.Second;
            _monthStartTicks = value.Date.Ticks - ((Day - 1) * TimeSpan.TicksPerDay);
        }

        public int Year { get; private set; }

        /// <summary>Gets the type of the year in a <see cref="MatchingCalendar"/>. It is only set by <see cref="MoveToYear"/>.</summary>
        public int YearType { get; private set; }

        /// <summary>Gets whether <see cref="MoveToYear"/> was called, which an enumeration that stays in its first month does not need.</summary>
        public bool HasYearData { get; private set; }

        public readonly bool IsLeapYear => YearType >= 7;

        /// <summary>Gets the day of the week of the first day of the month.</summary>
        public readonly int FirstDayOfWeek => (int)new DateTime(_monthStartTicks).DayOfWeek;

        public void MoveToYear(int year)
        {
            // Most of the time, the year is the next one
            if (HasYearData && year == Year + 1)
            {
                _yearStart += IsLeapYear ? 366 : 365;
            }
            else
            {
                var previousYears = year - 1;
                _yearStart = (previousYears * 365) + (previousYears / 4) - (previousYears / 100) + (previousYears / 400);
                HasYearData = true;
            }

            Year = year;
            YearType = GetDayOfWeek(_yearStart) + (DateTime.IsLeapYear(year) ? 7 : 0);
        }

        /// <summary>Updates the date of the first day of the month, and returns its day of the week.</summary>
        public int SetMonthStart()
        {
            var monthStart = _yearStart + GetDaysBeforeMonth(Month, IsLeapYear);
            _monthStartTicks = monthStart * TimeSpan.TicksPerDay;
            return GetDayOfWeek(monthStart);
        }

        public readonly DateTime ToDateTime(DateTimeKind kind)
        {
            var seconds = ((((((Day - 1) * 24) + Hour) * 60) + Minute) * 60) + Second;
            return new DateTime(_monthStartTicks + (seconds * TimeSpan.TicksPerSecond), kind);
        }

        // 0001-01-01 is a Monday
        private static int GetDayOfWeek(int days) => (int)((uint)(days + 1) % 7);
    }

    // The matching days of a month only depend on its number of days and on the day of the week of its first day, and the
    // matching months of a year on its type: the day of the week of January 1st, plus 7 for a leap year. The results for all
    // the cases are computed once, so that the months and the years without any matching day are skipped.
    private sealed class MatchingCalendar
    {
        private const int MinDaysInMonth = 28;

        private readonly uint[] _dayMasks = new uint[4 * 7];
        private readonly ushort[] _months = new ushort[2 * 7];

        public MatchingCalendar(CronExpression expression)
        {
            // For each number of days, the days of the week on which a month with a matching day can start
            Span<int> firstDaysOfWeek = stackalloc int[4];
            var allMonthsMatch = true;
            for (var i = 0; i < firstDaysOfWeek.Length; i++)
            {
                var matchingFirstDays = 0;
                for (var firstDayOfWeek = 0; firstDayOfWeek < 7; firstDayOfWeek++)
                {
                    var mask = (uint)expression.GetDayMask(MinDaysInMonth + i, firstDayOfWeek);
                    _dayMasks[(i * 7) + firstDayOfWeek] = mask;
                    if (mask is not 0)
                    {
                        matchingFirstDays |= 1 << firstDayOfWeek;
                    }
                }

                firstDaysOfWeek[i] = matchingFirstDays;
                allMonthsMatch &= matchingFirstDays is 0x7F;
            }

            var selectedMonths = (uint)expression._month.GetMask(maxValue: 12) & ~1u;
            if (allMonthsMatch)
            {
                _months.AsSpan().Fill((ushort)selectedMonths);
                HasMatchingMonth = true;
                return;
            }

            for (var yearType = 0; yearType < _months.Length; yearType++)
            {
                var isLeapYear = yearType >= 7;
                var months = 0;
                for (var remainingMonths = selectedMonths; remainingMonths is not 0; remainingMonths &= remainingMonths - 1)
                {
                    var month = TrailingZeroCount(remainingMonths);
                    var firstDayOfWeek = (yearType + GetDaysBeforeMonth(month, isLeapYear)) % 7;
                    months |= ((firstDaysOfWeek[GetDaysInMonth(month, isLeapYear) - MinDaysInMonth] >> firstDayOfWeek) & 1) << month;
                }

                _months[yearType] = (ushort)months;
                HasMatchingMonth |= months is not 0;
            }
        }

        /// <summary>Gets whether a month of any type of year has a matching day.</summary>
        public bool HasMatchingMonth { get; }

        /// <summary>Gets the months with a matching day. Bit n is set when month n has one.</summary>
        public uint GetMonths(int yearType) => _months[yearType];

        /// <summary>Gets the matching days of a month. Bit n is set when day n matches.</summary>
        public ulong GetDayMask(int daysInMonth, int firstDayOfWeek) => _dayMasks[((daysInMonth - MinDaysInMonth) * 7) + firstDayOfWeek];
    }

    // Values are stored as a bitmask: bit n is set when the value n is part of the field. The year field
    // (1970-9999, 8030 values) uses an array of 64-bit words instead, where bit n is set for the year 1970 + n.
    [StructLayout(LayoutKind.Auto)]
    private struct CronFieldBuilder
    {
        private const int YearWordCount = ((MaxYear - MinYear) >> 6) + 1;

        private readonly CronFieldKind _kind;
        private ulong _bits;
        private ulong[]? _yearWords;
        private ulong _specials;
        private bool _isAll;

        public CronFieldBuilder(CronFieldKind kind)
        {
            _kind = kind;
        }

        public void SetAll() => _isAll = true;

        // A special value is a bit, so that repeating it does not make the field larger
        public void AddSpecial(int bit) => _specials |= 1UL << bit;

        // Adds start, start+step, ... up to end. When end is lower than start, the range wraps around
        // the end of the field: 22-2 in the hour field means 22, 23, 0, 1, 2. Years never wrap.
        public void AddRange(int start, int end, int step)
        {
            if (_kind is CronFieldKind.Year)
            {
                var words = _yearWords ??= new ulong[YearWordCount];
                if (step is 1)
                {
                    SetYearRange(words, start - MinYear, end - MinYear);
                    return;
                }

                for (long i = start; i <= end; i += step)
                {
                    var index = (int)i - MinYear;
                    words[index >> 6] |= 1UL << (index & 63);
                }

                return;
            }

            var min = GetMinValue(_kind);
            var max = GetMaxValue(_kind);
            var size = max - min + 1;
            long last = end < start ? end + size : end;
            for (long i = start; i <= last; i += step)
            {
                var value = (int)(i > max ? i - size : i);
                _bits |= 1UL << value;
            }
        }

        private static void SetYearRange(ulong[] words, int fromIndex, int toIndex)
        {
            var fromWord = fromIndex >> 6;
            var toWord = toIndex >> 6;
            for (var wordIndex = fromWord; wordIndex <= toWord; wordIndex++)
            {
                var mask = ulong.MaxValue;
                if (wordIndex == fromWord)
                {
                    mask &= ulong.MaxValue << (fromIndex & 63);
                }

                if (wordIndex == toWord)
                {
                    mask &= ulong.MaxValue >> (63 - (toIndex & 63));
                }

                words[wordIndex] |= mask;
            }
        }

        // Builds the field in a canonical form, so that fields selecting the same values are equal
        public readonly CronField Build()
        {
            if (_isAll)
                return CronField.All;

            if (_kind is CronFieldKind.Year)
            {
                // Only the words up to the last year are kept, so that a field of years close to 1970 stays small
                var words = _yearWords ?? [];
                var length = words.Length;
                while (length > 0 && words[length - 1] is 0)
                {
                    length--;
                }

                var trimmedWords = new ulong[length];
                Array.Copy(words, trimmedWords, length);
                return CronField.CreateYear(trimmedWords);
            }

            var bits = _bits;
            var specials = _specials;
            if (_kind is CronFieldKind.DayOfWeek)
            {
                for (var dayOfWeek = 0; dayOfWeek < 7; dayOfWeek++)
                {
                    // n#1 to n#5 are every n
                    var nthBits = 0x1FUL << GetNthDayOfWeekBit(dayOfWeek, 1);
                    if ((specials & nthBits) == nthBits)
                    {
                        bits |= 1UL << dayOfWeek;
                    }

                    // nL and n#m are included in n
                    if ((bits & (1UL << dayOfWeek)) is not 0)
                    {
                        specials &= ~(nthBits | (1UL << (DayOfWeekLastBit + dayOfWeek)));
                    }
                }
            }

            // Every value of the field is the same as any value, whatever the special values add
            var min = GetMinValue(_kind);
            var max = GetMaxValue(_kind);
            var allBits = (ulong.MaxValue >> (63 - max)) & (ulong.MaxValue << min);
            if (bits == allBits)
                return CronField.All;

            return new CronField(bits, specials);
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct CronField
    {
        // The years of a year field, null for the other fields
        private readonly ulong[]? _yearWords;

        public CronField(ulong bits, ulong specials)
        {
            Bits = bits;
            Specials = specials;
        }

        private CronField(bool isAll, ulong[]? yearWords)
        {
            IsAll = isAll;
            _yearWords = yearWords;
        }

        public bool IsAll { get; }

        // The values of the field, for every field except the year
        public ulong Bits { get; }

        // The special values of the day-of-month and day-of-week fields
        public ulong Specials { get; }

        public static CronField All => new(isAll: true, yearWords: null);

        public static CronField CreateYear(ulong[] yearWords) => new(isAll: false, yearWords);

        public static CronField CreateValue(CronFieldKind kind, int value)
        {
            var builder = new CronFieldBuilder(kind);
            builder.AddRange(value, value, 1);
            return builder.Build();
        }

        // Gets the values of a field other than the year as bits. Every bit up to the maximum value is set when any value matches.
        public ulong GetMask(int maxValue) => IsAll ? ulong.MaxValue >> (63 - maxValue) : Bits;

        // Gets the smallest value of the field greater than or equal to value, or -1 if there is none.
        public int GetNext(int value)
        {
            if (IsAll)
                return value;

            if (_yearWords is not null)
                return GetNextYear(_yearWords, value);

            if (value >= 64)
                return -1;

            var bits = Bits & (ulong.MaxValue << value);
            return bits is 0 ? -1 : TrailingZeroCount(bits);
        }

        private static int GetNextYear(ulong[] yearWords, int value)
        {
            var index = Math.Max(value - MinYear, 0);
            var firstWord = index >> 6;
            for (var wordIndex = firstWord; wordIndex < yearWords.Length; wordIndex++)
            {
                var word = yearWords[wordIndex];
                if (wordIndex == firstWord)
                {
                    word &= ulong.MaxValue << (index & 63);
                }

                if (word is not 0)
                    return MinYear + (wordIndex << 6) + TrailingZeroCount(word);
            }

            return -1;
        }

        public bool FieldEquals(CronField other)
        {
            if (IsAll != other.IsAll || Bits != other.Bits || Specials != other.Specials)
                return false;

            if (_yearWords is null || other._yearWords is null)
                return _yearWords is null && other._yearWords is null;

            return _yearWords.AsSpan().SequenceEqual(other._yearWords);
        }

        public void AddToHashCode(ref HashCode hash)
        {
            hash.Add(IsAll);
            hash.Add(Bits);
            hash.Add(Specials);
            if (_yearWords is not null)
            {
                foreach (var word in _yearWords)
                {
                    hash.Add(word);
                }
            }
        }
    }
}
