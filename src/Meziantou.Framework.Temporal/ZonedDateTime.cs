using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Meziantou.Framework.Temporal.Core;
using static Meziantou.Framework.Temporal.Core.TemporalOperations;

namespace Meziantou.Framework.Temporal;

/// <summary>
/// An exact point in time in a time zone and a calendar (<c>Temporal.ZonedDateTime</c>): the date and the time shown by
/// the clocks of the time zone at an instant. Adding days or months keeps the wall-clock time across the changes of
/// offset of the time zone (daylight saving time). The string representation is an RFC 9557 date and time
/// (<c>2026-01-03T13:05:00+01:00[Europe/Paris]</c>). The default value is the Unix epoch in UTC.
/// </summary>
/// <remarks>
/// <see cref="Compare"/> and the relational operators compare the instants and ignore the time zones and the calendars,
/// whereas <see cref="Equals(ZonedDateTime)"/> also compares the time zones and the calendars.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
[JsonConverter(typeof(TemporalJsonConverter<ZonedDateTime>))]
public readonly struct ZonedDateTime : IEquatable<ZonedDateTime>, IComparable<ZonedDateTime>, IComparable, ISpanFormattable, IUtf8SpanFormattable, ISpanParsable<ZonedDateTime>, IUtf8SpanParsable<ZonedDateTime>
{
    private static readonly TemporalParseOptions DefaultParseOptions = new();

    private readonly Int128 _epochNanoseconds;
    private readonly TemporalTimeZone? _timeZone;
    private readonly TemporalCalendar? _calendar;

    /// <summary>Creates a zoned date and time from a number of nanoseconds since the Unix epoch.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside the range of <see cref="Instant"/>.</exception>
    public ZonedDateTime(Int128 epochNanoseconds, TemporalTimeZone timeZone, TemporalCalendar? calendar = null)
    {
        if (!IsValidEpochNanoseconds(epochNanoseconds))
            throw new ArgumentOutOfRangeException(nameof(epochNanoseconds), epochNanoseconds, "The value is outside the range of Instant");

        _epochNanoseconds = epochNanoseconds;
        _timeZone = timeZone;
        _calendar = TemporalHelpers.Normalize(calendar);
    }

    private ZonedDateTime(Int128 epochNanoseconds, TemporalTimeZone timeZone, TemporalCalendar? calendar, bool skipValidation)
    {
        _ = skipValidation;
        _epochNanoseconds = epochNanoseconds;
        _timeZone = timeZone;
        _calendar = TemporalHelpers.Normalize(calendar);
    }

    internal static ZonedDateTime FromEpochNanosecondsUnchecked(Int128 epochNanoseconds, TemporalTimeZone timeZone, TemporalCalendar? calendar) => new(epochNanoseconds, timeZone, calendar, skipValidation: true);

    internal Core.TemporalTimeZone CoreTimeZone => TimeZone.Value;

    internal string CalendarId => TemporalHelpers.CalendarId(_calendar);

    private IsoDateTime IsoDateTime => GetIsoDateTimeFor(CoreTimeZone, _epochNanoseconds);

    private CalendarDate CalendarDate => CalendarIsoToDate(CalendarId, IsoDateTime.Date);

    /// <summary>Gets the time zone.</summary>
    public TemporalTimeZone TimeZone => _timeZone ?? TemporalTimeZone.Utc;

    /// <summary>Gets the calendar.</summary>
    public TemporalCalendar Calendar => _calendar ?? TemporalCalendar.Iso8601;

    /// <summary>Gets the number of nanoseconds since the Unix epoch.</summary>
    public Int128 EpochNanoseconds => _epochNanoseconds;

    /// <summary>Gets the number of milliseconds since the Unix epoch, rounded toward negative infinity.</summary>
    public long EpochMilliseconds => (long)TemporalMath.FloorDivide(_epochNanoseconds, 1_000_000);

    /// <summary>Gets the offset from UTC of the time zone at this instant, in nanoseconds.</summary>
    public long OffsetNanoseconds => GetOffsetNanosecondsFor(CoreTimeZone, _epochNanoseconds);

    /// <summary>Gets the offset from UTC of the time zone at this instant (truncated to 100 nanoseconds).</summary>
    public TimeSpan Offset => TimeSpan.FromTicks(OffsetNanoseconds / 100);

    /// <summary>Gets the number of hours of the day in the time zone: usually 24, but 23 or 25 on the days of the changes of daylight saving time.</summary>
    public double HoursInDay
    {
        get
        {
            var timeZone = CoreTimeZone;
            var today = IsoDateTime.Date;
            var tomorrow = AddDaysToIsoDate(today, 1);
            var todayNs = GetStartOfDay(timeZone, today);
            var tomorrowNs = GetStartOfDay(timeZone, tomorrow);
            return TotalTimeDuration(tomorrowNs - todayNs, Core.TemporalUnit.Hour);
        }
    }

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

    /// <inheritdoc cref="PlainTime.Hour"/>
    public int Hour => IsoDateTime.Time.Hour;

    /// <inheritdoc cref="PlainTime.Minute"/>
    public int Minute => IsoDateTime.Time.Minute;

    /// <inheritdoc cref="PlainTime.Second"/>
    public int Second => IsoDateTime.Time.Second;

    /// <inheritdoc cref="PlainTime.Millisecond"/>
    public int Millisecond => IsoDateTime.Time.Millisecond;

    /// <inheritdoc cref="PlainTime.Microsecond"/>
    public int Microsecond => IsoDateTime.Time.Microsecond;

    /// <inheritdoc cref="PlainTime.Nanosecond"/>
    public int Nanosecond => IsoDateTime.Time.Nanosecond;

    /// <summary>Gets the instant at which the clocks of a time zone show a date and time.</summary>
    /// <param name="dateTime">The date and time.</param>
    /// <param name="timeZone">The time zone.</param>
    /// <param name="disambiguation">The instant to use when the time zone skips the time (a gap) or repeats it (a fold).</param>
    /// <exception cref="ArgumentException">The time is skipped or repeated, and <paramref name="disambiguation"/> is <see cref="TemporalDisambiguation.Reject"/>.</exception>
    public static ZonedDateTime From(PlainDateTime dateTime, TemporalTimeZone timeZone, TemporalDisambiguation disambiguation = TemporalDisambiguation.Compatible)
    {
        var epochNs = GetEpochNanosecondsFor(timeZone.Value, dateTime.IsoDateTime, TemporalHelpers.ToCore(disambiguation));
        return new ZonedDateTime(epochNs, timeZone, dateTime.Calendar, skipValidation: true);
    }

    /// <summary>Creates a zoned date and time from a <see cref="DateTimeOffset"/>, in the fixed-offset time zone of its offset.</summary>
    public static ZonedDateTime FromDateTimeOffset(DateTimeOffset value) => FromDateTimeOffset(value, TemporalTimeZone.FromOffset(value.Offset));

    /// <summary>Creates a zoned date and time from the instant of a <see cref="DateTimeOffset"/>, in a time zone.</summary>
    public static ZonedDateTime FromDateTimeOffset(DateTimeOffset value, TemporalTimeZone timeZone)
    {
        return new ZonedDateTime(Instant.FromDateTimeOffset(value).EpochNanoseconds, timeZone, calendar: null, skipValidation: true);
    }

    /// <summary>Gets the <see cref="DateTimeOffset"/> of the date and time, with the offset of the time zone, truncated to 100 nanoseconds.</summary>
    /// <exception cref="OverflowException">The date is outside the range of <see cref="DateTimeOffset"/>.</exception>
    /// <exception cref="InvalidOperationException">The offset has seconds (the local mean time of a zone, before 1900).</exception>
    public DateTimeOffset ToDateTimeOffset()
    {
        var offsetNanoseconds = OffsetNanoseconds;
        if (offsetNanoseconds % 60_000_000_000 != 0)
            throw new InvalidOperationException("The offset " + FormatUtcOffsetNanoseconds(offsetNanoseconds) + " has seconds, which DateTimeOffset does not support");

        return ToInstant().ToDateTimeOffset().ToOffset(TimeSpan.FromTicks(offsetNanoseconds / 100));
    }

    /// <summary>Gets a copy with some fields replaced, interpreted in the time zone.</summary>
    /// <param name="year">The year of the calendar.</param>
    /// <param name="month">The ordinal of the month in the year.</param>
    /// <param name="monthCode">The month code, which replaces the month.</param>
    /// <param name="day">The day of the month.</param>
    /// <param name="hour">The hour.</param>
    /// <param name="minute">The minute.</param>
    /// <param name="second">The second.</param>
    /// <param name="millisecond">The millisecond.</param>
    /// <param name="microsecond">The microsecond.</param>
    /// <param name="nanosecond">The nanosecond.</param>
    /// <param name="era">The era.</param>
    /// <param name="eraYear">The year in the era.</param>
    /// <param name="offset">The offset that selects the instant of a repeated time; by default, the current offset.</param>
    /// <param name="disambiguation">The instant to use when the time zone skips or repeats the time.</param>
    /// <param name="offsetOption">What to do when the offset is not valid for the new date and time.</param>
    /// <param name="overflow">What to do with the values out of range.</param>
    /// <exception cref="ArgumentException">No field is specified, a value is not valid, or the time is ambiguous and the options reject it.</exception>
    public ZonedDateTime With(int? year = null, int? month = null, string? monthCode = null, int? day = null, int? hour = null, int? minute = null, int? second = null, int? millisecond = null, int? microsecond = null, int? nanosecond = null, string? era = null, int? eraYear = null, TimeSpan? offset = null, TemporalDisambiguation disambiguation = TemporalDisambiguation.Compatible, TemporalOffsetOption offsetOption = TemporalOffsetOption.Prefer, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        if (year is null && month is null && monthCode is null && day is null && era is null && eraYear is null && offset is null && !TemporalFields.HasAny(hour, minute, second, millisecond, microsecond, nanosecond))
            throw new ArgumentException("At least one field must be specified", paramName: null);

        var timeZone = CoreTimeZone;
        var calendar = CalendarId;
        var isoDateTime = IsoDateTime;
        var fields = IsoDateToFields(calendar, isoDateTime.Date, CalendarFieldsType.Date);
        fields.SetTime(isoDateTime.Time);
        fields.OffsetString = FormatUtcOffsetNanoseconds(OffsetNanoseconds);
        var partial = TemporalFields.Create(calendar, CalendarFieldNames.YearMonthDay | CalendarFieldNames.Time | CalendarFieldNames.Offset, year, month, monthCode, day, era, eraYear, partial: true);
        TemporalFields.SetTime(partial, hour, minute, second, millisecond, microsecond, nanosecond);
        if (offset is { } offsetValue)
        {
            if (offsetValue <= TimeSpan.FromHours(-24) || offsetValue >= TimeSpan.FromHours(24))
                throw new ArgumentOutOfRangeException(nameof(offset), offsetValue, "The offset must be between -24 and +24 hours (excluded)");

            partial.OffsetString = FormatUtcOffsetNanoseconds(offsetValue.Ticks * 100);
        }

        fields = CalendarMergeFields(calendar, fields, partial);
        var coreDisambiguation = TemporalHelpers.ToCore(disambiguation);
        var coreOffsetOption = TemporalHelpers.ToCore(offsetOption);
        var dateTimeResult = InterpretTemporalDateTimeFields(calendar, fields, TemporalHelpers.ToCore(overflow));
        var newOffsetNanoseconds = ParseDateTimeUtcOffset(fields.OffsetString!);
        var epochNanoseconds = InterpretIsoDateTimeOffset(dateTimeResult.Date, dateTimeResult.Time, OffsetBehaviour.Option, newOffsetNanoseconds, timeZone, coreDisambiguation, coreOffsetOption, MatchBehaviour.MatchExactly);
        return new ZonedDateTime(epochNanoseconds, TimeZone, _calendar, skipValidation: true);
    }

    /// <summary>Gets a copy with the time replaced, or the start of the day when <paramref name="time"/> is <see langword="null"/>.</summary>
    public ZonedDateTime WithPlainTime(PlainTime? time = null)
    {
        var timeZone = CoreTimeZone;
        var isoDate = IsoDateTime.Date;
        var epochNs = time is { } plainTime
            ? GetEpochNanosecondsFor(timeZone, new IsoDateTime(isoDate, plainTime.TimeRecord), Core.TemporalDisambiguation.Compatible)
            : GetStartOfDay(timeZone, isoDate);
        return new ZonedDateTime(epochNs, TimeZone, _calendar, skipValidation: true);
    }

    /// <summary>Gets the same instant in another time zone.</summary>
    public ZonedDateTime WithTimeZone(TemporalTimeZone timeZone)
    {
        return new ZonedDateTime(_epochNanoseconds, timeZone, _calendar, skipValidation: true);
    }

    /// <summary>Gets the same instant in another calendar.</summary>
    public ZonedDateTime WithCalendar(TemporalCalendar calendar)
    {
        return new ZonedDateTime(_epochNanoseconds, TimeZone, calendar, skipValidation: true);
    }

    /// <summary>
    /// Adds a duration: the years, months, weeks and days in the calendar, keeping the wall-clock time, then the hours and
    /// smaller units as exact time. Adding a day across a change to daylight saving time adds 23 or 25 hours.
    /// </summary>
    public ZonedDateTime Add(Duration duration, TemporalOverflow overflow = TemporalOverflow.Constrain) => AddDuration(duration, negate: false, overflow);

    private ZonedDateTime AddDuration(Duration duration, bool negate, TemporalOverflow overflow)
    {
        var epochNanoseconds = AddZonedDateTime(_epochNanoseconds, CoreTimeZone, CalendarId, duration.ToInternal(negate), TemporalHelpers.ToCore(overflow));
        return new ZonedDateTime(epochNanoseconds, TimeZone, _calendar, skipValidation: true);
    }

    /// <summary>Subtracts a duration (<see cref="Add"/> of the negated duration).</summary>
    public ZonedDateTime Subtract(Duration duration, TemporalOverflow overflow = TemporalOverflow.Constrain) => AddDuration(duration, negate: true, overflow);

    /// <summary>
    /// Gets the duration from this date and time to <paramref name="other"/>. By default, the largest unit is the hour.
    /// With a date unit as the largest unit, the time zones must be equal.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The calendars are different, or the largest unit is a date unit and the time zones are different.</exception>
    public Duration Until(ZonedDateTime other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Until, other, options);

    /// <summary>Gets the duration from <paramref name="other"/> to this date and time. By default, the largest unit is the hour.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The calendars are different, or the largest unit is a date unit and the time zones are different.</exception>
    public Duration Since(ZonedDateTime other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Since, other, options);

    private Duration Difference(DifferenceOperation operation, ZonedDateTime other, TemporalDifferenceOptions? options)
    {
        var calendar = CalendarId;
        if (!CalendarEquals(calendar, other.CalendarId))
            throw new ArgumentOutOfRangeException(nameof(other), other, "The calendars are different");

        var settings = TemporalHelpers.GetDifferenceSettings(operation, options, TemporalUnitGroup.DateTime, disallowWeekAndDay: false, Core.TemporalUnit.Nanosecond, Core.TemporalUnit.Hour);
        var negate = operation == DifferenceOperation.Since;
        Duration result;
        if (!IsDateUnit(settings.LargestUnit))
        {
            var internalDuration = DifferenceInstant(_epochNanoseconds, other._epochNanoseconds, settings.RoundingIncrement, settings.SmallestUnit, settings.RoundingMode);
            result = Duration.FromInternal(internalDuration, settings.LargestUnit, negate);
        }
        else
        {
            if (!TimeZoneEquals(CoreTimeZone, other.CoreTimeZone))
                throw new ArgumentOutOfRangeException(nameof(other), other, "The time zones are different: use a time unit as the largest unit");

            if (_epochNanoseconds == other._epochNanoseconds)
                return Duration.Zero;

            var internalDuration = DifferenceZonedDateTimeWithRounding(_epochNanoseconds, other._epochNanoseconds, CoreTimeZone, calendar, settings.LargestUnit, settings.RoundingIncrement, settings.SmallestUnit, settings.RoundingMode);
            result = Duration.FromInternal(internalDuration, Core.TemporalUnit.Hour, negate);
        }

        return result;
    }

    /// <summary>Rounds the wall-clock time to a unit (<see cref="TemporalUnit.Day"/> to <see cref="TemporalUnit.Nanosecond"/>), with <see cref="TemporalRoundingMode.HalfExpand"/>.</summary>
    public ZonedDateTime Round(TemporalUnit smallestUnit) => Round(new TemporalRoundingOptions { SmallestUnit = smallestUnit });

    /// <summary>Rounds the wall-clock time to a multiple of a unit. Rounding to the day uses the real length of the day in the time zone.</summary>
    public ZonedDateTime Round(TemporalRoundingOptions options)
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

        var thisNs = _epochNanoseconds;
        var timeZone = CoreTimeZone;
        var isoDateTime = GetIsoDateTimeFor(timeZone, thisNs);
        Int128 epochNanoseconds;
        if (smallestUnit == Core.TemporalUnit.Day)
        {
            var dateStart = isoDateTime.Date;
            var dateEnd = AddDaysToIsoDate(dateStart, 1);
            var startNs = GetStartOfDay(timeZone, dateStart);
            var endNs = GetStartOfDay(timeZone, dateEnd);

            // When a transition after midnight falls back before midnight, an instant in the second piece of the first day is
            // after the start of the next day, and is rounded as its last instant (https://github.com/tc39/proposal-temporal/issues/3312)
            if (thisNs >= endNs)
            {
                thisNs = endNs - 1;
            }

            var dayLengthNs = endNs - startNs;
            var dayProgressNs = thisNs - startNs;
            var roundedDayNs = TemporalMath.RoundNumberToIncrement(dayProgressNs, dayLengthNs, roundingMode);
            epochNanoseconds = roundedDayNs + startNs;
        }
        else
        {
            var roundResult = RoundIsoDateTime(isoDateTime, roundingIncrement, smallestUnit, roundingMode);
            var offsetNanoseconds = GetOffsetNanosecondsFor(timeZone, thisNs);
            epochNanoseconds = InterpretIsoDateTimeOffset(roundResult.Date, roundResult.Time, OffsetBehaviour.Option, offsetNanoseconds, timeZone, Core.TemporalDisambiguation.Compatible, Core.TemporalOffsetOption.Prefer, MatchBehaviour.MatchExactly);
        }

        return new ZonedDateTime(epochNanoseconds, TimeZone, _calendar, skipValidation: true);
    }

    /// <summary>Gets the first instant of the day in the time zone (usually midnight, but some time zones skip midnight).</summary>
    public ZonedDateTime StartOfDay() => new(GetStartOfDay(CoreTimeZone, IsoDateTime.Date), TimeZone, _calendar, skipValidation: true);

    /// <summary>Gets the next or the previous instant at which the offset or the name of the time zone changes, or <see langword="null"/> when there is none (always for an offset time zone).</summary>
    public ZonedDateTime? GetTimeZoneTransition(TemporalTransitionDirection direction)
    {
        if (direction is not (TemporalTransitionDirection.Next or TemporalTransitionDirection.Previous))
            throw new ArgumentOutOfRangeException(nameof(direction), direction, "The direction is not valid");

        if (CoreTimeZone.Zone is not { } zone)
            return null;

        var transition = direction == TemporalTransitionDirection.Next ? GetNamedTimeZoneNextTransition(zone, _epochNanoseconds) : GetNamedTimeZonePreviousTransition(zone, _epochNanoseconds);
        if (transition is not { } value)
            return null;

        return new ZonedDateTime(value, TimeZone, _calendar, skipValidation: true);
    }

    /// <summary>Gets the instant.</summary>
    public Instant ToInstant() => Instant.FromEpochNanosecondsUnchecked(_epochNanoseconds);

    /// <summary>Gets the date shown by the clocks of the time zone.</summary>
    public PlainDate ToPlainDate() => PlainDate.FromIsoDate(IsoDateTime.Date, _calendar);

    /// <summary>Gets the time shown by the clocks of the time zone.</summary>
    public PlainTime ToPlainTime() => PlainTime.FromTimeRecord(IsoDateTime.Time);

    /// <summary>Gets the date and time shown by the clocks of the time zone.</summary>
    public PlainDateTime ToPlainDateTime() => PlainDateTime.FromIsoDateTime(IsoDateTime, _calendar);

    /// <summary>Compares the instants of two values, ignoring their time zones and calendars.</summary>
    public static int Compare(ZonedDateTime left, ZonedDateTime right) => left._epochNanoseconds.CompareTo(right._epochNanoseconds);

    /// <summary>Determines whether two values are the same instant in the same time zone and calendar.</summary>
    public bool Equals(ZonedDateTime other) => _epochNanoseconds == other._epochNanoseconds && TimeZone.Equals(other.TimeZone) && CalendarEquals(CalendarId, other.CalendarId);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_epochNanoseconds, TimeZone, CalendarId);

    /// <summary>Gets the RFC 9557 string (<c>2026-01-03T13:05:00+01:00[Europe/Paris]</c>, with the calendar when it is not ISO 8601).</summary>
    public override string ToString() => ToString(options: null);

    /// <summary>Gets the RFC 9557 string, with the precision, the offset and the annotations of the options.</summary>
    public string ToString(TemporalFormatOptions? options)
    {
        if (options?.SmallestUnit is TemporalUnit.Hour)
            throw new ArgumentOutOfRangeException(nameof(options), options.SmallestUnit, "The smallest unit cannot be Hour");

        var showCalendar = TemporalHelpers.GetShowCalendar(options);
        var showOffset = options is null || TemporalHelpers.ToShowOffset(options.Offset, nameof(options) + "." + nameof(options.Offset));
        var showTimeZone = options is null ? ShowTimeZoneOption.Auto : TemporalHelpers.ToCore(options.TimeZoneName, nameof(options) + "." + nameof(options.TimeZoneName));
        var precision = TemporalHelpers.GetSecondsPrecision(options, allowMinute: true, out var roundingMode);
        return TemporalZonedDateTimeToString(_epochNanoseconds, CoreTimeZone, CalendarId, precision.Precision, showCalendar, showTimeZone, showOffset, precision.Increment, precision.Unit, roundingMode);
    }

    /// <summary>Parses an RFC 9557 date and time with a time zone annotation, with the behaviors of the options when the offset does not match the time zone, or the time is skipped or repeated.</summary>
    /// <exception cref="FormatException">The string is not a valid zoned date and time.</exception>
    public static ZonedDateTime Parse(string s, TemporalParseOptions options)
    {
        return TemporalHelpers.Parse(s, value => ParseCore(value, options), nameof(ZonedDateTime));
    }

    /// <summary>Parses an RFC 9557 date and time with a time zone annotation, with the behaviors of the options.</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, TemporalParseOptions options, out ZonedDateTime result)
    {
        return TemporalHelpers.TryParse(s, value => ParseCore(value, options), out result);
    }

    private static ZonedDateTime ParseCore(string s) => ParseCore(s, DefaultParseOptions);

    private static ZonedDateTime ParseCore(string s, TemporalParseOptions options)
    {
        var disambiguation = TemporalHelpers.ToCore(options.Disambiguation, nameof(options) + "." + nameof(options.Disambiguation));
        var offsetOption = TemporalHelpers.ToCore(options.Offset, nameof(options) + "." + nameof(options.Offset));
        var result = TemporalParser.ParseIsoDateTime(s, [TemporalParseGoal.ZonedDateTime]);
        var timeZoneParse = ParseTemporalTimeZoneString(result.TimeZone.TimeZoneAnnotation!);
        var coreTimeZone = timeZoneParse.IsOffset ? Core.TemporalTimeZone.FromOffset(timeZoneParse.OffsetMinutes) : GetAvailableNamedTimeZone(timeZoneParse.Name!);
        var offsetString = result.TimeZone.OffsetString;
        var calendar = TemporalHelpers.GetParsedCalendar(result.Calendar);
        var matchBehaviour = MatchBehaviour.MatchMinutes;
        if (offsetString is not null && result.OffsetHasSubMinutePrecision)
        {
            matchBehaviour = MatchBehaviour.MatchExactly;
        }

        OffsetBehaviour offsetBehaviour;
        if (result.TimeZone.Z)
        {
            offsetBehaviour = OffsetBehaviour.Exact;
        }
        else if (offsetString is null)
        {
            offsetBehaviour = OffsetBehaviour.Wall;
        }
        else
        {
            offsetBehaviour = OffsetBehaviour.Option;
        }

        var offsetNanoseconds = offsetBehaviour == OffsetBehaviour.Option ? ParseDateTimeUtcOffset(offsetString!) : 0;
        var isoDate = new IsoDate(result.Year!.Value, result.Month, result.Day);
        var epochNanoseconds = InterpretIsoDateTimeOffset(isoDate, result.HasTime ? result.Time : null, offsetBehaviour, offsetNanoseconds, coreTimeZone, disambiguation, offsetOption, matchBehaviour);
        return new ZonedDateTime(epochNanoseconds, TemporalTimeZone.FromCore(coreTimeZone), calendar, skipValidation: true);
    }

    /// <summary>Adds a duration (<see cref="Add"/>).</summary>
    public static ZonedDateTime operator +(ZonedDateTime dateTime, Duration duration) => dateTime.Add(duration);

    /// <summary>Subtracts a duration (<see cref="Subtract"/>).</summary>
    public static ZonedDateTime operator -(ZonedDateTime dateTime, Duration duration) => dateTime.Subtract(duration);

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

    /// <summary>Parses an RFC 9557 date and time with a time zone annotation (<c>2026-01-03T13:05+01:00[Europe/Paris]</c>). The offset must match the time zone.</summary>
    /// <exception cref="FormatException">The string is not a valid zoned date and time.</exception>
    public static ZonedDateTime Parse(string s) => TemporalHelpers.Parse(s, ParseCore, nameof(ZonedDateTime));

    /// <summary>Parses an RFC 9557 date and time with a time zone annotation (<c>2026-01-03T13:05+01:00[Europe/Paris]</c>). The offset must match the time zone.</summary>
    /// <exception cref="FormatException">The string is not a valid zoned date and time.</exception>
    public static ZonedDateTime Parse(ReadOnlySpan<char> s) => Parse(s.ToString());

    /// <summary>Parses an RFC 9557 date and time with a time zone annotation (<c>2026-01-03T13:05+01:00[Europe/Paris]</c>). The offset must match the time zone.</summary>
    /// <exception cref="FormatException">The string is not valid UTF-8 or not a valid zoned date and time.</exception>
    public static ZonedDateTime Parse(ReadOnlySpan<byte> utf8Text) => Parse(TemporalHelpers.ToUtf16(utf8Text) ?? throw new FormatException("The text is not valid UTF-8"));

    /// <summary>Parses an RFC 9557 date and time with a time zone annotation (<c>2026-01-03T13:05+01:00[Europe/Paris]</c>). The offset must match the time zone.</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out ZonedDateTime result) => TemporalHelpers.TryParse(s, ParseCore, out result);

    /// <summary>Parses an RFC 9557 date and time with a time zone annotation (<c>2026-01-03T13:05+01:00[Europe/Paris]</c>). The offset must match the time zone.</summary>
    public static bool TryParse(ReadOnlySpan<char> s, out ZonedDateTime result) => TryParse(s.ToString(), out result);

    /// <summary>Parses an RFC 9557 date and time with a time zone annotation (<c>2026-01-03T13:05+01:00[Europe/Paris]</c>). The offset must match the time zone.</summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out ZonedDateTime result) => TryParse(TemporalHelpers.ToUtf16(utf8Text), out result);

    /// <inheritdoc />
    static ZonedDateTime IParsable<ZonedDateTime>.Parse(string s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool IParsable<ZonedDateTime>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out ZonedDateTime result) => TryParse(s, out result);

    /// <inheritdoc />
    static ZonedDateTime ISpanParsable<ZonedDateTime>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool ISpanParsable<ZonedDateTime>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out ZonedDateTime result) => TryParse(s, out result);

    /// <inheritdoc />
    static ZonedDateTime IUtf8SpanParsable<ZonedDateTime>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Parse(utf8Text);

    /// <inheritdoc />
    static bool IUtf8SpanParsable<ZonedDateTime>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out ZonedDateTime result) => TryParse(utf8Text, out result);

    /// <inheritdoc />
    public int CompareTo(ZonedDateTime other) => Compare(this, other);

    /// <inheritdoc />
    public int CompareTo(object? obj)
    {
        return obj switch
        {
            null => 1,
            ZonedDateTime other => CompareTo(other),
            _ => throw new ArgumentException("The object is not a ZonedDateTime", nameof(obj)),
        };
    }

    /// <summary>Determines whether a value is before another (exact time order, ignoring the time zone and the calendar).</summary>
    public static bool operator <(ZonedDateTime left, ZonedDateTime right) => Compare(left, right) < 0;

    /// <summary>Determines whether a value is before or equal to another (exact time order, ignoring the time zone and the calendar).</summary>
    public static bool operator <=(ZonedDateTime left, ZonedDateTime right) => Compare(left, right) <= 0;

    /// <summary>Determines whether a value is after another (exact time order, ignoring the time zone and the calendar).</summary>
    public static bool operator >(ZonedDateTime left, ZonedDateTime right) => Compare(left, right) > 0;

    /// <summary>Determines whether a value is after or equal to another (exact time order, ignoring the time zone and the calendar).</summary>
    public static bool operator >=(ZonedDateTime left, ZonedDateTime right) => Compare(left, right) >= 0;

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is ZonedDateTime other && Equals(other);

    /// <summary>Determines whether two values are equal.</summary>
    public static bool operator ==(ZonedDateTime left, ZonedDateTime right) => left.Equals(right);

    /// <summary>Determines whether two values are different.</summary>
    public static bool operator !=(ZonedDateTime left, ZonedDateTime right) => !left.Equals(right);
}
