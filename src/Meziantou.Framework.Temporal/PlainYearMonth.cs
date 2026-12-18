using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Meziantou.Framework.Temporal.Core;
using static Meziantou.Framework.Temporal.Core.TemporalOperations;

namespace Meziantou.Framework.Temporal;

/// <summary>
/// A month of a year of a calendar, with no day (<c>Temporal.PlainYearMonth</c>), such as the month of a bill. The
/// string representation is an ISO 8601 year and month (<c>2026-01</c>); in other calendars, it is the ISO 8601 date of
/// the first day of the month and the calendar (<c>2026-01-19[u-ca=hebrew]</c>). The default value is 1970-01 in the
/// ISO 8601 calendar.
/// </summary>
/// <remarks>
/// <see cref="Compare"/> and the relational operators compare the ISO 8601 dates of reference and ignore the calendar,
/// whereas <see cref="Equals(PlainYearMonth)"/> also compares the calendars.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
[JsonConverter(typeof(TemporalJsonConverter<PlainYearMonth>))]
public readonly struct PlainYearMonth : IEquatable<PlainYearMonth>, IComparable<PlainYearMonth>, IComparable, ISpanFormattable, IUtf8SpanFormattable, ISpanParsable<PlainYearMonth>, IUtf8SpanParsable<PlainYearMonth>
{
    private readonly int _epochDays;
    private readonly TemporalCalendar? _calendar;

    /// <summary>Creates a year and month from the ISO 8601 year and month, a calendar to show it in, and the ISO 8601 day of reference.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The date is not valid, or is outside the range of <see cref="PlainYearMonth"/>.</exception>
    public PlainYearMonth(int isoYear, int isoMonth, TemporalCalendar? calendar = null, int referenceIsoDay = 1)
    {
        if (!IsValidIsoDate(isoYear, isoMonth, referenceIsoDay))
            throw new ArgumentOutOfRangeException(paramName: null, "The date is not valid");

        this = FromIsoDate(new IsoDate(isoYear, isoMonth, referenceIsoDay), calendar);
    }

    private PlainYearMonth(int epochDays, TemporalCalendar? calendar)
    {
        _epochDays = epochDays;
        _calendar = TemporalHelpers.Normalize(calendar);
    }

    internal IsoDate IsoDate => EpochDaysToIsoDate(_epochDays);

    internal string CalendarId => TemporalHelpers.CalendarId(_calendar);

    private CalendarDate CalendarDate => CalendarIsoToDate(CalendarId, IsoDate);

    /// <summary>Gets the calendar.</summary>
    public TemporalCalendar Calendar => _calendar ?? TemporalCalendar.Iso8601;

    /// <inheritdoc cref="PlainDate.Era"/>
    public string? Era => CalendarDate.Era;

    /// <inheritdoc cref="PlainDate.EraYear"/>
    public int? EraYear => (int?)CalendarDate.EraYear;

    /// <inheritdoc cref="PlainDate.Year"/>
    public int Year => (int)CalendarDate.Year;

    /// <inheritdoc cref="PlainDate.Month"/>
    public int Month => CalendarDate.Month;

    /// <inheritdoc cref="PlainDate.MonthCode"/>
    public string MonthCode => CalendarDate.MonthCode;

    /// <inheritdoc cref="PlainDate.DaysInMonth"/>
    public int DaysInMonth => CalendarDate.DaysInMonth;

    /// <inheritdoc cref="PlainDate.DaysInYear"/>
    public int DaysInYear => CalendarDate.DaysInYear;

    /// <inheritdoc cref="PlainDate.MonthsInYear"/>
    public int MonthsInYear => CalendarDate.MonthsInYear;

    /// <inheritdoc cref="PlainDate.InLeapYear"/>
    public bool InLeapYear => CalendarDate.InLeapYear;

    internal static PlainYearMonth FromIsoDate(IsoDate isoDate, TemporalCalendar? calendar)
    {
        if (!IsoYearMonthWithinLimits(isoDate))
            throw new ArgumentOutOfRangeException(nameof(isoDate), "The date is outside the range of PlainYearMonth");

        return new PlainYearMonth((int)IsoDateToEpochDays(isoDate), calendar);
    }

    /// <summary>Creates a year and month from the year and the ordinal of the month of a calendar.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public static PlainYearMonth From(int year, int month, TemporalCalendar? calendar = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        var calendarId = TemporalHelpers.CalendarId(calendar);
        var fields = TemporalFields.Create(calendarId, CalendarFieldNames.Year | CalendarFieldNames.Month | CalendarFieldNames.MonthCode, year, month, monthCode: null, day: null, era: null, eraYear: null, partial: false);
        return FromIsoDate(CalendarYearMonthFromFields(calendarId, fields, TemporalHelpers.ToCore(overflow)), calendar);
    }

    /// <summary>Creates a year and month from the year and the month code of a calendar (5784, <c>M05L</c> in the Hebrew calendar).</summary>
    /// <exception cref="ArgumentException">A value is not valid.</exception>
    public static PlainYearMonth From(int year, string monthCode, TemporalCalendar? calendar = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        var calendarId = TemporalHelpers.CalendarId(calendar);
        var fields = TemporalFields.Create(calendarId, CalendarFieldNames.Year | CalendarFieldNames.Month | CalendarFieldNames.MonthCode, year, month: null, monthCode, day: null, era: null, eraYear: null, partial: false);
        return FromIsoDate(CalendarYearMonthFromFields(calendarId, fields, TemporalHelpers.ToCore(overflow)), calendar);
    }

    /// <summary>Gets a copy with some fields replaced. A month code replaces the month.</summary>
    /// <exception cref="ArgumentException">No field is specified, or a value is not valid.</exception>
    public PlainYearMonth With(int? year = null, int? month = null, string? monthCode = null, string? era = null, int? eraYear = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        var calendar = CalendarId;
        var fields = IsoDateToFields(calendar, IsoDate, CalendarFieldsType.YearMonth);
        var partial = TemporalFields.Create(calendar, CalendarFieldNames.Year | CalendarFieldNames.Month | CalendarFieldNames.MonthCode, year, month, monthCode, day: null, era, eraYear, partial: true);
        fields = CalendarMergeFields(calendar, fields, partial);
        return FromIsoDate(CalendarYearMonthFromFields(calendar, fields, TemporalHelpers.ToCore(overflow)), _calendar);
    }

    /// <summary>Adds the years and the months of a duration. The duration must have no weeks, days or smaller units.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The duration has weeks, days or smaller units.</exception>
    public PlainYearMonth Add(Duration duration, TemporalOverflow overflow = TemporalOverflow.Constrain) => AddDuration(duration, negate: false, overflow);

    private PlainYearMonth AddDuration(Duration duration, bool negate, TemporalOverflow overflow)
    {
        var internalDuration = duration.ToInternal(negate);
        var coreOverflow = TemporalHelpers.ToCore(overflow);
        var durationToAdd = internalDuration.Date;
        if (durationToAdd.Weeks != 0 || durationToAdd.Days != 0 || internalDuration.Time != 0)
            throw new ArgumentOutOfRangeException(nameof(duration), duration, "Only years and months can be added to a PlainYearMonth");

        var calendar = CalendarId;
        var fields = IsoDateToFields(calendar, IsoDate, CalendarFieldsType.YearMonth);
        fields.Day = 1;
        var date = CalendarDateFromFields(calendar, fields, Core.TemporalOverflow.Constrain);
        var addedDate = CalendarDateAdd(calendar, date, durationToAdd, coreOverflow);
        var addedDateFields = IsoDateToFields(calendar, addedDate, CalendarFieldsType.YearMonth);
        return FromIsoDate(CalendarYearMonthFromFields(calendar, addedDateFields, coreOverflow), _calendar);
    }

    /// <summary>Subtracts the years and the months of a duration (<see cref="Add"/> of the negated duration).</summary>
    public PlainYearMonth Subtract(Duration duration, TemporalOverflow overflow = TemporalOverflow.Constrain) => AddDuration(duration, negate: true, overflow);

    /// <summary>Gets the duration in years and months from this month to <paramref name="other"/>. By default, the largest unit is the year.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The calendars are different.</exception>
    public Duration Until(PlainYearMonth other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Until, other, options);

    /// <summary>Gets the duration in years and months from <paramref name="other"/> to this month. By default, the largest unit is the year.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The calendars are different.</exception>
    public Duration Since(PlainYearMonth other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Since, other, options);

    private Duration Difference(DifferenceOperation operation, PlainYearMonth other, TemporalDifferenceOptions? options)
    {
        var calendar = CalendarId;
        if (!CalendarEquals(calendar, other.CalendarId))
            throw new ArgumentOutOfRangeException(nameof(other), other, "The calendars are different");

        var settings = TemporalHelpers.GetDifferenceSettings(operation, options, TemporalUnitGroup.Date, disallowWeekAndDay: true, Core.TemporalUnit.Month, Core.TemporalUnit.Year);
        if (_epochDays == other._epochDays)
            return Duration.Zero;

        var thisFields = IsoDateToFields(calendar, IsoDate, CalendarFieldsType.YearMonth);
        thisFields.Day = 1;
        var thisDate = CalendarDateFromFields(calendar, thisFields, Core.TemporalOverflow.Constrain);
        var otherFields = IsoDateToFields(calendar, other.IsoDate, CalendarFieldsType.YearMonth);
        otherFields.Day = 1;
        var otherDate = CalendarDateFromFields(calendar, otherFields, Core.TemporalOverflow.Constrain);
        var dateDifference = CalendarDateUntil(calendar, thisDate, otherDate, settings.LargestUnit);
        var duration = new InternalDuration(AdjustDateDurationRecord(dateDifference, 0, 0), 0);
        if (settings.SmallestUnit != Core.TemporalUnit.Month || settings.RoundingIncrement != 1)
        {
            var isoDateTime = new IsoDateTime(thisDate, TimeRecord.Midnight);
            var originEpochNs = GetUtcEpochNanoseconds(isoDateTime);
            var destEpochNs = GetUtcEpochNanoseconds(new IsoDateTime(otherDate, TimeRecord.Midnight));
            duration = RoundRelativeDuration(duration, originEpochNs, destEpochNs, isoDateTime, timeZone: null, calendar, settings.LargestUnit, settings.RoundingIncrement, settings.SmallestUnit, settings.RoundingMode);
        }

        return Duration.FromInternal(duration, Core.TemporalUnit.Day, negate: operation == DifferenceOperation.Since);
    }

    /// <summary>Gets the date of a day of the month (clamped to the last day of the month).</summary>
    public PlainDate ToPlainDate(int day)
    {
        var calendar = CalendarId;
        var fields = IsoDateToFields(calendar, IsoDate, CalendarFieldsType.YearMonth);
        var inputFields = TemporalFields.Create(calendar, CalendarFieldNames.Day, year: null, month: null, monthCode: null, day, era: null, eraYear: null, partial: false);
        var mergedFields = CalendarMergeFields(calendar, fields, inputFields);
        return PlainDate.FromIsoDate(CalendarDateFromFields(calendar, mergedFields, Core.TemporalOverflow.Constrain), _calendar);
    }

    /// <summary>Compares the ISO 8601 dates of reference of two values, ignoring their calendars.</summary>
    public static int Compare(PlainYearMonth left, PlainYearMonth right) => left._epochDays.CompareTo(right._epochDays);

    /// <summary>Determines whether two values have the same ISO 8601 date of reference and the same calendar.</summary>
    public bool Equals(PlainYearMonth other) => _epochDays == other._epochDays && CalendarEquals(CalendarId, other.CalendarId);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_epochDays, CalendarId);

    /// <summary>Gets the ISO 8601 string of the year and month (<c>2026-01</c>, or <c>2026-01-19[u-ca=hebrew]</c> in another calendar).</summary>
    public override string ToString() => TemporalYearMonthToString(IsoDate, CalendarId, ShowCalendarOption.Auto);

    /// <summary>Gets the ISO 8601 string of the year and month, with the calendar annotation of the options.</summary>
    public string ToString(TemporalFormatOptions? options) => TemporalYearMonthToString(IsoDate, CalendarId, TemporalHelpers.GetShowCalendar(options));

    private static PlainYearMonth ParseCore(string s)
    {
        var result = TemporalParser.ParseIsoDateTime(s, [TemporalParseGoal.YearMonth]);
        var calendar = TemporalHelpers.GetParsedCalendar(result.Calendar);
        var parsedDate = new IsoDate(result.Year!.Value, result.Month, result.Day);
        if (!IsoYearMonthWithinLimits(parsedDate))
            throw new ArgumentOutOfRangeException(nameof(s), s, "The date is outside the range of PlainYearMonth");

        var fields = IsoDateToFields(calendar.Id, parsedDate, CalendarFieldsType.YearMonth);
        return FromIsoDate(CalendarYearMonthFromFields(calendar.Id, fields, Core.TemporalOverflow.Constrain), calendar);
    }

    /// <summary>Adds a duration (<see cref="Add"/>).</summary>
    public static PlainYearMonth operator +(PlainYearMonth yearMonth, Duration duration) => yearMonth.Add(duration);

    /// <summary>Subtracts a duration (<see cref="Subtract"/>).</summary>
    public static PlainYearMonth operator -(PlainYearMonth yearMonth, Duration duration) => yearMonth.Subtract(duration);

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

    /// <summary>Parses an ISO 8601 year and month (<c>2026-01</c>), with an optional calendar annotation.</summary>
    /// <exception cref="FormatException">The string is not a valid year and month.</exception>
    public static PlainYearMonth Parse(string s) => TemporalHelpers.Parse(s, ParseCore, nameof(PlainYearMonth));

    /// <summary>Parses an ISO 8601 year and month (<c>2026-01</c>), with an optional calendar annotation.</summary>
    /// <exception cref="FormatException">The string is not a valid year and month.</exception>
    public static PlainYearMonth Parse(ReadOnlySpan<char> s) => Parse(s.ToString());

    /// <summary>Parses an ISO 8601 year and month (<c>2026-01</c>), with an optional calendar annotation.</summary>
    /// <exception cref="FormatException">The string is not valid UTF-8 or not a valid year and month.</exception>
    public static PlainYearMonth Parse(ReadOnlySpan<byte> utf8Text) => Parse(TemporalHelpers.ToUtf16(utf8Text) ?? throw new FormatException("The text is not valid UTF-8"));

    /// <summary>Parses an ISO 8601 year and month (<c>2026-01</c>), with an optional calendar annotation.</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out PlainYearMonth result) => TemporalHelpers.TryParse(s, ParseCore, out result);

    /// <summary>Parses an ISO 8601 year and month (<c>2026-01</c>), with an optional calendar annotation.</summary>
    public static bool TryParse(ReadOnlySpan<char> s, out PlainYearMonth result) => TryParse(s.ToString(), out result);

    /// <summary>Parses an ISO 8601 year and month (<c>2026-01</c>), with an optional calendar annotation.</summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out PlainYearMonth result) => TryParse(TemporalHelpers.ToUtf16(utf8Text), out result);

    /// <inheritdoc />
    static PlainYearMonth IParsable<PlainYearMonth>.Parse(string s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool IParsable<PlainYearMonth>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out PlainYearMonth result) => TryParse(s, out result);

    /// <inheritdoc />
    static PlainYearMonth ISpanParsable<PlainYearMonth>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool ISpanParsable<PlainYearMonth>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out PlainYearMonth result) => TryParse(s, out result);

    /// <inheritdoc />
    static PlainYearMonth IUtf8SpanParsable<PlainYearMonth>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Parse(utf8Text);

    /// <inheritdoc />
    static bool IUtf8SpanParsable<PlainYearMonth>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out PlainYearMonth result) => TryParse(utf8Text, out result);

    /// <inheritdoc />
    public int CompareTo(PlainYearMonth other) => Compare(this, other);

    /// <inheritdoc />
    public int CompareTo(object? obj)
    {
        return obj switch
        {
            null => 1,
            PlainYearMonth other => CompareTo(other),
            _ => throw new ArgumentException("The object is not a PlainYearMonth", nameof(obj)),
        };
    }

    /// <summary>Determines whether a value is before another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator <(PlainYearMonth left, PlainYearMonth right) => Compare(left, right) < 0;

    /// <summary>Determines whether a value is before or equal to another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator <=(PlainYearMonth left, PlainYearMonth right) => Compare(left, right) <= 0;

    /// <summary>Determines whether a value is after another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator >(PlainYearMonth left, PlainYearMonth right) => Compare(left, right) > 0;

    /// <summary>Determines whether a value is after or equal to another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator >=(PlainYearMonth left, PlainYearMonth right) => Compare(left, right) >= 0;

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is PlainYearMonth other && Equals(other);

    /// <summary>Determines whether two values are equal.</summary>
    public static bool operator ==(PlainYearMonth left, PlainYearMonth right) => left.Equals(right);

    /// <summary>Determines whether two values are different.</summary>
    public static bool operator !=(PlainYearMonth left, PlainYearMonth right) => !left.Equals(right);
}
