using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Meziantou.Framework.Temporal.Core;
using static Meziantou.Framework.Temporal.Core.TemporalOperations;

namespace Meziantou.Framework.Temporal;

/// <summary>
/// A calendar date, with no time and no time zone (<c>Temporal.PlainDate</c>). The date is stored as an ISO 8601 date
/// and a calendar, which gives the year, the month and the day. The string representation is an ISO 8601 date, with
/// the calendar when it is not ISO 8601 (<c>2026-01-03</c>, <c>2026-01-03[u-ca=hebrew]</c>). The default value is
/// 1970-01-01 in the ISO 8601 calendar.
/// </summary>
/// <remarks>
/// <see cref="Compare"/> and the relational operators compare the ISO 8601 dates and ignore the calendar, whereas
/// <see cref="Equals(PlainDate)"/> also compares the calendars.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
[JsonConverter(typeof(TemporalJsonConverter<PlainDate>))]
public readonly struct PlainDate : IEquatable<PlainDate>, IComparable<PlainDate>, IComparable, ISpanFormattable, IUtf8SpanFormattable, ISpanParsable<PlainDate>, IUtf8SpanParsable<PlainDate>
{
    private readonly int _epochDays;
    private readonly TemporalCalendar? _calendar;

    /// <summary>Creates a date from the year, the month and the day of the ISO 8601 calendar, and a calendar to show it in.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The date is not valid, or is outside the range of <see cref="PlainDate"/>.</exception>
    public PlainDate(int isoYear, int isoMonth, int isoDay, TemporalCalendar? calendar = null)
    {
        if (!IsValidIsoDate(isoYear, isoMonth, isoDay))
            throw new ArgumentOutOfRangeException(paramName: null, "The date is not valid");

        this = FromIsoDate(new IsoDate(isoYear, isoMonth, isoDay), calendar);
    }

    private PlainDate(int epochDays, TemporalCalendar? calendar)
    {
        _epochDays = epochDays;
        _calendar = TemporalHelpers.Normalize(calendar);
    }

    /// <summary>Gets the earliest date (-271821-04-19).</summary>
    public static PlainDate MinValue => FromIsoDateUnchecked(new IsoDate(-271_821, 4, 19), calendar: null);

    /// <summary>Gets the latest date (+275760-09-13).</summary>
    public static PlainDate MaxValue => FromIsoDateUnchecked(new IsoDate(275_760, 9, 13), calendar: null);

    internal IsoDate IsoDate => EpochDaysToIsoDate(_epochDays);

    internal string CalendarId => TemporalHelpers.CalendarId(_calendar);

    private CalendarDate CalendarDate => CalendarIsoToDate(CalendarId, IsoDate);

    /// <summary>Gets the calendar.</summary>
    public TemporalCalendar Calendar => _calendar ?? TemporalCalendar.Iso8601;

    /// <summary>Gets the era (<c>ce</c>, <c>bce</c>, <c>reiwa</c>...), or <see langword="null"/> when the calendar has no eras.</summary>
    public string? Era => CalendarDate.Era;

    /// <summary>Gets the year in the era, or <see langword="null"/> when the calendar has no eras.</summary>
    public int? EraYear => (int?)CalendarDate.EraYear;

    /// <summary>Gets the year of the calendar (the arithmetic year, which can be zero or negative).</summary>
    public int Year => (int)CalendarDate.Year;

    /// <summary>Gets the ordinal of the month in the year, from 1 (in a year with a leap month, the months after it are shifted by one).</summary>
    public int Month => CalendarDate.Month;

    /// <summary>Gets the code of the month, which does not depend on the year: <c>M01</c> to <c>M13</c>, and <c>M05L</c> for a leap month after <c>M05</c>.</summary>
    public string MonthCode => CalendarDate.MonthCode;

    /// <summary>Gets the day of the month, from 1.</summary>
    public int Day => CalendarDate.Day;

    /// <summary>Gets the day of the week, from 1 (Monday in the ISO 8601 calendar) to <see cref="DaysInWeek"/>.</summary>
    public int DayOfWeek => CalendarDate.DayOfWeek;

    /// <summary>Gets the day of the year, from 1.</summary>
    public int DayOfYear => CalendarDate.DayOfYear;

    /// <summary>Gets the week of the year, or <see langword="null"/> when the calendar has no weeks (the ISO 8601 week number in the ISO 8601 calendar).</summary>
    public int? WeekOfYear => CalendarDate.WeekOfYear;

    /// <summary>Gets the year of <see cref="WeekOfYear"/>, which can differ from <see cref="Year"/> near the start and the end of the year, or <see langword="null"/>.</summary>
    public int? YearOfWeek => (int?)CalendarDate.YearOfWeek;

    /// <summary>Gets the number of days in a week.</summary>
    public int DaysInWeek => CalendarDate.DaysInWeek;

    /// <summary>Gets the number of days in the month.</summary>
    public int DaysInMonth => CalendarDate.DaysInMonth;

    /// <summary>Gets the number of days in the year.</summary>
    public int DaysInYear => CalendarDate.DaysInYear;

    /// <summary>Gets the number of months in the year.</summary>
    public int MonthsInYear => CalendarDate.MonthsInYear;

    /// <summary>Gets whether the year is a leap year (a leap day or a leap month, depending on the calendar).</summary>
    public bool InLeapYear => CalendarDate.InLeapYear;

    internal static PlainDate FromIsoDate(IsoDate isoDate, TemporalCalendar? calendar)
    {
        if (!IsoDateWithinLimits(isoDate))
            throw new ArgumentOutOfRangeException(nameof(isoDate), "The date is outside the range of PlainDate");

        return FromIsoDateUnchecked(isoDate, calendar);
    }

    private static PlainDate FromIsoDateUnchecked(IsoDate isoDate, TemporalCalendar? calendar) => new((int)IsoDateToEpochDays(isoDate), calendar);

    /// <summary>Creates a date from the year, the month and the day of a calendar.</summary>
    /// <param name="year">The year of the calendar.</param>
    /// <param name="month">The ordinal of the month in the year, from 1.</param>
    /// <param name="day">The day of the month, from 1.</param>
    /// <param name="calendar">The calendar, the ISO 8601 calendar when <see langword="null"/>.</param>
    /// <param name="overflow"><see cref="TemporalOverflow.Constrain"/> clamps the values out of range (February 30 becomes February 28 or 29), <see cref="TemporalOverflow.Reject"/> throws.</param>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public static PlainDate From(int year, int month, int day, TemporalCalendar? calendar = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        var calendarId = TemporalHelpers.CalendarId(calendar);
        var fields = TemporalFields.Create(calendarId, CalendarFieldNames.YearMonthDay, year, month, monthCode: null, day, era: null, eraYear: null, partial: false);
        return FromIsoDate(CalendarDateFromFields(calendarId, fields, TemporalHelpers.ToCore(overflow)), calendar);
    }

    /// <summary>Creates a date from the era, the year in the era, the month code and the day of a calendar (<c>reiwa</c>, 8, <c>M01</c>, 3 in the Japanese calendar).</summary>
    /// <exception cref="ArgumentException">The calendar has no eras, or a value is not valid.</exception>
    public static PlainDate From(string era, int eraYear, string monthCode, int day, TemporalCalendar calendar, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        ArgumentNullException.ThrowIfNull(era);
        ArgumentNullException.ThrowIfNull(monthCode);
        ArgumentNullException.ThrowIfNull(calendar);
        var calendarId = calendar.Id;
        var fields = TemporalFields.Create(calendarId, CalendarFieldNames.YearMonthDay, year: null, month: null, monthCode, day, era, eraYear, partial: false);
        return FromIsoDate(CalendarDateFromFields(calendarId, fields, TemporalHelpers.ToCore(overflow)), calendar);
    }

    /// <summary>Creates a date from the year, the month code and the day of a calendar (5784, <c>M05L</c>, 1 in the Hebrew calendar).</summary>
    /// <exception cref="ArgumentException">A value is not valid.</exception>
    public static PlainDate From(int year, string monthCode, int day, TemporalCalendar? calendar = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        ArgumentNullException.ThrowIfNull(monthCode);
        var calendarId = TemporalHelpers.CalendarId(calendar);
        var fields = TemporalFields.Create(calendarId, CalendarFieldNames.YearMonthDay, year, month: null, monthCode, day, era: null, eraYear: null, partial: false);
        return FromIsoDate(CalendarDateFromFields(calendarId, fields, TemporalHelpers.ToCore(overflow)), calendar);
    }

    /// <summary>Creates a date from a <see cref="DateOnly"/>.</summary>
    public static PlainDate FromDateOnly(DateOnly value) => FromIsoDateUnchecked(new IsoDate(value.Year, value.Month, value.Day), calendar: null);

    /// <summary>Gets the <see cref="DateOnly"/> of the date (the ISO 8601 year, month and day).</summary>
    /// <exception cref="OverflowException">The year is not between 1 and 9999.</exception>
    public DateOnly ToDateOnly()
    {
        var isoDate = IsoDate;
        if (isoDate.Year is < 1 or > 9999)
            throw new OverflowException("The date is outside the range of DateOnly");

        return new DateOnly((int)isoDate.Year, isoDate.Month, isoDate.Day);
    }

    /// <summary>Gets a copy of the date with some fields of its calendar replaced. A month code replaces the month.</summary>
    /// <exception cref="ArgumentException">No field is specified, or a value is not valid.</exception>
    public PlainDate With(int? year = null, int? month = null, string? monthCode = null, int? day = null, string? era = null, int? eraYear = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        var calendar = CalendarId;
        var fields = IsoDateToFields(calendar, IsoDate, CalendarFieldsType.Date);
        var partialDate = TemporalFields.Create(calendar, CalendarFieldNames.YearMonthDay, year, month, monthCode, day, era, eraYear, partial: true);
        fields = CalendarMergeFields(calendar, fields, partialDate);
        return FromIsoDate(CalendarDateFromFields(calendar, fields, TemporalHelpers.ToCore(overflow)), _calendar);
    }

    /// <summary>Gets the same ISO 8601 date in another calendar.</summary>
    public PlainDate WithCalendar(TemporalCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        return new PlainDate(_epochDays, calendar);
    }

    /// <summary>Adds a duration: years and months first, in the calendar, then weeks and days. The hours and smaller units are balanced into days.</summary>
    /// <param name="duration">The duration to add.</param>
    /// <param name="overflow">When the day does not exist in the resulting month (January 31 + 1 month), <see cref="TemporalOverflow.Constrain"/> uses the last day of the month, and <see cref="TemporalOverflow.Reject"/> throws.</param>
    public PlainDate Add(Duration duration, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        var calendar = CalendarId;
        var result = CalendarDateAdd(calendar, IsoDate, duration.ToDateDurationWithoutTime(), TemporalHelpers.ToCore(overflow));
        return FromIsoDate(result, _calendar);
    }

    /// <summary>Subtracts a duration (<see cref="Add"/> of the negated duration).</summary>
    public PlainDate Subtract(Duration duration, TemporalOverflow overflow = TemporalOverflow.Constrain) => Add(duration.Negate(), overflow);

    /// <summary>Gets the duration from this date to <paramref name="other"/>. By default, the largest unit is the day.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The calendars are different.</exception>
    public Duration Until(PlainDate other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Until, other, options);

    /// <summary>Gets the duration from <paramref name="other"/> to this date. By default, the largest unit is the day.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The calendars are different.</exception>
    public Duration Since(PlainDate other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Since, other, options);

    private Duration Difference(DifferenceOperation operation, PlainDate other, TemporalDifferenceOptions? options)
    {
        var calendar = CalendarId;
        if (!CalendarEquals(calendar, other.CalendarId))
            throw new ArgumentOutOfRangeException(nameof(other), other, "The calendars are different");

        var settings = TemporalHelpers.GetDifferenceSettings(operation, options, TemporalUnitGroup.Date, disallowWeekAndDay: false, Core.TemporalUnit.Day, Core.TemporalUnit.Day);
        if (_epochDays == other._epochDays)
            return Duration.Zero;

        var isoDate = IsoDate;
        var otherIsoDate = other.IsoDate;
        var dateDifference = CalendarDateUntil(calendar, isoDate, otherIsoDate, settings.LargestUnit);
        var duration = new InternalDuration(dateDifference, 0);
        if (settings.SmallestUnit != Core.TemporalUnit.Day || settings.RoundingIncrement != 1)
        {
            var isoDateTime = new IsoDateTime(isoDate, TimeRecord.Midnight);
            var originEpochNs = GetUtcEpochNanoseconds(isoDateTime);
            var destEpochNs = GetUtcEpochNanoseconds(new IsoDateTime(otherIsoDate, TimeRecord.Midnight));
            duration = RoundRelativeDuration(duration, originEpochNs, destEpochNs, isoDateTime, timeZone: null, calendar, settings.LargestUnit, settings.RoundingIncrement, settings.SmallestUnit, settings.RoundingMode);
        }

        var result = Duration.FromInternal(duration, Core.TemporalUnit.Day);
        return operation == DifferenceOperation.Since ? result.Negate() : result;
    }

    /// <summary>Gets the date and time of a time on this date.</summary>
    public PlainDateTime ToPlainDateTime(PlainTime time = default) => PlainDateTime.FromIsoDateTime(new IsoDateTime(IsoDate, time.TimeRecord), _calendar);

    /// <summary>Gets the instant of a time on this date in a time zone, or of the start of the day when <paramref name="time"/> is <see langword="null"/> (usually midnight, but some time zones skip midnight).</summary>
    /// <remarks>When the time is skipped or repeated by the time zone, the earlier instant of a repeated time and the later instant of a skipped time are used (<see cref="TemporalDisambiguation.Compatible"/>).</remarks>
    public ZonedDateTime ToZonedDateTime(TemporalTimeZone timeZone, PlainTime? time = null)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        Int128 epochNs;
        if (time is { } plainTime)
        {
            var isoDateTime = new IsoDateTime(IsoDate, plainTime.TimeRecord);
            if (!IsoDateTimeWithinLimits(isoDateTime))
                throw new ArgumentOutOfRangeException(nameof(time), "The date and time is outside the range of Temporal");

            epochNs = GetEpochNanosecondsFor(timeZone.Value, isoDateTime, Core.TemporalDisambiguation.Compatible);
        }
        else
        {
            epochNs = GetStartOfDay(timeZone.Value, IsoDate);
        }

        return ZonedDateTime.FromEpochNanosecondsUnchecked(epochNs, timeZone, _calendar);
    }

    /// <summary>Gets the year and the month of the date.</summary>
    public PlainYearMonth ToPlainYearMonth()
    {
        var calendar = CalendarId;
        var fields = IsoDateToFields(calendar, IsoDate, CalendarFieldsType.Date);
        return PlainYearMonth.FromIsoDate(CalendarYearMonthFromFields(calendar, fields, Core.TemporalOverflow.Constrain), _calendar);
    }

    /// <summary>Gets the month and the day of the date.</summary>
    public PlainMonthDay ToPlainMonthDay()
    {
        var calendar = CalendarId;
        var fields = IsoDateToFields(calendar, IsoDate, CalendarFieldsType.Date);
        return PlainMonthDay.FromIsoDate(CalendarMonthDayFromFields(calendar, fields, Core.TemporalOverflow.Constrain), _calendar);
    }

    /// <summary>Compares the ISO 8601 dates of two dates, ignoring their calendars.</summary>
    public static int Compare(PlainDate left, PlainDate right) => left._epochDays.CompareTo(right._epochDays);

    /// <summary>Determines whether two dates are the same ISO 8601 date in the same calendar.</summary>
    public bool Equals(PlainDate other) => _epochDays == other._epochDays && CalendarEquals(CalendarId, other.CalendarId);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_epochDays, CalendarId);

    /// <summary>Gets the ISO 8601 string of the date, with the calendar when it is not ISO 8601 (<c>2026-01-03</c>, <c>2026-01-03[u-ca=hebrew]</c>).</summary>
    public override string ToString() => TemporalDateToString(IsoDate, CalendarId, ShowCalendarOption.Auto);

    /// <summary>Gets the ISO 8601 string of the date, with the calendar annotation of the options.</summary>
    public string ToString(TemporalFormatOptions? options) => TemporalDateToString(IsoDate, CalendarId, TemporalHelpers.GetShowCalendar(options));

    private static PlainDate ParseCore(string s)
    {
        var result = TemporalParser.ParseIsoDateTime(s, [TemporalParseGoal.DateTime]);
        var calendar = TemporalHelpers.GetParsedCalendar(result.Calendar);
        return FromIsoDate(new IsoDate(result.Year!.Value, result.Month, result.Day), calendar);
    }

    /// <summary>Adds a duration (<see cref="Add"/>).</summary>
    public static PlainDate operator +(PlainDate date, Duration duration) => date.Add(duration);

    /// <summary>Subtracts a duration (<see cref="Subtract"/>).</summary>
    public static PlainDate operator -(PlainDate date, Duration duration) => date.Subtract(duration);

    /// <summary>Copies the string representation (<see cref="ToString()"/>) to a span.</summary>
    public bool TryFormat(Span<char> destination, out int charsWritten) => TemporalHelpers.TryCopy(ToString(), destination, out charsWritten);

    /// <summary>Copies the UTF-8 string representation (<see cref="ToString()"/>) to a span.</summary>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten) => TemporalHelpers.TryCopyUtf8(ToString(), utf8Destination, out bytesWritten);

    /// <inheritdoc />
    string IFormattable.ToString(string? format, IFormatProvider? formatProvider)
    {
        TemporalHelpers.ValidateFormat(format);
        return ToString();
    }

    /// <inheritdoc />
    bool ISpanFormattable.TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        TemporalHelpers.ValidateFormat(format);
        return TryFormat(destination, out charsWritten);
    }

    /// <inheritdoc />
    bool IUtf8SpanFormattable.TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        TemporalHelpers.ValidateFormat(format);
        return TryFormat(utf8Destination, out bytesWritten);
    }

    /// <summary>Parses an ISO 8601 date (<c>2026-01-03</c>), with an optional calendar annotation (<c>2026-01-03[u-ca=hebrew]</c>).</summary>
    /// <exception cref="FormatException">The string is not a valid date.</exception>
    public static PlainDate Parse(string s) => TemporalHelpers.Parse(s, ParseCore, nameof(PlainDate));

    /// <summary>Parses an ISO 8601 date (<c>2026-01-03</c>), with an optional calendar annotation (<c>2026-01-03[u-ca=hebrew]</c>).</summary>
    /// <exception cref="FormatException">The string is not a valid date.</exception>
    public static PlainDate Parse(ReadOnlySpan<char> s) => Parse(s.ToString());

    /// <summary>Parses an ISO 8601 date (<c>2026-01-03</c>), with an optional calendar annotation (<c>2026-01-03[u-ca=hebrew]</c>).</summary>
    /// <exception cref="FormatException">The string is not valid UTF-8 or not a valid date.</exception>
    public static PlainDate Parse(ReadOnlySpan<byte> utf8Text) => Parse(TemporalHelpers.ToUtf16(utf8Text) ?? throw new FormatException("The text is not valid UTF-8"));

    /// <summary>Parses an ISO 8601 date (<c>2026-01-03</c>), with an optional calendar annotation (<c>2026-01-03[u-ca=hebrew]</c>).</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out PlainDate result) => TemporalHelpers.TryParse(s, ParseCore, out result);

    /// <summary>Parses an ISO 8601 date (<c>2026-01-03</c>), with an optional calendar annotation (<c>2026-01-03[u-ca=hebrew]</c>).</summary>
    public static bool TryParse(ReadOnlySpan<char> s, out PlainDate result) => TryParse(s.ToString(), out result);

    /// <summary>Parses an ISO 8601 date (<c>2026-01-03</c>), with an optional calendar annotation (<c>2026-01-03[u-ca=hebrew]</c>).</summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out PlainDate result) => TryParse(TemporalHelpers.ToUtf16(utf8Text), out result);

    /// <inheritdoc />
    static PlainDate IParsable<PlainDate>.Parse(string s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool IParsable<PlainDate>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out PlainDate result) => TryParse(s, out result);

    /// <inheritdoc />
    static PlainDate ISpanParsable<PlainDate>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool ISpanParsable<PlainDate>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out PlainDate result) => TryParse(s, out result);

    /// <inheritdoc />
    static PlainDate IUtf8SpanParsable<PlainDate>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Parse(utf8Text);

    /// <inheritdoc />
    static bool IUtf8SpanParsable<PlainDate>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out PlainDate result) => TryParse(utf8Text, out result);

    /// <inheritdoc />
    public int CompareTo(PlainDate other) => Compare(this, other);

    /// <inheritdoc />
    public int CompareTo(object? obj)
    {
        return obj switch
        {
            null => 1,
            PlainDate other => CompareTo(other),
            _ => throw new ArgumentException("The object is not a PlainDate", nameof(obj)),
        };
    }

    /// <summary>Determines whether a value is before another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator <(PlainDate left, PlainDate right) => Compare(left, right) < 0;

    /// <summary>Determines whether a value is before or equal to another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator <=(PlainDate left, PlainDate right) => Compare(left, right) <= 0;

    /// <summary>Determines whether a value is after another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator >(PlainDate left, PlainDate right) => Compare(left, right) > 0;

    /// <summary>Determines whether a value is after or equal to another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator >=(PlainDate left, PlainDate right) => Compare(left, right) >= 0;

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is PlainDate other && Equals(other);

    /// <summary>Determines whether two values are equal.</summary>
    public static bool operator ==(PlainDate left, PlainDate right) => left.Equals(right);

    /// <summary>Determines whether two values are different.</summary>
    public static bool operator !=(PlainDate left, PlainDate right) => !left.Equals(right);
}
