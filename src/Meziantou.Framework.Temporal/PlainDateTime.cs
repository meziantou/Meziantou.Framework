using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Meziantou.Framework.Temporal.Core;
using static Meziantou.Framework.Temporal.Core.TemporalOperations;

namespace Meziantou.Framework.Temporal;

/// <summary>
/// A calendar date and a wall-clock time with nanosecond precision, with no time zone (<c>Temporal.PlainDateTime</c>).
/// The string representation is an ISO 8601 date and time, with the calendar when it is not ISO 8601
/// (<c>2026-01-03T13:05:30.5</c>). The default value is 1970-01-01T00:00 in the ISO 8601 calendar.
/// </summary>
/// <remarks>
/// <see cref="Compare"/> and the relational operators compare the ISO 8601 dates and times and ignore the calendar,
/// whereas <see cref="Equals(PlainDateTime)"/> also compares the calendars.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
[JsonConverter(typeof(TemporalJsonConverter<PlainDateTime>))]
public readonly struct PlainDateTime : IEquatable<PlainDateTime>, IComparable<PlainDateTime>, IComparable, ISpanFormattable, IUtf8SpanFormattable, ISpanParsable<PlainDateTime>, IUtf8SpanParsable<PlainDateTime>
{
    private readonly int _epochDays;
    private readonly long _nanosecondOfDay;
    private readonly TemporalCalendar? _calendar;

    /// <summary>Creates a date and time from the fields of the ISO 8601 calendar, and a calendar to show it in.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The date or the time is not valid, or is outside the range of <see cref="PlainDateTime"/>.</exception>
    public PlainDateTime(int isoYear, int isoMonth, int isoDay, int hour = 0, int minute = 0, int second = 0, int millisecond = 0, int microsecond = 0, int nanosecond = 0, TemporalCalendar? calendar = null)
    {
        if (!IsValidIsoDate(isoYear, isoMonth, isoDay))
            throw new ArgumentOutOfRangeException(paramName: null, "The date is not valid");

        if (!IsValidTime(hour, minute, second, millisecond, microsecond, nanosecond))
            throw new ArgumentOutOfRangeException(paramName: null, "The time is not valid");

        this = FromIsoDateTime(new IsoDateTime(new IsoDate(isoYear, isoMonth, isoDay), new TimeRecord(0, hour, minute, second, millisecond, microsecond, nanosecond)), calendar);
    }

    private PlainDateTime(int epochDays, long nanosecondOfDay, TemporalCalendar? calendar)
    {
        _epochDays = epochDays;
        _nanosecondOfDay = nanosecondOfDay;
        _calendar = TemporalHelpers.Normalize(calendar);
    }

    /// <summary>Gets the earliest date and time (-271821-04-19T00:00:00.000000001).</summary>
    public static PlainDateTime MinValue => new((int)IsoDateToEpochDays(new IsoDate(-271_821, 4, 19)), 1, calendar: null);

    /// <summary>Gets the latest date and time (+275760-09-13T23:59:59.999999999).</summary>
    public static PlainDateTime MaxValue => new((int)IsoDateToEpochDays(new IsoDate(275_760, 9, 13)), TemporalMath.NsPerDayLong - 1, calendar: null);

    internal IsoDateTime IsoDateTime => new(EpochDaysToIsoDate(_epochDays), PlainTime.TimeRecord);

    internal string CalendarId => TemporalHelpers.CalendarId(_calendar);

    private CalendarDate CalendarDate => CalendarIsoToDate(CalendarId, EpochDaysToIsoDate(_epochDays));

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

    /// <inheritdoc cref="PlainDate.Day"/>
    public int Day => CalendarDate.Day;

    /// <inheritdoc cref="PlainDate.DayOfWeek"/>
    public int DayOfWeek => CalendarDate.DayOfWeek;

    /// <inheritdoc cref="PlainDate.DayOfYear"/>
    public int DayOfYear => CalendarDate.DayOfYear;

    /// <inheritdoc cref="PlainDate.WeekOfYear"/>
    public int? WeekOfYear => CalendarDate.WeekOfYear;

    /// <inheritdoc cref="PlainDate.YearOfWeek"/>
    public int? YearOfWeek => (int?)CalendarDate.YearOfWeek;

    /// <inheritdoc cref="PlainDate.DaysInWeek"/>
    public int DaysInWeek => CalendarDate.DaysInWeek;

    /// <inheritdoc cref="PlainDate.DaysInMonth"/>
    public int DaysInMonth => CalendarDate.DaysInMonth;

    /// <inheritdoc cref="PlainDate.DaysInYear"/>
    public int DaysInYear => CalendarDate.DaysInYear;

    /// <inheritdoc cref="PlainDate.MonthsInYear"/>
    public int MonthsInYear => CalendarDate.MonthsInYear;

    /// <inheritdoc cref="PlainDate.InLeapYear"/>
    public bool InLeapYear => CalendarDate.InLeapYear;

    private PlainTime PlainTime => PlainTime.FromTimeRecord(NanosecondsToTimeRecord(_nanosecondOfDay, 0));

    /// <inheritdoc cref="PlainTime.Hour"/>
    public int Hour => PlainTime.Hour;

    /// <inheritdoc cref="PlainTime.Minute"/>
    public int Minute => PlainTime.Minute;

    /// <inheritdoc cref="PlainTime.Second"/>
    public int Second => PlainTime.Second;

    /// <inheritdoc cref="PlainTime.Millisecond"/>
    public int Millisecond => PlainTime.Millisecond;

    /// <inheritdoc cref="PlainTime.Microsecond"/>
    public int Microsecond => PlainTime.Microsecond;

    /// <inheritdoc cref="PlainTime.Nanosecond"/>
    public int Nanosecond => PlainTime.Nanosecond;

    internal static PlainDateTime FromIsoDateTime(IsoDateTime isoDateTime, TemporalCalendar? calendar)
    {
        if (!IsoDateTimeWithinLimits(isoDateTime))
            throw new ArgumentOutOfRangeException(nameof(isoDateTime), "The date and time is outside the range of PlainDateTime");

        return new PlainDateTime((int)IsoDateToEpochDays(isoDateTime.Date), isoDateTime.Time.TotalNanoseconds, calendar);
    }

    /// <summary>Creates a date and time from the fields of a calendar.</summary>
    /// <param name="year">The year of the calendar.</param>
    /// <param name="month">The ordinal of the month in the year, from 1.</param>
    /// <param name="day">The day of the month, from 1.</param>
    /// <param name="hour">The hour.</param>
    /// <param name="minute">The minute.</param>
    /// <param name="second">The second.</param>
    /// <param name="millisecond">The millisecond.</param>
    /// <param name="microsecond">The microsecond.</param>
    /// <param name="nanosecond">The nanosecond.</param>
    /// <param name="calendar">The calendar, the ISO 8601 calendar when <see langword="null"/>.</param>
    /// <param name="overflow"><see cref="TemporalOverflow.Constrain"/> clamps the values out of range, <see cref="TemporalOverflow.Reject"/> throws.</param>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
    public static PlainDateTime From(int year, int month, int day, int hour = 0, int minute = 0, int second = 0, int millisecond = 0, int microsecond = 0, int nanosecond = 0, TemporalCalendar? calendar = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        var calendarId = TemporalHelpers.CalendarId(calendar);
        var fields = TemporalFields.Create(calendarId, CalendarFieldNames.YearMonthDay | CalendarFieldNames.Time, year, month, monthCode: null, day, era: null, eraYear: null, partial: false);
        TemporalFields.SetTime(fields, hour, minute, second, millisecond, microsecond, nanosecond);
        return FromIsoDateTime(InterpretTemporalDateTimeFields(calendarId, fields, TemporalHelpers.ToCore(overflow)), calendar);
    }

    /// <summary>Creates a date and time from the date and time of a <see cref="DateTime"/>, ignoring its <see cref="DateTime.Kind"/>.</summary>
    public static PlainDateTime FromDateTime(DateTime value) => FromIsoDateTime(new IsoDateTime(new IsoDate(value.Year, value.Month, value.Day), NanosecondsToTimeRecord(value.TimeOfDay.Ticks * 100, 0)), calendar: null);

    /// <summary>Gets the <see cref="DateTime"/> of the date and time (<see cref="DateTimeKind.Unspecified"/>), truncated to 100 nanoseconds.</summary>
    /// <exception cref="OverflowException">The year is not between 1 and 9999.</exception>
    public DateTime ToDateTime() => ToPlainDate().ToDateOnly().ToDateTime(PlainTime.ToTimeOnly(), DateTimeKind.Unspecified);

    /// <summary>Gets a copy with some fields replaced. A month code replaces the month.</summary>
    /// <exception cref="ArgumentException">No field is specified, or a value is not valid.</exception>
    public PlainDateTime With(int? year = null, int? month = null, string? monthCode = null, int? day = null, int? hour = null, int? minute = null, int? second = null, int? millisecond = null, int? microsecond = null, int? nanosecond = null, string? era = null, int? eraYear = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        if (year is null && month is null && monthCode is null && day is null && era is null && eraYear is null && !TemporalFields.HasAny(hour, minute, second, millisecond, microsecond, nanosecond))
            throw new ArgumentException("At least one field must be specified", paramName: null);

        var calendar = CalendarId;
        var isoDateTime = IsoDateTime;
        var fields = IsoDateToFields(calendar, isoDateTime.Date, CalendarFieldsType.Date);
        fields.SetTime(isoDateTime.Time);
        var partial = TemporalFields.Create(calendar, CalendarFieldNames.YearMonthDay | CalendarFieldNames.Time, year, month, monthCode, day, era, eraYear, partial: true);
        TemporalFields.SetTime(partial, hour, minute, second, millisecond, microsecond, nanosecond);
        fields = CalendarMergeFields(calendar, fields, partial);
        return FromIsoDateTime(InterpretTemporalDateTimeFields(calendar, fields, TemporalHelpers.ToCore(overflow)), _calendar);
    }

    /// <summary>Gets a copy with the time replaced (midnight when <paramref name="time"/> is <see langword="null"/>).</summary>
    public PlainDateTime WithPlainTime(PlainTime? time = null) => FromIsoDateTime(new IsoDateTime(EpochDaysToIsoDate(_epochDays), (time ?? default).TimeRecord), _calendar);

    /// <summary>Gets the same ISO 8601 date and time in another calendar.</summary>
    public PlainDateTime WithCalendar(TemporalCalendar calendar)
    {
        return new PlainDateTime(_epochDays, _nanosecondOfDay, calendar);
    }

    /// <summary>Adds a duration: the time first (days are 24 hours), then years, months, weeks and days in the calendar.</summary>
    /// <param name="duration">The duration to add.</param>
    /// <param name="overflow">When the day does not exist in the resulting month, <see cref="TemporalOverflow.Constrain"/> uses the last day of the month, and <see cref="TemporalOverflow.Reject"/> throws.</param>
    public PlainDateTime Add(Duration duration, TemporalOverflow overflow = TemporalOverflow.Constrain) => AddDuration(duration, negate: false, overflow);

    private PlainDateTime AddDuration(Duration duration, bool negate, TemporalOverflow overflow)
    {
        var isoDateTime = IsoDateTime;
        var internalDuration = duration.ToInternalWith24HourDays(negate);
        var timeResult = AddTime(isoDateTime.Time, internalDuration.Time);
        var dateDuration = AdjustDateDurationRecord(internalDuration.Date, timeResult.Days);
        var addedDate = CalendarDateAdd(CalendarId, isoDateTime.Date, dateDuration, TemporalHelpers.ToCore(overflow));
        return FromIsoDateTime(new IsoDateTime(addedDate, timeResult.WithoutDays()), _calendar);
    }

    /// <summary>Subtracts a duration (<see cref="Add"/> of the negated duration).</summary>
    public PlainDateTime Subtract(Duration duration, TemporalOverflow overflow = TemporalOverflow.Constrain) => AddDuration(duration, negate: true, overflow);

    /// <summary>Gets the duration from this date and time to <paramref name="other"/>. By default, the largest unit is the day.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The calendars are different.</exception>
    public Duration Until(PlainDateTime other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Until, other, options);

    /// <summary>Gets the duration from <paramref name="other"/> to this date and time. By default, the largest unit is the day.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The calendars are different.</exception>
    public Duration Since(PlainDateTime other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Since, other, options);

    private Duration Difference(DifferenceOperation operation, PlainDateTime other, TemporalDifferenceOptions? options)
    {
        var calendar = CalendarId;
        if (!CalendarEquals(calendar, other.CalendarId))
            throw new ArgumentOutOfRangeException(nameof(other), other, "The calendars are different");

        var settings = TemporalHelpers.GetDifferenceSettings(operation, options, TemporalUnitGroup.DateTime, disallowWeekAndDay: false, Core.TemporalUnit.Nanosecond, Core.TemporalUnit.Day);
        if (_epochDays == other._epochDays && _nanosecondOfDay == other._nanosecondOfDay)
            return Duration.Zero;

        var internalDuration = DifferencePlainDateTimeWithRounding(IsoDateTime, other.IsoDateTime, calendar, settings.LargestUnit, settings.RoundingIncrement, settings.SmallestUnit, settings.RoundingMode);
        return Duration.FromInternal(internalDuration, settings.LargestUnit, negate: operation == DifferenceOperation.Since);
    }

    /// <summary>Rounds the date and time to a unit (<see cref="TemporalUnit.Day"/> to <see cref="TemporalUnit.Nanosecond"/>), with <see cref="TemporalRoundingMode.HalfExpand"/>.</summary>
    public PlainDateTime Round(TemporalUnit smallestUnit) => Round(new TemporalRoundingOptions { SmallestUnit = smallestUnit });

    /// <summary>Rounds the date and time to a multiple of a unit (<see cref="TemporalUnit.Day"/> to <see cref="TemporalUnit.Nanosecond"/>). The increment must divide the next larger unit, and be 1 for days.</summary>
    public PlainDateTime Round(TemporalRoundingOptions options)
    {
        var roundingIncrement = TemporalHelpers.ValidateRoundingIncrement(options.RoundingIncrement, nameof(options) + "." + nameof(options.RoundingIncrement));
        var roundingMode = TemporalHelpers.ToCore(options.RoundingMode, nameof(options) + "." + nameof(options.RoundingMode));
        var smallestUnit = TemporalHelpers.ToCore(options.SmallestUnit, nameof(options) + "." + nameof(options.SmallestUnit));
        ValidateTemporalUnitValue(smallestUnit, TemporalUnitGroup.Time, Core.TemporalUnit.Day);
        if (smallestUnit == Core.TemporalUnit.Day)
        {
            ValidateTemporalRoundingIncrement(roundingIncrement, 1, inclusive: true);
        }
        else
        {
            ValidateTemporalRoundingIncrement(roundingIncrement, MaximumTemporalDurationRoundingIncrement(smallestUnit), inclusive: false);
        }

        if (smallestUnit == Core.TemporalUnit.Nanosecond && roundingIncrement == 1)
            return this;

        return FromIsoDateTime(RoundIsoDateTime(IsoDateTime, roundingIncrement, smallestUnit, roundingMode), _calendar);
    }

    /// <summary>Gets the date.</summary>
    public PlainDate ToPlainDate() => PlainDate.FromIsoDate(EpochDaysToIsoDate(_epochDays), _calendar);

    /// <summary>Gets the time.</summary>
    public PlainTime ToPlainTime() => PlainTime;

    /// <summary>Gets the instant at which the clocks of a time zone show this date and time.</summary>
    /// <param name="timeZone">The time zone.</param>
    /// <param name="disambiguation">The instant to use when the time zone skips the time (a gap) or repeats it (a fold).</param>
    /// <exception cref="ArgumentException">The time is skipped or repeated, and <paramref name="disambiguation"/> is <see cref="TemporalDisambiguation.Reject"/>.</exception>
    public ZonedDateTime ToZonedDateTime(TemporalTimeZone timeZone, TemporalDisambiguation disambiguation = TemporalDisambiguation.Compatible) => ZonedDateTime.From(this, timeZone, disambiguation);

    /// <summary>Compares the ISO 8601 dates and times of two values, ignoring their calendars.</summary>
    public static int Compare(PlainDateTime left, PlainDateTime right)
    {
        var result = left._epochDays.CompareTo(right._epochDays);
        return result != 0 ? result : left._nanosecondOfDay.CompareTo(right._nanosecondOfDay);
    }

    /// <summary>Determines whether two values are the same ISO 8601 date and time in the same calendar.</summary>
    public bool Equals(PlainDateTime other) => _epochDays == other._epochDays && _nanosecondOfDay == other._nanosecondOfDay && CalendarEquals(CalendarId, other.CalendarId);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_epochDays, _nanosecondOfDay, CalendarId);

    /// <summary>Gets the ISO 8601 string of the date and time, with the calendar when it is not ISO 8601 (<c>2026-01-03T13:05:30.5</c>).</summary>
    public override string ToString() => IsoDateTimeToString(IsoDateTime, CalendarId, PrecisionAuto, ShowCalendarOption.Auto);

    /// <summary>Gets the ISO 8601 string of the date and time, with the precision and the calendar annotation of the options.</summary>
    public string ToString(TemporalFormatOptions? options)
    {
        if (options?.SmallestUnit is TemporalUnit.Hour)
            throw new ArgumentOutOfRangeException(nameof(options), options.SmallestUnit, "The smallest unit cannot be Hour");

        var showCalendar = TemporalHelpers.GetShowCalendar(options);
        var precision = TemporalHelpers.GetSecondsPrecision(options, allowMinute: true, out var roundingMode);
        var result = RoundIsoDateTime(IsoDateTime, precision.Increment, precision.Unit, roundingMode);
        if (!IsoDateTimeWithinLimits(result))
            throw new ArgumentOutOfRangeException(nameof(options), "The rounded date and time is outside the range of PlainDateTime");

        return IsoDateTimeToString(result, CalendarId, precision.Precision, showCalendar);
    }

    private static PlainDateTime ParseCore(string s)
    {
        var result = TemporalParser.ParseIsoDateTime(s, [TemporalParseGoal.DateTime]);
        var time = result.HasTime ? result.Time : TimeRecord.Midnight;
        var calendar = TemporalHelpers.GetParsedCalendar(result.Calendar);
        return FromIsoDateTime(new IsoDateTime(new IsoDate(result.Year!.Value, result.Month, result.Day), time), calendar);
    }

    /// <summary>Adds a duration (<see cref="Add"/>).</summary>
    public static PlainDateTime operator +(PlainDateTime dateTime, Duration duration) => dateTime.Add(duration);

    /// <summary>Subtracts a duration (<see cref="Subtract"/>).</summary>
    public static PlainDateTime operator -(PlainDateTime dateTime, Duration duration) => dateTime.Subtract(duration);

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

    /// <summary>Parses an ISO 8601 date and time (<c>2026-01-03T13:05</c>), with an optional calendar annotation.</summary>
    /// <exception cref="FormatException">The string is not a valid date and time.</exception>
    public static PlainDateTime Parse(string s) => TemporalHelpers.Parse(s, ParseCore, nameof(PlainDateTime));

    /// <summary>Parses an ISO 8601 date and time (<c>2026-01-03T13:05</c>), with an optional calendar annotation.</summary>
    /// <exception cref="FormatException">The string is not a valid date and time.</exception>
    public static PlainDateTime Parse(ReadOnlySpan<char> s) => Parse(s.ToString());

    /// <summary>Parses an ISO 8601 date and time (<c>2026-01-03T13:05</c>), with an optional calendar annotation.</summary>
    /// <exception cref="FormatException">The string is not valid UTF-8 or not a valid date and time.</exception>
    public static PlainDateTime Parse(ReadOnlySpan<byte> utf8Text) => Parse(TemporalHelpers.ToUtf16(utf8Text) ?? throw new FormatException("The text is not valid UTF-8"));

    /// <summary>Parses an ISO 8601 date and time (<c>2026-01-03T13:05</c>), with an optional calendar annotation.</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out PlainDateTime result) => TemporalHelpers.TryParse(s, ParseCore, out result);

    /// <summary>Parses an ISO 8601 date and time (<c>2026-01-03T13:05</c>), with an optional calendar annotation.</summary>
    public static bool TryParse(ReadOnlySpan<char> s, out PlainDateTime result) => TryParse(s.ToString(), out result);

    /// <summary>Parses an ISO 8601 date and time (<c>2026-01-03T13:05</c>), with an optional calendar annotation.</summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out PlainDateTime result) => TryParse(TemporalHelpers.ToUtf16(utf8Text), out result);

    /// <inheritdoc />
    static PlainDateTime IParsable<PlainDateTime>.Parse(string s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool IParsable<PlainDateTime>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out PlainDateTime result) => TryParse(s, out result);

    /// <inheritdoc />
    static PlainDateTime ISpanParsable<PlainDateTime>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool ISpanParsable<PlainDateTime>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out PlainDateTime result) => TryParse(s, out result);

    /// <inheritdoc />
    static PlainDateTime IUtf8SpanParsable<PlainDateTime>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Parse(utf8Text);

    /// <inheritdoc />
    static bool IUtf8SpanParsable<PlainDateTime>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out PlainDateTime result) => TryParse(utf8Text, out result);

    /// <inheritdoc />
    public int CompareTo(PlainDateTime other) => Compare(this, other);

    /// <inheritdoc />
    public int CompareTo(object? obj)
    {
        return obj switch
        {
            null => 1,
            PlainDateTime other => CompareTo(other),
            _ => throw new ArgumentException("The object is not a PlainDateTime", nameof(obj)),
        };
    }

    /// <summary>Determines whether a value is before another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator <(PlainDateTime left, PlainDateTime right) => Compare(left, right) < 0;

    /// <summary>Determines whether a value is before or equal to another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator <=(PlainDateTime left, PlainDateTime right) => Compare(left, right) <= 0;

    /// <summary>Determines whether a value is after another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator >(PlainDateTime left, PlainDateTime right) => Compare(left, right) > 0;

    /// <summary>Determines whether a value is after or equal to another (ISO 8601 order, ignoring the calendar).</summary>
    public static bool operator >=(PlainDateTime left, PlainDateTime right) => Compare(left, right) >= 0;

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is PlainDateTime other && Equals(other);

    /// <summary>Determines whether two values are equal.</summary>
    public static bool operator ==(PlainDateTime left, PlainDateTime right) => left.Equals(right);

    /// <summary>Determines whether two values are different.</summary>
    public static bool operator !=(PlainDateTime left, PlainDateTime right) => !left.Equals(right);
}
