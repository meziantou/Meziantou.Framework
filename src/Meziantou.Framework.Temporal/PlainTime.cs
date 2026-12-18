using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Meziantou.Framework.Temporal.Core;
using static Meziantou.Framework.Temporal.Core.TemporalOperations;

namespace Meziantou.Framework.Temporal;

/// <summary>
/// A wall-clock time with nanosecond precision, with no date and no time zone (<c>Temporal.PlainTime</c>). The string
/// representation is an ISO 8601 time (<c>13:05:30.5</c>). The default value is midnight.
/// </summary>
[StructLayout(LayoutKind.Auto)]
[JsonConverter(typeof(TemporalJsonConverter<PlainTime>))]
public readonly struct PlainTime : IEquatable<PlainTime>, IComparable<PlainTime>, IComparable, ISpanFormattable, IUtf8SpanFormattable, ISpanParsable<PlainTime>, IUtf8SpanParsable<PlainTime>
{
    private readonly long _nanosecondOfDay;

    /// <summary>Creates a time.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of its range (0-23 for the hour, 0-59 for the minute and the second, 0-999 for the subsecond fields).</exception>
    public PlainTime(int hour = 0, int minute = 0, int second = 0, int millisecond = 0, int microsecond = 0, int nanosecond = 0)
    {
        if (!IsValidTime(hour, minute, second, millisecond, microsecond, nanosecond))
            throw new ArgumentOutOfRangeException(paramName: null, "The time is not valid");

        _nanosecondOfDay = new TimeRecord(0, hour, minute, second, millisecond, microsecond, nanosecond).TotalNanoseconds;
    }

    private PlainTime(long nanosecondOfDay)
    {
        _nanosecondOfDay = nanosecondOfDay;
    }

    /// <summary>Gets midnight (00:00).</summary>
    public static PlainTime Midnight => default;

    /// <summary>Gets the hour, from 0 to 23.</summary>
    public int Hour => (int)(_nanosecondOfDay / 3_600_000_000_000);

    /// <summary>Gets the minute, from 0 to 59.</summary>
    public int Minute => (int)(_nanosecondOfDay / 60_000_000_000 % 60);

    /// <summary>Gets the second, from 0 to 59.</summary>
    public int Second => (int)(_nanosecondOfDay / 1_000_000_000 % 60);

    /// <summary>Gets the millisecond, from 0 to 999.</summary>
    public int Millisecond => (int)(_nanosecondOfDay / 1_000_000 % 1000);

    /// <summary>Gets the microsecond, from 0 to 999.</summary>
    public int Microsecond => (int)(_nanosecondOfDay / 1000 % 1000);

    /// <summary>Gets the nanosecond, from 0 to 999.</summary>
    public int Nanosecond => (int)(_nanosecondOfDay % 1000);

    internal TimeRecord TimeRecord => new(0, Hour, Minute, Second, Millisecond, Microsecond, Nanosecond);

    internal static PlainTime FromTimeRecord(TimeRecord time) => new(time.TotalNanoseconds);

    /// <summary>Creates a time, with a behavior for the values out of range: <see cref="TemporalOverflow.Constrain"/> clamps them (25:00 becomes 23:00), <see cref="TemporalOverflow.Reject"/> throws.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of its range, and <paramref name="overflow"/> is <see cref="TemporalOverflow.Reject"/>.</exception>
    public static PlainTime From(int hour = 0, int minute = 0, int second = 0, int millisecond = 0, int microsecond = 0, int nanosecond = 0, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        return FromTimeRecord(RegulateTime(hour, minute, second, millisecond, microsecond, nanosecond, TemporalHelpers.ToCore(overflow)));
    }

    /// <summary>Creates a time from a <see cref="TimeOnly"/>.</summary>
    public static PlainTime FromTimeOnly(TimeOnly value) => new(value.Ticks * 100);

    /// <summary>Gets the <see cref="TimeOnly"/> of the time, truncated to 100 nanoseconds.</summary>
    public TimeOnly ToTimeOnly() => new(_nanosecondOfDay / 100);

    /// <summary>Gets a copy of the time with some fields replaced. <paramref name="overflow"/> applies to the values out of range.</summary>
    /// <exception cref="ArgumentException">No field is specified.</exception>
    public PlainTime With(int? hour = null, int? minute = null, int? second = null, int? millisecond = null, int? microsecond = null, int? nanosecond = null, TemporalOverflow overflow = TemporalOverflow.Constrain)
    {
        if (!TemporalFields.HasAny(hour, minute, second, millisecond, microsecond, nanosecond))
            throw new ArgumentException("At least one field must be specified", paramName: null);

        return From(hour ?? Hour, minute ?? Minute, second ?? Second, millisecond ?? Millisecond, microsecond ?? Microsecond, nanosecond ?? Nanosecond, overflow);
    }

    /// <summary>Adds the hours, minutes, seconds and subsecond fields of a duration, wrapping around midnight. The years, months, weeks and days of the duration are ignored.</summary>
    public PlainTime Add(Duration duration) => FromTimeRecord(AddTime(TimeRecord, duration.ToInternal().Time).WithoutDays());

    /// <summary>Subtracts the hours, minutes, seconds and subsecond fields of a duration, wrapping around midnight. The years, months, weeks and days of the duration are ignored.</summary>
    public PlainTime Subtract(Duration duration) => FromTimeRecord(AddTime(TimeRecord, duration.ToInternal(negate: true).Time).WithoutDays());

    /// <summary>Gets the duration from this time to <paramref name="other"/> (negative when <paramref name="other"/> is earlier). By default, the largest unit is the hour.</summary>
    public Duration Until(PlainTime other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Until, other, options);

    /// <summary>Gets the duration from <paramref name="other"/> to this time. By default, the largest unit is the hour.</summary>
    public Duration Since(PlainTime other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Since, other, options);

    private Duration Difference(DifferenceOperation operation, PlainTime other, TemporalDifferenceOptions? options)
    {
        var settings = TemporalHelpers.GetDifferenceSettings(operation, options, TemporalUnitGroup.Time, disallowWeekAndDay: false, Core.TemporalUnit.Nanosecond, Core.TemporalUnit.Hour);
        var timeDuration = DifferenceTime(TimeRecord, other.TimeRecord);
        timeDuration = RoundTimeDuration(timeDuration, settings.RoundingIncrement, settings.SmallestUnit, settings.RoundingMode);
        return Duration.FromInternal(new InternalDuration(default, timeDuration), settings.LargestUnit, negate: operation == DifferenceOperation.Since);
    }

    /// <summary>Rounds the time to a unit (<see cref="TemporalUnit.Hour"/> to <see cref="TemporalUnit.Nanosecond"/>), with <see cref="TemporalRoundingMode.HalfExpand"/>, wrapping around midnight.</summary>
    public PlainTime Round(TemporalUnit smallestUnit) => Round(new TemporalRoundingOptions { SmallestUnit = smallestUnit });

    /// <summary>Rounds the time to a multiple of a unit, wrapping around midnight. The increment must divide the next larger unit.</summary>
    public PlainTime Round(TemporalRoundingOptions options)
    {
        var roundingIncrement = TemporalHelpers.ValidateRoundingIncrement(options.RoundingIncrement, nameof(options) + "." + nameof(options.RoundingIncrement));
        var roundingMode = TemporalHelpers.ToCore(options.RoundingMode, nameof(options) + "." + nameof(options.RoundingMode));
        var smallestUnit = TemporalHelpers.ToCore(options.SmallestUnit, nameof(options) + "." + nameof(options.SmallestUnit));
        ValidateTemporalUnitValue(smallestUnit, TemporalUnitGroup.Time);
        ValidateTemporalRoundingIncrement(roundingIncrement, MaximumTemporalDurationRoundingIncrement(smallestUnit), inclusive: false);
        return FromTimeRecord(RoundTime(TimeRecord, roundingIncrement, smallestUnit, roundingMode).WithoutDays());
    }

    /// <summary>Gets the date and time of this time on a date.</summary>
    public PlainDateTime ToPlainDateTime(PlainDate date) => date.ToPlainDateTime(this);

    /// <summary>Compares two times.</summary>
    public static int Compare(PlainTime left, PlainTime right) => left._nanosecondOfDay.CompareTo(right._nanosecondOfDay);

    /// <inheritdoc />
    public bool Equals(PlainTime other) => _nanosecondOfDay == other._nanosecondOfDay;

    /// <inheritdoc />
    public override int GetHashCode() => _nanosecondOfDay.GetHashCode();

    /// <summary>Gets the ISO 8601 string of the time (<c>13:05:30.5</c>).</summary>
    public override string ToString() => ToString(options: null);

    /// <summary>Gets the ISO 8601 string of the time, with the precision of the options.</summary>
    public string ToString(TemporalFormatOptions? options)
    {
        if (options?.SmallestUnit is TemporalUnit.Hour)
            throw new ArgumentOutOfRangeException(nameof(options), options.SmallestUnit, "The smallest unit cannot be Hour");

        var precision = TemporalHelpers.GetSecondsPrecision(options, allowMinute: true, out var roundingMode);
        var roundResult = RoundTime(TimeRecord, precision.Increment, precision.Unit, roundingMode);
        return TimeRecordToString(roundResult, precision.Precision);
    }

    private static PlainTime ParseCore(string s)
    {
        var parseResult = TemporalParser.ParseIsoDateTime(s, [TemporalParseGoal.Time]);
        return FromTimeRecord(parseResult.Time);
    }

    /// <summary>Adds a duration (<see cref="Add(Duration)"/>).</summary>
    public static PlainTime operator +(PlainTime time, Duration duration) => time.Add(duration);

    /// <summary>Subtracts a duration (<see cref="Subtract(Duration)"/>).</summary>
    public static PlainTime operator -(PlainTime time, Duration duration) => time.Subtract(duration);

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

    /// <summary>Parses an ISO 8601 time (<c>13:05:30.5</c>).</summary>
    /// <exception cref="FormatException">The string is not a valid time.</exception>
    public static PlainTime Parse(string s) => TemporalHelpers.Parse(s, ParseCore, nameof(PlainTime));

    /// <summary>Parses an ISO 8601 time (<c>13:05:30.5</c>).</summary>
    /// <exception cref="FormatException">The string is not a valid time.</exception>
    public static PlainTime Parse(ReadOnlySpan<char> s) => Parse(s.ToString());

    /// <summary>Parses an ISO 8601 time (<c>13:05:30.5</c>).</summary>
    /// <exception cref="FormatException">The string is not valid UTF-8 or not a valid time.</exception>
    public static PlainTime Parse(ReadOnlySpan<byte> utf8Text) => Parse(TemporalHelpers.ToUtf16(utf8Text) ?? throw new FormatException("The text is not valid UTF-8"));

    /// <summary>Parses an ISO 8601 time (<c>13:05:30.5</c>).</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out PlainTime result) => TemporalHelpers.TryParse(s, ParseCore, out result);

    /// <summary>Parses an ISO 8601 time (<c>13:05:30.5</c>).</summary>
    public static bool TryParse(ReadOnlySpan<char> s, out PlainTime result) => TryParse(s.ToString(), out result);

    /// <summary>Parses an ISO 8601 time (<c>13:05:30.5</c>).</summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out PlainTime result) => TryParse(TemporalHelpers.ToUtf16(utf8Text), out result);

    /// <inheritdoc />
    static PlainTime IParsable<PlainTime>.Parse(string s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool IParsable<PlainTime>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out PlainTime result) => TryParse(s, out result);

    /// <inheritdoc />
    static PlainTime ISpanParsable<PlainTime>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool ISpanParsable<PlainTime>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out PlainTime result) => TryParse(s, out result);

    /// <inheritdoc />
    static PlainTime IUtf8SpanParsable<PlainTime>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Parse(utf8Text);

    /// <inheritdoc />
    static bool IUtf8SpanParsable<PlainTime>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out PlainTime result) => TryParse(utf8Text, out result);

    /// <inheritdoc />
    public int CompareTo(PlainTime other) => Compare(this, other);

    /// <inheritdoc />
    public int CompareTo(object? obj)
    {
        return obj switch
        {
            null => 1,
            PlainTime other => CompareTo(other),
            _ => throw new ArgumentException("The object is not a PlainTime", nameof(obj)),
        };
    }

    /// <summary>Determines whether a value is before another.</summary>
    public static bool operator <(PlainTime left, PlainTime right) => Compare(left, right) < 0;

    /// <summary>Determines whether a value is before or equal to another.</summary>
    public static bool operator <=(PlainTime left, PlainTime right) => Compare(left, right) <= 0;

    /// <summary>Determines whether a value is after another.</summary>
    public static bool operator >(PlainTime left, PlainTime right) => Compare(left, right) > 0;

    /// <summary>Determines whether a value is after or equal to another.</summary>
    public static bool operator >=(PlainTime left, PlainTime right) => Compare(left, right) >= 0;

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is PlainTime other && Equals(other);

    /// <summary>Determines whether two values are equal.</summary>
    public static bool operator ==(PlainTime left, PlainTime right) => left.Equals(right);

    /// <summary>Determines whether two values are different.</summary>
    public static bool operator !=(PlainTime left, PlainTime right) => !left.Equals(right);
}
