using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Meziantou.Framework.Temporal.Core;
using static Meziantou.Framework.Temporal.Core.TemporalOperations;

namespace Meziantou.Framework.Temporal;

/// <summary>
/// A day of a month of a calendar, with no year (<c>Temporal.PlainMonthDay</c>), such as a birthday. The string
/// representation is an ISO 8601 month and day (<c>01-03</c>); in other calendars, it is an ISO 8601 date of reference
/// and the calendar (<c>1972-01-19[u-ca=hebrew]</c>). The default value is January 1 in the ISO 8601 calendar.
/// </summary>
/// <remarks>The type has no order: the order of the days depends on the year.</remarks>
[StructLayout(LayoutKind.Auto)]
[JsonConverter(typeof(TemporalJsonConverter<PlainMonthDay>))]
public readonly struct PlainMonthDay : IEquatable<PlainMonthDay>, ISpanFormattable, IUtf8SpanFormattable, ISpanParsable<PlainMonthDay>, IUtf8SpanParsable<PlainMonthDay>
{
    /// <summary>The epoch day of 1972-01-01, the ISO 8601 date of reference of <see langword="default"/>.</summary>
    private const int ReferenceEpochDays = 730;

    // Relative to 1972-01-01, so that default is January 1 with the reference year 1972 of the ISO 8601 calendar
    private readonly int _epochDaysFrom1972;
    private readonly TemporalCalendar? _calendar;

    /// <summary>Creates a month and day from the ISO 8601 month and day, a calendar to show it in, and the ISO 8601 year of reference.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The date is not valid.</exception>
    public PlainMonthDay(int isoMonth, int isoDay, TemporalCalendar? calendar = null, int referenceIsoYear = 1972)
    {
        if (!IsValidIsoDate(referenceIsoYear, isoMonth, isoDay))
            throw new ArgumentOutOfRangeException(paramName: null, "The date is not valid");

        this = FromIsoDate(new IsoDate(referenceIsoYear, isoMonth, isoDay), calendar);
    }

    private PlainMonthDay(int epochDays, TemporalCalendar? calendar)
    {
        _epochDaysFrom1972 = epochDays - ReferenceEpochDays;
        _calendar = TemporalHelpers.Normalize(calendar);
    }

    internal IsoDate IsoDate => EpochDaysToIsoDate((long)_epochDaysFrom1972 + ReferenceEpochDays);

    internal string CalendarId => TemporalHelpers.CalendarId(_calendar);

    private CalendarDate CalendarDate => CalendarIsoToDate(CalendarId, IsoDate);

    /// <summary>Gets the calendar.</summary>
    public TemporalCalendar Calendar => _calendar ?? TemporalCalendar.Iso8601;

    /// <inheritdoc cref="PlainDate.MonthCode"/>
    public string MonthCode => CalendarDate.MonthCode;

    /// <inheritdoc cref="PlainDate.Day"/>
    public int Day => CalendarDate.Day;

    internal static PlainMonthDay FromIsoDate(IsoDate isoDate, TemporalCalendar? calendar)
    {
        if (!IsoDateWithinLimits(isoDate))
            throw new ArgumentOutOfRangeException(nameof(isoDate), "The date is outside the range of PlainMonthDay");

        return new PlainMonthDay((int)IsoDateToEpochDays(isoDate), calendar);
    }

    /// <summary>Creates a month and day from the month code and the day of a calendar (<c>M02</c>, 29).</summary>
    /// <exception cref="ArgumentException">A value is not valid.</exception>
    public static PlainMonthDay From(string monthCode, int day, TemporalCalendar? calendar = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        ArgumentNullException.ThrowIfNull(monthCode);
        var calendarId = TemporalHelpers.CalendarId(calendar);
        var fields = TemporalFields.Create(calendarId, CalendarFieldNames.YearMonthDay, year: null, month: null, monthCode, day, era: null, eraYear: null, partial: false);
        return FromIsoDate(CalendarMonthDayFromFields(calendarId, fields, TemporalHelpers.ToCore(overflow)), calendar);
    }

    /// <summary>Creates a month and day from the month and the day of a calendar. In a calendar other than ISO 8601, the ordinal of a month depends on the year: <paramref name="year"/> is required.</summary>
    /// <exception cref="ArgumentException">A value is not valid.</exception>
    public static PlainMonthDay From(int month, int day, TemporalCalendar? calendar = null, int? year = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        var calendarId = TemporalHelpers.CalendarId(calendar);
        var fields = TemporalFields.Create(calendarId, CalendarFieldNames.YearMonthDay, year, month, monthCode: null, day, era: null, eraYear: null, partial: false);
        return FromIsoDate(CalendarMonthDayFromFields(calendarId, fields, TemporalHelpers.ToCore(overflow)), calendar);
    }

    /// <summary>Gets a copy with some fields replaced. A month needs a year in a calendar other than ISO 8601.</summary>
    /// <exception cref="ArgumentException">No field is specified, or a value is not valid.</exception>
    public PlainMonthDay With(string? monthCode = null, int? day = null, int? month = null, int? year = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        var calendar = CalendarId;
        var fields = IsoDateToFields(calendar, IsoDate, CalendarFieldsType.MonthDay);
        var partial = TemporalFields.Create(calendar, CalendarFieldNames.YearMonthDay, year, month, monthCode, day, era: null, eraYear: null, partial: true);
        fields = CalendarMergeFields(calendar, fields, partial);
        return FromIsoDate(CalendarMonthDayFromFields(calendar, fields, TemporalHelpers.ToCore(overflow)), _calendar);
    }

    /// <summary>Gets the date of this day in a year of the calendar (February 29 becomes February 28 in a common year).</summary>
    public PlainDate ToPlainDate(int year)
    {
        var calendar = CalendarId;
        var fields = IsoDateToFields(calendar, IsoDate, CalendarFieldsType.MonthDay);
        var inputFields = TemporalFields.Create(calendar, CalendarFieldNames.Year, year, month: null, monthCode: null, day: null, era: null, eraYear: null, partial: false);
        var mergedFields = CalendarMergeFields(calendar, fields, inputFields);
        return PlainDate.FromIsoDate(CalendarDateFromFields(calendar, mergedFields, Core.TemporalOverflow.Constrain), _calendar);
    }

    /// <summary>Determines whether two values have the same ISO 8601 date of reference and the same calendar.</summary>
    public bool Equals(PlainMonthDay other) => _epochDaysFrom1972 == other._epochDaysFrom1972 && CalendarEquals(CalendarId, other.CalendarId);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_epochDaysFrom1972, CalendarId);

    /// <summary>Gets the ISO 8601 string of the month and day (<c>01-03</c>, or <c>1972-01-19[u-ca=hebrew]</c> in another calendar).</summary>
    public override string ToString() => TemporalMonthDayToString(IsoDate, CalendarId, ShowCalendarOption.Auto);

    /// <summary>Gets the ISO 8601 string of the month and day, with the calendar annotation of the options.</summary>
    public string ToString(TemporalFormatOptions? options) => TemporalMonthDayToString(IsoDate, CalendarId, TemporalHelpers.GetShowCalendar(options));

    private static PlainMonthDay ParseCore(string s)
    {
        var result = TemporalParser.ParseIsoDateTime(s, [TemporalParseGoal.MonthDay]);
        var calendar = TemporalHelpers.GetParsedCalendar(result.Calendar);
        if (calendar.Id == IsoCalendar)
            return FromIsoDate(new IsoDate(1972, result.Month, result.Day), calendar);

        var parsedDate = new IsoDate(result.Year!.Value, result.Month, result.Day);
        if (!IsoDateWithinLimits(parsedDate))
            throw new ArgumentOutOfRangeException(nameof(s), s, "The date is outside the range of Temporal");

        var fields = IsoDateToFields(calendar.Id, parsedDate, CalendarFieldsType.MonthDay);
        return FromIsoDate(CalendarMonthDayFromFields(calendar.Id, fields, Core.TemporalOverflow.Constrain), calendar);
    }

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

    /// <summary>Parses an ISO 8601 month and day (<c>01-03</c>, <c>--01-03</c>), with an optional calendar annotation.</summary>
    /// <exception cref="FormatException">The string is not a valid month and day.</exception>
    public static PlainMonthDay Parse(string s) => TemporalHelpers.Parse(s, ParseCore, nameof(PlainMonthDay));

    /// <summary>Parses an ISO 8601 month and day (<c>01-03</c>, <c>--01-03</c>), with an optional calendar annotation.</summary>
    /// <exception cref="FormatException">The string is not a valid month and day.</exception>
    public static PlainMonthDay Parse(ReadOnlySpan<char> s) => Parse(s.ToString());

    /// <summary>Parses an ISO 8601 month and day (<c>01-03</c>, <c>--01-03</c>), with an optional calendar annotation.</summary>
    /// <exception cref="FormatException">The string is not valid UTF-8 or not a valid month and day.</exception>
    public static PlainMonthDay Parse(ReadOnlySpan<byte> utf8Text) => Parse(TemporalHelpers.ToUtf16(utf8Text) ?? throw new FormatException("The text is not valid UTF-8"));

    /// <summary>Parses an ISO 8601 month and day (<c>01-03</c>, <c>--01-03</c>), with an optional calendar annotation.</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out PlainMonthDay result) => TemporalHelpers.TryParse(s, ParseCore, out result);

    /// <summary>Parses an ISO 8601 month and day (<c>01-03</c>, <c>--01-03</c>), with an optional calendar annotation.</summary>
    public static bool TryParse(ReadOnlySpan<char> s, out PlainMonthDay result) => TryParse(s.ToString(), out result);

    /// <summary>Parses an ISO 8601 month and day (<c>01-03</c>, <c>--01-03</c>), with an optional calendar annotation.</summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out PlainMonthDay result) => TryParse(TemporalHelpers.ToUtf16(utf8Text), out result);

    /// <inheritdoc />
    static PlainMonthDay IParsable<PlainMonthDay>.Parse(string s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool IParsable<PlainMonthDay>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out PlainMonthDay result) => TryParse(s, out result);

    /// <inheritdoc />
    static PlainMonthDay ISpanParsable<PlainMonthDay>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool ISpanParsable<PlainMonthDay>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out PlainMonthDay result) => TryParse(s, out result);

    /// <inheritdoc />
    static PlainMonthDay IUtf8SpanParsable<PlainMonthDay>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Parse(utf8Text);

    /// <inheritdoc />
    static bool IUtf8SpanParsable<PlainMonthDay>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out PlainMonthDay result) => TryParse(utf8Text, out result);

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is PlainMonthDay other && Equals(other);

    /// <summary>Determines whether two values are equal.</summary>
    public static bool operator ==(PlainMonthDay left, PlainMonthDay right) => left.Equals(right);

    /// <summary>Determines whether two values are different.</summary>
    public static bool operator !=(PlainMonthDay left, PlainMonthDay right) => !left.Equals(right);
}
