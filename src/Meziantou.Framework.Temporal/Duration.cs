using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;
using Meziantou.Framework.Temporal.Core;
using static Meziantou.Framework.Temporal.Core.TemporalOperations;

namespace Meziantou.Framework.Temporal;

/// <summary>
/// A length of time in years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds and nanoseconds
/// (<c>Temporal.Duration</c>). The fields are not balanced: 90 minutes stays 90 minutes. All the fields have the same
/// sign. The string representation is an ISO 8601 duration (<c>P1Y2M3DT4H5M6.789S</c>).
/// </summary>
/// <remarks>
/// The fields are <see cref="long"/> values, where JavaScript uses numbers: an operation whose result has a field larger
/// than <see cref="long.MaxValue"/> throws an <see cref="OverflowException"/>.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
[JsonConverter(typeof(TemporalJsonConverter<Duration>))]
public readonly struct Duration : IEquatable<Duration>, ISpanFormattable, IUtf8SpanFormattable, ISpanParsable<Duration>, IUtf8SpanParsable<Duration>
{
    private const long TwoPow32 = 4_294_967_296;

    /// <summary>Creates a duration. All the values must have the same sign.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The values have different signs, or the duration is too large: years, months and weeks must be less than 2<sup>32</sup>, and the total of the other fields less than 2<sup>53</sup> seconds.</exception>
    public Duration(long years = 0, long months = 0, long weeks = 0, long days = 0, long hours = 0, long minutes = 0, long seconds = 0, long milliseconds = 0, long microseconds = 0, long nanoseconds = 0)
    {
        if (!IsValid(years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds))
            throw new ArgumentOutOfRangeException(paramName: null, "The duration is not valid: the fields must have the same sign, and the duration must not be too large");

        Years = years;
        Months = months;
        Weeks = weeks;
        Days = days;
        Hours = hours;
        Minutes = minutes;
        Seconds = seconds;
        Milliseconds = milliseconds;
        Microseconds = microseconds;
        Nanoseconds = nanoseconds;
    }

    /// <summary>Gets the duration of zero length.</summary>
    public static Duration Zero => default;

    /// <summary>Gets the number of years.</summary>
    public long Years { get; }

    /// <summary>Gets the number of months.</summary>
    public long Months { get; }

    /// <summary>Gets the number of weeks.</summary>
    public long Weeks { get; }

    /// <summary>Gets the number of days.</summary>
    public long Days { get; }

    /// <summary>Gets the number of hours.</summary>
    public long Hours { get; }

    /// <summary>Gets the number of minutes.</summary>
    public long Minutes { get; }

    /// <summary>Gets the number of seconds.</summary>
    public long Seconds { get; }

    /// <summary>Gets the number of milliseconds.</summary>
    public long Milliseconds { get; }

    /// <summary>Gets the number of microseconds.</summary>
    public long Microseconds { get; }

    /// <summary>Gets the number of nanoseconds.</summary>
    public long Nanoseconds { get; }

    /// <summary>Gets the sign of the duration: -1, 0 or 1.</summary>
    public int Sign
    {
        get
        {
            ReadOnlySpan<long> values = [Years, Months, Weeks, Days, Hours, Minutes, Seconds, Milliseconds, Microseconds, Nanoseconds];
            foreach (var value in values)
            {
                if (value != 0)
                    return Math.Sign(value);
            }

            return 0;
        }
    }

    /// <summary>Gets whether all the fields are zero (<c>blank</c> in JavaScript).</summary>
    public bool IsZero => Sign == 0;

    /// <summary>DefaultTemporalLargestUnit(duration)</summary>
    internal Core.TemporalUnit DefaultLargestUnit
    {
        get
        {
            if (Years != 0)
                return Core.TemporalUnit.Year;

            if (Months != 0)
                return Core.TemporalUnit.Month;

            if (Weeks != 0)
                return Core.TemporalUnit.Week;

            if (Days != 0)
                return Core.TemporalUnit.Day;

            if (Hours != 0)
                return Core.TemporalUnit.Hour;

            if (Minutes != 0)
                return Core.TemporalUnit.Minute;

            if (Seconds != 0)
                return Core.TemporalUnit.Second;

            if (Milliseconds != 0)
                return Core.TemporalUnit.Millisecond;

            if (Microseconds != 0)
                return Core.TemporalUnit.Microsecond;

            return Core.TemporalUnit.Nanosecond;
        }
    }

    /// <summary>Creates a duration of hours, minutes, seconds, milliseconds, microseconds and nanoseconds from a <see cref="TimeSpan"/>. The days of the time span become hours: a day is not always 24 hours long.</summary>
    public static Duration FromTimeSpan(TimeSpan value) => FromInternal(new InternalDuration(default, (Int128)value.Ticks * 100), Core.TemporalUnit.Hour);

    /// <summary>Gets the <see cref="TimeSpan"/> of the duration, truncated to 100 nanoseconds. A day is 24 hours.</summary>
    /// <exception cref="InvalidOperationException">The duration has years, months or weeks.</exception>
    /// <exception cref="OverflowException">The duration is outside the range of <see cref="TimeSpan"/>.</exception>
    public TimeSpan ToTimeSpan()
    {
        if (Years != 0 || Months != 0 || Weeks != 0)
            throw new InvalidOperationException("A duration with years, months or weeks has no fixed length");

        var ticks = ToInternalWith24HourDays().Time / 100;
        return TimeSpan.FromTicks(checked((long)ticks));
    }

    /// <summary>Gets a copy of the duration with some fields replaced.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The result is not a valid duration.</exception>
    public Duration With(long? years = null, long? months = null, long? weeks = null, long? days = null, long? hours = null, long? minutes = null, long? seconds = null, long? milliseconds = null, long? microseconds = null, long? nanoseconds = null)
    {
        return new Duration(years ?? Years, months ?? Months, weeks ?? Weeks, days ?? Days, hours ?? Hours, minutes ?? Minutes, seconds ?? Seconds, milliseconds ?? Milliseconds, microseconds ?? Microseconds, nanoseconds ?? Nanoseconds);
    }

    /// <summary>Gets the duration with the opposite sign.</summary>
    /// <exception cref="OverflowException">A field is <see cref="long.MinValue"/>.</exception>
    public Duration Negate()
    {
        return CreateUnchecked(checked(-Years), checked(-Months), checked(-Weeks), checked(-Days), checked(-Hours), checked(-Minutes), checked(-Seconds), checked(-Milliseconds), checked(-Microseconds), checked(-Nanoseconds));
    }

    /// <summary>Gets the absolute value of the duration.</summary>
    /// <exception cref="OverflowException">A field is <see cref="long.MinValue"/>.</exception>
    public Duration Abs() => Sign < 0 ? Negate() : this;

    /// <summary>Adds two durations. Days are 24 hours; the durations must not have years, months or weeks.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A duration has years, months or weeks, or the result is too large.</exception>
    public Duration Add(Duration other) => AddDurations(other);

    /// <summary>Subtracts a duration. Days are 24 hours; the durations must not have years, months or weeks.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A duration has years, months or weeks, or the result is too large.</exception>
    public Duration Subtract(Duration other) => AddDurations(other, negate: true);

    private Duration AddDurations(Duration other, bool negate = false)
    {
        var largestUnit = LargerOfTwoTemporalUnits(DefaultLargestUnit, other.DefaultLargestUnit);
        if (IsCalendarUnit(largestUnit))
            throw new ArgumentOutOfRangeException(nameof(other), other, "Durations with years, months or weeks cannot be added: use the Add method of a date");

        var timeResult = AddTimeDuration(ToInternalWith24HourDays().Time, other.ToInternalWith24HourDays(negate).Time);
        return FromInternal(new InternalDuration(default, timeResult), largestUnit);
    }

    /// <summary>Rounds the duration to a unit, with <see cref="TemporalRoundingMode.HalfExpand"/>. Durations with years, months or weeks, and rounding to these units, need <see cref="DurationRoundingOptions.RelativeTo"/>.</summary>
    public Duration Round(TemporalUnit smallestUnit) => Round(new DurationRoundingOptions { SmallestUnit = smallestUnit });

    /// <summary>Rounds the duration, and balances it up to the largest unit of the options.</summary>
    /// <exception cref="ArgumentException">The options are not valid, or the duration needs a <see cref="DurationRoundingOptions.RelativeTo"/>.</exception>
    public Duration Round(DurationRoundingOptions options)
    {
        var largestUnit = options.LargestUnit is { } largest ? TemporalHelpers.ToCore(largest, nameof(options) + "." + nameof(options.LargestUnit)) : Core.TemporalUnit.Unset;
        var roundingIncrement = TemporalHelpers.ValidateRoundingIncrement(options.RoundingIncrement, nameof(options) + "." + nameof(options.RoundingIncrement));
        var roundingMode = TemporalHelpers.ToCore(options.RoundingMode, nameof(options) + "." + nameof(options.RoundingMode));
        var smallestUnit = options.SmallestUnit is { } smallest ? TemporalHelpers.ToCore(smallest, nameof(options) + "." + nameof(options.SmallestUnit)) : Core.TemporalUnit.Unset;
        var smallestUnitPresent = true;
        var largestUnitPresent = true;
        if (smallestUnit == Core.TemporalUnit.Unset)
        {
            smallestUnitPresent = false;
            smallestUnit = Core.TemporalUnit.Nanosecond;
        }

        var existingLargestUnit = DefaultLargestUnit;
        var defaultLargestUnit = LargerOfTwoTemporalUnits(existingLargestUnit, smallestUnit);
        if (largestUnit == Core.TemporalUnit.Unset)
        {
            largestUnitPresent = false;
            largestUnit = defaultLargestUnit;
        }

        if (!smallestUnitPresent && !largestUnitPresent)
            throw new ArgumentException("One of SmallestUnit or LargestUnit is required", nameof(options));

        if (LargerOfTwoTemporalUnits(largestUnit, smallestUnit) != largestUnit)
            throw new ArgumentOutOfRangeException(nameof(options), "The largest unit is smaller than the smallest unit");

        var maximum = MaximumTemporalDurationRoundingIncrement(smallestUnit);
        if (maximum != 0)
        {
            ValidateTemporalRoundingIncrement(roundingIncrement, maximum, inclusive: false);
        }

        if (roundingIncrement > 1 && largestUnit != smallestUnit && IsDateUnit(smallestUnit))
            throw new ArgumentOutOfRangeException(nameof(options), "A rounding increment greater than 1 for a date unit requires LargestUnit to be the same as SmallestUnit");

        InternalDuration internalDuration;
        var relativeTo = options.RelativeTo;
        if (relativeTo.ZonedDateTime is { } zonedRelativeTo)
        {
            internalDuration = ToInternal();
            var timeZone = zonedRelativeTo.CoreTimeZone;
            var calendar = zonedRelativeTo.CalendarId;
            var relativeEpochNs = zonedRelativeTo.EpochNanoseconds;
            var targetEpochNs = AddZonedDateTime(relativeEpochNs, timeZone, calendar, internalDuration, Core.TemporalOverflow.Constrain);
            internalDuration = DifferenceZonedDateTimeWithRounding(relativeEpochNs, targetEpochNs, timeZone, calendar, largestUnit, roundingIncrement, smallestUnit, roundingMode);
            if (IsDateUnit(largestUnit))
            {
                largestUnit = Core.TemporalUnit.Hour;
            }

            return FromInternal(internalDuration, largestUnit);
        }

        if (relativeTo.PlainDate is { } plainRelativeTo)
        {
            internalDuration = ToInternalWith24HourDays();
            var targetTime = AddTime(TimeRecord.Midnight, internalDuration.Time);
            var calendar = plainRelativeTo.CalendarId;
            var dateDuration = AdjustDateDurationRecord(internalDuration.Date, targetTime.Days);
            var targetDate = CalendarDateAdd(calendar, plainRelativeTo.IsoDate, dateDuration, Core.TemporalOverflow.Constrain);
            var isoDateTime = new IsoDateTime(plainRelativeTo.IsoDate, TimeRecord.Midnight);
            var targetDateTime = new IsoDateTime(targetDate, targetTime.WithoutDays());
            internalDuration = DifferencePlainDateTimeWithRounding(isoDateTime, targetDateTime, calendar, largestUnit, roundingIncrement, smallestUnit, roundingMode);
            return FromInternal(internalDuration, largestUnit);
        }

        if (IsCalendarUnit(existingLargestUnit) || IsCalendarUnit(largestUnit))
            throw new ArgumentException("A RelativeTo date is required to round durations with years, months or weeks", nameof(options));

        internalDuration = ToInternalWith24HourDays();
        if (smallestUnit == Core.TemporalUnit.Day)
        {
            var roundedNs = TemporalMath.RoundNumberToIncrement(internalDuration.Time, (Int128)roundingIncrement * TemporalMath.NsPerDay, roundingMode);
            var days = (long)(roundedNs / TemporalMath.NsPerDay);
            internalDuration = new InternalDuration(CreateDateDurationRecord(0, 0, 0, days), 0);
        }
        else
        {
            var timeDuration = RoundTimeDuration(internalDuration.Time, roundingIncrement, smallestUnit, roundingMode);
            internalDuration = new InternalDuration(default, timeDuration);
        }

        return FromInternal(internalDuration, largestUnit);
    }

    /// <summary>Gets the length of the duration in a unit, as a fraction. Durations with years, months or weeks, and totals in these units, need <paramref name="relativeTo"/>.</summary>
    /// <exception cref="ArgumentException">The duration needs a <paramref name="relativeTo"/>.</exception>
    public double Total(TemporalUnit unit, DurationRelativeTo relativeTo = default)
    {
        var coreUnit = TemporalHelpers.ToCore(unit);
        if (relativeTo.ZonedDateTime is { } zonedRelativeTo)
        {
            var internalDuration = ToInternal();
            var timeZone = zonedRelativeTo.CoreTimeZone;
            var calendar = zonedRelativeTo.CalendarId;
            var relativeEpochNs = zonedRelativeTo.EpochNanoseconds;
            var targetEpochNs = AddZonedDateTime(relativeEpochNs, timeZone, calendar, internalDuration, Core.TemporalOverflow.Constrain);
            return DifferenceZonedDateTimeWithTotal(relativeEpochNs, targetEpochNs, timeZone, calendar, coreUnit);
        }

        if (relativeTo.PlainDate is { } plainRelativeTo)
        {
            var internalDuration = ToInternalWith24HourDays();
            var targetTime = AddTime(TimeRecord.Midnight, internalDuration.Time);
            var calendar = plainRelativeTo.CalendarId;
            var dateDuration = AdjustDateDurationRecord(internalDuration.Date, targetTime.Days);
            var targetDate = CalendarDateAdd(calendar, plainRelativeTo.IsoDate, dateDuration, Core.TemporalOverflow.Constrain);
            var isoDateTime = new IsoDateTime(plainRelativeTo.IsoDate, TimeRecord.Midnight);
            var targetDateTime = new IsoDateTime(targetDate, targetTime.WithoutDays());
            return DifferencePlainDateTimeWithTotal(isoDateTime, targetDateTime, calendar, coreUnit);
        }

        if (IsCalendarUnit(DefaultLargestUnit) || IsCalendarUnit(coreUnit))
            throw new ArgumentException("A relativeTo date is required to total durations with years, months or weeks", nameof(relativeTo));

        return TotalTimeDuration(ToInternalWith24HourDays().Time, coreUnit);
    }

    /// <summary>Compares the lengths of two durations. Durations with years, months, weeks or days need <paramref name="relativeTo"/>; without it, a day is 24 hours.</summary>
    /// <exception cref="ArgumentException">A duration has years, months or weeks, and <paramref name="relativeTo"/> is not set.</exception>
    public static int Compare(Duration left, Duration right, DurationRelativeTo relativeTo = default)
    {
        if (left.Equals(right))
            return 0;

        var largestUnit1 = left.DefaultLargestUnit;
        var largestUnit2 = right.DefaultLargestUnit;
        var duration1 = left.ToInternal();
        var duration2 = right.ToInternal();
        if (relativeTo.ZonedDateTime is { } zonedRelativeTo && (IsDateUnit(largestUnit1) || IsDateUnit(largestUnit2)))
        {
            var timeZone = zonedRelativeTo.CoreTimeZone;
            var calendar = zonedRelativeTo.CalendarId;
            var after1 = AddZonedDateTime(zonedRelativeTo.EpochNanoseconds, timeZone, calendar, duration1, Core.TemporalOverflow.Constrain);
            var after2 = AddZonedDateTime(zonedRelativeTo.EpochNanoseconds, timeZone, calendar, duration2, Core.TemporalOverflow.Constrain);
            return after1.CompareTo(after2);
        }

        long days1;
        long days2;
        if (IsCalendarUnit(largestUnit1) || IsCalendarUnit(largestUnit2))
        {
            if (relativeTo.PlainDate is not { } plainRelativeTo)
                throw new ArgumentException("A relativeTo date is required to compare durations with years, months or weeks", nameof(relativeTo));

            days1 = DateDurationDays(duration1.Date, plainRelativeTo.IsoDate, plainRelativeTo.CalendarId);
            days2 = DateDurationDays(duration2.Date, plainRelativeTo.IsoDate, plainRelativeTo.CalendarId);
        }
        else
        {
            days1 = left.Days;
            days2 = right.Days;
        }

        var timeDuration1 = Add24HourDaysToTimeDuration(duration1.Time, days1);
        var timeDuration2 = Add24HourDaysToTimeDuration(duration2.Time, days2);
        return timeDuration1.CompareTo(timeDuration2);
    }

    /// <inheritdoc />
    public bool Equals(Duration other)
    {
        return Years == other.Years && Months == other.Months && Weeks == other.Weeks && Days == other.Days && Hours == other.Hours && Minutes == other.Minutes
            && Seconds == other.Seconds && Milliseconds == other.Milliseconds && Microseconds == other.Microseconds && Nanoseconds == other.Nanoseconds;
    }

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is Duration other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Years);
        hash.Add(Months);
        hash.Add(Weeks);
        hash.Add(Days);
        hash.Add(Hours);
        hash.Add(Minutes);
        hash.Add(Seconds);
        hash.Add(Milliseconds);
        hash.Add(Microseconds);
        hash.Add(Nanoseconds);
        return hash.ToHashCode();
    }

    /// <summary>Gets the ISO 8601 string of the duration (<c>P1Y2M3DT4H5M6.789S</c>, <c>PT0S</c> for zero).</summary>
    public override string ToString() => FormatCore(this, PrecisionAuto);

    /// <summary>Gets the ISO 8601 string of the duration, with the precision of the seconds of the options.</summary>
    public string ToString(TemporalFormatOptions? options)
    {
        if (options?.SmallestUnit is TemporalUnit.Hour or TemporalUnit.Minute)
            throw new ArgumentOutOfRangeException(nameof(options), options.SmallestUnit, "The smallest unit cannot be Hour or Minute");

        var precision = TemporalHelpers.GetSecondsPrecision(options, allowMinute: false, out var roundingMode);
        if (precision.Unit == Core.TemporalUnit.Nanosecond && precision.Increment == 1)
            return FormatCore(this, precision.Precision);

        var largestUnit = DefaultLargestUnit;
        var internalDuration = ToInternal();
        var timeDuration = RoundTimeDuration(internalDuration.Time, precision.Increment, precision.Unit, roundingMode);
        internalDuration = new InternalDuration(internalDuration.Date, timeDuration);
        var roundedLargestUnit = LargerOfTwoTemporalUnits(largestUnit, Core.TemporalUnit.Second);
        return FormatCore(FromInternal(internalDuration, roundedLargestUnit), precision.Precision);
    }

    /// <summary>TemporalDurationToString(duration, precision)</summary>
    private static string FormatCore(Duration duration, int precision)
    {
        var sb = new StringBuilder(32);
        if (duration.Sign < 0)
        {
            sb.Append('-');
        }

        sb.Append('P');
        AppendComponent(sb, duration.Years, 'Y');
        AppendComponent(sb, duration.Months, 'M');
        AppendComponent(sb, duration.Weeks, 'W');
        AppendComponent(sb, duration.Days, 'D');

        var timePart = new StringBuilder(32);
        AppendComponent(timePart, duration.Hours, 'H');
        AppendComponent(timePart, duration.Minutes, 'M');
        var zeroMinutesAndHigher = duration.DefaultLargestUnit >= Core.TemporalUnit.Second;
        var secondsDuration = ((Int128)duration.Seconds * 1_000_000_000) + ((Int128)duration.Milliseconds * 1_000_000) + ((Int128)duration.Microseconds * 1000) + duration.Nanoseconds;
        if (secondsDuration != 0 || zeroMinutesAndHigher || precision != PrecisionAuto)
        {
            var secondsPart = Int128.Abs(secondsDuration / 1_000_000_000);
            var subSeconds = (int)Int128.Abs(secondsDuration % 1_000_000_000);
            timePart.Append(secondsPart.ToString(CultureInfo.InvariantCulture));
            AppendFractionalSeconds(timePart, subSeconds, precision);
            timePart.Append('S');
        }

        if (timePart.Length > 0)
        {
            sb.Append('T').Append(timePart);
        }

        return sb.ToString();

        static void AppendComponent(StringBuilder sb, long value, char designator)
        {
            if (value != 0)
            {
                sb.Append(Int128.Abs(value).ToString(CultureInfo.InvariantCulture)).Append(designator);
            }
        }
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

    /// <summary>Parses an ISO 8601 duration (<c>P1Y2M3DT4H5M6.789S</c>, <c>-PT1.5H</c>).</summary>
    /// <exception cref="FormatException">The string is not a valid duration.</exception>
    public static Duration Parse(string s) => TemporalHelpers.Parse(s, ParseCore, nameof(Duration));

    /// <summary>Parses an ISO 8601 duration (<c>P1Y2M3DT4H5M6.789S</c>, <c>-PT1.5H</c>).</summary>
    /// <exception cref="FormatException">The string is not a valid duration.</exception>
    public static Duration Parse(ReadOnlySpan<char> s) => Parse(s.ToString());

    /// <summary>Parses an ISO 8601 duration (<c>P1Y2M3DT4H5M6.789S</c>, <c>-PT1.5H</c>).</summary>
    /// <exception cref="FormatException">The string is not valid UTF-8 or not a valid duration.</exception>
    public static Duration Parse(ReadOnlySpan<byte> utf8Text) => Parse(TemporalHelpers.ToUtf16(utf8Text) ?? throw new FormatException("The text is not valid UTF-8"));

    /// <summary>Parses an ISO 8601 duration (<c>P1Y2M3DT4H5M6.789S</c>, <c>-PT1.5H</c>).</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out Duration result) => TemporalHelpers.TryParse(s, ParseCore, out result);

    /// <summary>Parses an ISO 8601 duration (<c>P1Y2M3DT4H5M6.789S</c>, <c>-PT1.5H</c>).</summary>
    public static bool TryParse(ReadOnlySpan<char> s, out Duration result) => TryParse(s.ToString(), out result);

    /// <summary>Parses an ISO 8601 duration (<c>P1Y2M3DT4H5M6.789S</c>, <c>-PT1.5H</c>).</summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out Duration result) => TryParse(TemporalHelpers.ToUtf16(utf8Text), out result);

    /// <inheritdoc />
    static Duration IParsable<Duration>.Parse(string s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool IParsable<Duration>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out Duration result) => TryParse(s, out result);

    /// <inheritdoc />
    static Duration ISpanParsable<Duration>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool ISpanParsable<Duration>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Duration result) => TryParse(s, out result);

    /// <inheritdoc />
    static Duration IUtf8SpanParsable<Duration>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Parse(utf8Text);

    /// <inheritdoc />
    static bool IUtf8SpanParsable<Duration>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out Duration result) => TryParse(utf8Text, out result);

    /// <summary>ParseTemporalDurationString(isoString)</summary>
    private static Duration ParseCore(string isoString)
    {
        if (!TemporalParser.TryParseDuration(isoString, out var parts))
            throw new ArgumentOutOfRangeException(nameof(isoString), isoString, "The duration is not valid");

        var years = DigitsToInteger(parts.Years);
        var months = DigitsToInteger(parts.Months);
        var weeks = DigitsToInteger(parts.Weeks);
        var days = DigitsToInteger(parts.Days);
        var hours = DigitsToInteger(parts.Hours);

        // The fractional part of the smallest unit, in nanoseconds (exact: the units are multiples of 10^9 ns)
        long minutes;
        long seconds;
        long fractionNanoseconds;
        if (parts.FractionalHours.Length > 0)
        {
            fractionNanoseconds = FractionToNanoseconds(parts.FractionalHours, 3_600_000_000_000);
            minutes = fractionNanoseconds / 60_000_000_000;
            fractionNanoseconds %= 60_000_000_000;
            seconds = fractionNanoseconds / 1_000_000_000;
            fractionNanoseconds %= 1_000_000_000;
        }
        else
        {
            minutes = DigitsToInteger(parts.Minutes);
            if (parts.FractionalMinutes.Length > 0)
            {
                fractionNanoseconds = FractionToNanoseconds(parts.FractionalMinutes, 60_000_000_000);
                seconds = fractionNanoseconds / 1_000_000_000;
                fractionNanoseconds %= 1_000_000_000;
            }
            else
            {
                seconds = DigitsToInteger(parts.Seconds);
                fractionNanoseconds = parts.FractionalSeconds.Length > 0 ? FractionToNanoseconds(parts.FractionalSeconds, 1_000_000_000) : 0;
            }
        }

        var milliseconds = fractionNanoseconds / 1_000_000;
        var microseconds = fractionNanoseconds / 1000 % 1000;
        var nanoseconds = fractionNanoseconds % 1000;
        var factor = parts.Negative ? -1 : 1;
        return new Duration(years * factor, months * factor, weeks * factor, days * factor, hours * factor, minutes * factor, seconds * factor, milliseconds * factor, microseconds * factor, nanoseconds * factor);

        static long DigitsToInteger(string digits)
        {
            if (digits.Length == 0)
                return 0;

            // A value that does not fit in a long is not a valid duration either (2^32 years, 2^53 seconds)
            if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                throw new ArgumentOutOfRangeException(nameof(digits), digits, "The duration value " + digits + " is too large");

            return value;
        }

        static long FractionToNanoseconds(string fraction, long unitNanoseconds)
        {
            // fraction is the separator followed by 1 to 9 digits
            long digits = 0;
            long scale = 1;
            for (var i = 1; i < fraction.Length; i++)
            {
                digits = (digits * 10) + (fraction[i] - '0');
                scale *= 10;
            }

            return (long)((Int128)digits * unitNanoseconds / scale);
        }
    }

    /// <summary>ToInternalDurationRecord(duration)</summary>
    internal InternalDuration ToInternal(bool negate = false)
    {
        var result = new InternalDuration(new DateDuration(Years, Months, Weeks, Days), TimeNanoseconds);
        return negate ? NegateInternal(result) : result;
    }

    /// <summary>
    /// Gets an internal duration with the opposite sign. Unlike <see cref="Negate"/>, it does not overflow: the microseconds and
    /// the nanoseconds of a valid duration can be <see cref="long.MinValue"/>, but the other fields are far from it.
    /// </summary>
    internal static InternalDuration NegateInternal(InternalDuration duration)
    {
        var date = duration.Date;
        return new InternalDuration(new DateDuration(-date.Years, -date.Months, -date.Weeks, -date.Days), -duration.Time);
    }

    /// <summary>ToInternalDurationRecordWith24HourDays(duration)</summary>
    internal InternalDuration ToInternalWith24HourDays(bool negate = false)
    {
        var result = new InternalDuration(new DateDuration(Years, Months, Weeks, 0), Add24HourDaysToTimeDuration(TimeNanoseconds, Days));
        return negate ? NegateInternal(result) : result;
    }

    /// <summary>ToDateDurationRecordWithoutTime(duration)</summary>
    internal DateDuration ToDateDurationWithoutTime(bool negate = false)
    {
        var internalDuration = ToInternalWith24HourDays(negate);
        var days = (long)(internalDuration.Time / TemporalMath.NsPerDay);
        return CreateDateDurationRecord(internalDuration.Date.Years, internalDuration.Date.Months, internalDuration.Date.Weeks, days);
    }

    private Int128 TimeNanoseconds => ((Int128)Hours * 3_600_000_000_000) + ((Int128)Minutes * 60_000_000_000) + ((Int128)Seconds * 1_000_000_000) + ((Int128)Milliseconds * 1_000_000) + ((Int128)Microseconds * 1000) + Nanoseconds;

    /// <summary>TemporalDurationFromInternal(internalDuration, largestUnit)</summary>
    internal static Duration FromInternal(InternalDuration internalDuration, Core.TemporalUnit largestUnit, bool negate = false)
    {
        if (negate)
        {
            internalDuration = NegateInternal(internalDuration);
        }

        Int128 days = 0, hours = 0, minutes = 0, seconds = 0, milliseconds = 0, microseconds = 0;
        var sign = Int128.Sign(internalDuration.Time);
        var nanoseconds = Int128.Abs(internalDuration.Time);
        if (largestUnit <= Core.TemporalUnit.Second)
        {
            microseconds = nanoseconds / 1000;
            nanoseconds %= 1000;
            milliseconds = microseconds / 1000;
            microseconds %= 1000;
            seconds = milliseconds / 1000;
            milliseconds %= 1000;
            if (largestUnit <= Core.TemporalUnit.Minute)
            {
                minutes = seconds / 60;
                seconds %= 60;
                if (largestUnit <= Core.TemporalUnit.Hour)
                {
                    hours = minutes / 60;
                    minutes %= 60;
                    if (largestUnit <= Core.TemporalUnit.Day)
                    {
                        days = hours / 24;
                        hours %= 24;
                    }
                }
            }
        }
        else if (largestUnit == Core.TemporalUnit.Millisecond)
        {
            microseconds = nanoseconds / 1000;
            nanoseconds %= 1000;
            milliseconds = microseconds / 1000;
            microseconds %= 1000;
        }
        else if (largestUnit == Core.TemporalUnit.Microsecond)
        {
            microseconds = nanoseconds / 1000;
            nanoseconds %= 1000;
        }

        var date = internalDuration.Date;
        var result = CreateUnchecked(
            date.Years,
            date.Months,
            date.Weeks,
            ToLong(date.Days + (days * sign)),
            ToLong(hours * sign),
            ToLong(minutes * sign),
            ToLong(seconds * sign),
            ToLong(milliseconds * sign),
            ToLong(microseconds * sign),
            ToLong(nanoseconds * sign));

        if (!IsValid(result.Years, result.Months, result.Weeks, result.Days, result.Hours, result.Minutes, result.Seconds, result.Milliseconds, result.Microseconds, result.Nanoseconds))
            throw new ArgumentOutOfRangeException(nameof(internalDuration), "The duration is not valid");

        return result;

        static long ToLong(Int128 value)
        {
            if (value < long.MinValue || value > long.MaxValue)
                throw new OverflowException("A field of the duration is larger than Int64.MaxValue: use a larger unit");

            return (long)value;
        }
    }

    private static Duration CreateUnchecked(long years, long months, long weeks, long days, long hours, long minutes, long seconds, long milliseconds, long microseconds, long nanoseconds)
    {
        return new Duration(new UncheckedFields(years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds));
    }

    private Duration(UncheckedFields fields)
    {
        Years = fields.Years;
        Months = fields.Months;
        Weeks = fields.Weeks;
        Days = fields.Days;
        Hours = fields.Hours;
        Minutes = fields.Minutes;
        Seconds = fields.Seconds;
        Milliseconds = fields.Milliseconds;
        Microseconds = fields.Microseconds;
        Nanoseconds = fields.Nanoseconds;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct UncheckedFields(long Years, long Months, long Weeks, long Days, long Hours, long Minutes, long Seconds, long Milliseconds, long Microseconds, long Nanoseconds);

    /// <summary>IsValidDuration(years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds)</summary>
    private static bool IsValid(long years, long months, long weeks, long days, long hours, long minutes, long seconds, long milliseconds, long microseconds, long nanoseconds)
    {
        var sign = 0;
        ReadOnlySpan<long> values = [years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds];
        foreach (var value in values)
        {
            var valueSign = Math.Sign(value);
            if (valueSign != 0)
            {
                if (sign != 0 && sign != valueSign)
                    return false;

                sign = valueSign;
            }
        }

        if (years is <= -TwoPow32 or >= TwoPow32 || months is <= -TwoPow32 or >= TwoPow32 || weeks is <= -TwoPow32 or >= TwoPow32)
            return false;

        var normalizedNanoseconds = ((Int128)days * TemporalMath.NsPerDay)
            + ((Int128)hours * 3_600_000_000_000)
            + ((Int128)minutes * 60_000_000_000)
            + ((Int128)seconds * 1_000_000_000)
            + ((Int128)milliseconds * 1_000_000)
            + ((Int128)microseconds * 1_000)
            + nanoseconds;
        return Int128.Abs(normalizedNanoseconds) <= TemporalMath.MaxTimeDuration;
    }

    /// <summary>Adds two durations (<see cref="Add(Duration)"/>).</summary>
    public static Duration operator +(Duration left, Duration right) => left.Add(right);

    /// <summary>Subtracts two durations (<see cref="Subtract(Duration)"/>).</summary>
    public static Duration operator -(Duration left, Duration right) => left.Subtract(right);

    /// <summary>Negates a duration (<see cref="Negate"/>).</summary>
    public static Duration operator -(Duration value) => value.Negate();

    /// <summary>Determines whether two durations have the same fields.</summary>
    public static bool operator ==(Duration left, Duration right) => left.Equals(right);

    /// <summary>Determines whether two durations have different fields.</summary>
    public static bool operator !=(Duration left, Duration right) => !left.Equals(right);
}
