using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Meziantou.Framework.Temporal.Core;
using static Meziantou.Framework.Temporal.Core.TemporalOperations;

namespace Meziantou.Framework.Temporal;

/// <summary>
/// An exact point in time, with nanosecond precision and no time zone or calendar (<c>Temporal.Instant</c>). Its range
/// is 10<sup>8</sup> days (about 273,790 years) before and after 1970-01-01T00:00Z. The string representation is an
/// ISO 8601 date and time in UTC (<c>2026-01-03T13:05:00Z</c>).
/// </summary>
[StructLayout(LayoutKind.Auto)]
[JsonConverter(typeof(TemporalJsonConverter<Instant>))]
public readonly struct Instant : IEquatable<Instant>, IComparable<Instant>, IComparable, ISpanFormattable, IUtf8SpanFormattable, ISpanParsable<Instant>, IUtf8SpanParsable<Instant>
{
    private readonly Int128 _epochNanoseconds;

    private Instant(Int128 epochNanoseconds)
    {
        _epochNanoseconds = epochNanoseconds;
    }

    /// <summary>Gets the earliest instant (-271821-04-20T00:00Z).</summary>
    public static Instant MinValue => new(TemporalMath.NsMinInstant);

    /// <summary>Gets the latest instant (+275760-09-13T00:00Z).</summary>
    public static Instant MaxValue => new(TemporalMath.NsMaxInstant);

    /// <summary>Gets the Unix epoch (1970-01-01T00:00Z).</summary>
    public static Instant UnixEpoch => default;

    /// <summary>Gets the number of nanoseconds since the Unix epoch.</summary>
    public Int128 EpochNanoseconds => _epochNanoseconds;

    /// <summary>Gets the number of milliseconds since the Unix epoch, rounded toward negative infinity.</summary>
    public long EpochMilliseconds => (long)TemporalMath.FloorDivide(_epochNanoseconds, 1_000_000);

    /// <summary>Creates an instant from a number of nanoseconds since the Unix epoch.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside the range of <see cref="Instant"/>.</exception>
    public static Instant FromEpochNanoseconds(Int128 epochNanoseconds)
    {
        if (!IsValidEpochNanoseconds(epochNanoseconds))
            throw new ArgumentOutOfRangeException(nameof(epochNanoseconds), epochNanoseconds, "The value is outside the range of Instant");

        return new Instant(epochNanoseconds);
    }

    /// <summary>Creates an instant from a number of milliseconds since the Unix epoch.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside the range of <see cref="Instant"/>.</exception>
    public static Instant FromEpochMilliseconds(long epochMilliseconds)
    {
        var epochNanoseconds = (Int128)epochMilliseconds * 1_000_000;
        if (!IsValidEpochNanoseconds(epochNanoseconds))
            throw new ArgumentOutOfRangeException(nameof(epochMilliseconds), epochMilliseconds, "The value is outside the range of Instant");

        return new Instant(epochNanoseconds);
    }

    /// <summary>Creates an instant from a <see cref="DateTimeOffset"/>.</summary>
    public static Instant FromDateTimeOffset(DateTimeOffset value) => new((Int128)(value.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) * 100);

    /// <summary>Creates an instant from a <see cref="DateTime"/> whose <see cref="DateTime.Kind"/> is <see cref="DateTimeKind.Utc"/> or <see cref="DateTimeKind.Local"/>.</summary>
    /// <exception cref="ArgumentException">The kind of <paramref name="value"/> is <see cref="DateTimeKind.Unspecified"/>.</exception>
    public static Instant FromDateTime(DateTime value)
    {
        if (value.Kind == DateTimeKind.Unspecified)
            throw new ArgumentException("The kind of the DateTime must be Utc or Local", nameof(value));

        return FromDateTimeOffset(new DateTimeOffset(value));
    }

    internal static Instant FromEpochNanosecondsUnchecked(Int128 epochNanoseconds) => new(epochNanoseconds);

    /// <summary>Gets the <see cref="DateTimeOffset"/> of the instant (UTC), truncated to 100 nanoseconds.</summary>
    /// <exception cref="OverflowException">The instant is outside the range of <see cref="DateTimeOffset"/>.</exception>
    public DateTimeOffset ToDateTimeOffset()
    {
        var ticks = TemporalMath.FloorDivide(_epochNanoseconds, 100) + DateTimeOffset.UnixEpoch.UtcTicks;
        if (ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks)
            throw new OverflowException("The instant is outside the range of DateTimeOffset");

        return new DateTimeOffset((long)ticks, TimeSpan.Zero);
    }

    /// <summary>Adds a duration. The duration must not have years, months or weeks; a day is 24 hours, whereas JavaScript rejects the days.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The duration has years, months or weeks, or the result is outside the range of <see cref="Instant"/>.</exception>
    public Instant Add(Duration duration) => AddDuration(duration, negate: false);

    /// <summary>Subtracts a duration. The duration must not have years, months or weeks; a day is 24 hours, whereas JavaScript rejects the days.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The duration has years, months or weeks, or the result is outside the range of <see cref="Instant"/>.</exception>
    public Instant Subtract(Duration duration) => AddDuration(duration, negate: true);

    private Instant AddDuration(Duration duration, bool negate)
    {
        if (IsCalendarUnit(duration.DefaultLargestUnit))
            throw new ArgumentOutOfRangeException(nameof(duration), duration, "Durations with years, months or weeks cannot be added to an Instant");

        var internalDuration = duration.ToInternalWith24HourDays(negate);
        return new Instant(AddInstant(_epochNanoseconds, internalDuration.Time));
    }

    /// <summary>Gets the duration from this instant to <paramref name="other"/>. By default, the largest unit is the second.</summary>
    public Duration Until(Instant other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Until, other, options);

    /// <summary>Gets the duration from <paramref name="other"/> to this instant. By default, the largest unit is the second.</summary>
    public Duration Since(Instant other, TemporalDifferenceOptions? options = null) => Difference(DifferenceOperation.Since, other, options);

    private Duration Difference(DifferenceOperation operation, Instant other, TemporalDifferenceOptions? options)
    {
        var settings = TemporalHelpers.GetDifferenceSettings(operation, options, TemporalUnitGroup.Time, disallowWeekAndDay: false, Core.TemporalUnit.Nanosecond, Core.TemporalUnit.Second);
        var internalDuration = DifferenceInstant(_epochNanoseconds, other._epochNanoseconds, settings.RoundingIncrement, settings.SmallestUnit, settings.RoundingMode);
        return Duration.FromInternal(internalDuration, settings.LargestUnit, negate: operation == DifferenceOperation.Since);
    }

    /// <summary>Rounds the instant to a unit (<see cref="TemporalUnit.Hour"/> to <see cref="TemporalUnit.Nanosecond"/>), with <see cref="TemporalRoundingMode.HalfExpand"/>.</summary>
    public Instant Round(TemporalUnit smallestUnit) => Round(new TemporalRoundingOptions { SmallestUnit = smallestUnit });

    /// <summary>Rounds the instant to a multiple of a unit (<see cref="TemporalUnit.Hour"/> to <see cref="TemporalUnit.Nanosecond"/>). The increment must divide a day.</summary>
    public Instant Round(TemporalRoundingOptions options)
    {
        var roundingIncrement = TemporalHelpers.ValidateRoundingIncrement(options.RoundingIncrement, nameof(options) + "." + nameof(options.RoundingIncrement));
        var roundingMode = TemporalHelpers.ToCore(options.RoundingMode, nameof(options) + "." + nameof(options.RoundingMode));
        var smallestUnit = TemporalHelpers.ToCore(options.SmallestUnit, nameof(options) + "." + nameof(options.SmallestUnit));
        ValidateTemporalUnitValue(smallestUnit, TemporalUnitGroup.Time);
        var maximum = smallestUnit switch
        {
            Core.TemporalUnit.Hour => 24L,
            Core.TemporalUnit.Minute => 1440L,
            Core.TemporalUnit.Second => 86_400L,
            Core.TemporalUnit.Millisecond => 86_400_000L,
            Core.TemporalUnit.Microsecond => 86_400_000_000L,
            _ => 86_400_000_000_000L,
        };
        ValidateTemporalRoundingIncrement(roundingIncrement, maximum, inclusive: true);
        return new Instant(RoundTemporalInstant(_epochNanoseconds, roundingIncrement, smallestUnit, roundingMode));
    }

    /// <summary>Gets the date and time of the instant in a time zone.</summary>
    public ZonedDateTime ToZonedDateTime(TemporalTimeZone timeZone, TemporalCalendar? calendar = null)
    {
        return ZonedDateTime.FromEpochNanosecondsUnchecked(_epochNanoseconds, timeZone, calendar);
    }

    /// <summary>Compares two instants.</summary>
    public static int Compare(Instant left, Instant right) => left._epochNanoseconds.CompareTo(right._epochNanoseconds);

    /// <inheritdoc />
    public int CompareTo(Instant other) => Compare(this, other);

    /// <inheritdoc />
    public int CompareTo(object? obj)
    {
        return obj switch
        {
            null => 1,
            Instant other => CompareTo(other),
            _ => throw new ArgumentException("The object is not an Instant", nameof(obj)),
        };
    }

    /// <inheritdoc />
    public bool Equals(Instant other) => _epochNanoseconds == other._epochNanoseconds;

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is Instant other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => _epochNanoseconds.GetHashCode();

    /// <summary>Gets the ISO 8601 string of the instant in UTC (<c>2026-01-03T13:05:00Z</c>).</summary>
    public override string ToString() => ToString(options: null);

    /// <summary>Gets the ISO 8601 string of the instant, with the precision and the time zone of the options.</summary>
    public string ToString(TemporalFormatOptions? options)
    {
        var precision = TemporalHelpers.GetSecondsPrecision(options, allowMinute: true, out var roundingMode);
        var roundedNs = RoundTemporalInstant(_epochNanoseconds, precision.Increment, precision.Unit, roundingMode);
        return TemporalInstantToString(roundedNs, options?.TimeZone?.Value, precision.Precision);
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

    /// <summary>Parses an ISO 8601 date and time with a UTC offset or the <c>Z</c> designator (<c>2026-01-03T14:05+01:00</c>).</summary>
    /// <exception cref="FormatException">The string is not a valid instant.</exception>
    public static Instant Parse(string s) => TemporalHelpers.Parse(s, ParseCore, nameof(Instant));

    /// <summary>Parses an ISO 8601 date and time with a UTC offset or the <c>Z</c> designator (<c>2026-01-03T14:05+01:00</c>).</summary>
    /// <exception cref="FormatException">The string is not a valid instant.</exception>
    public static Instant Parse(ReadOnlySpan<char> s) => Parse(s.ToString());

    /// <summary>Parses an ISO 8601 date and time with a UTC offset or the <c>Z</c> designator (<c>2026-01-03T14:05+01:00</c>).</summary>
    /// <exception cref="FormatException">The string is not valid UTF-8 or not a valid instant.</exception>
    public static Instant Parse(ReadOnlySpan<byte> utf8Text) => Parse(TemporalHelpers.ToUtf16(utf8Text) ?? throw new FormatException("The text is not valid UTF-8"));

    /// <summary>Parses an ISO 8601 date and time with a UTC offset or the <c>Z</c> designator (<c>2026-01-03T14:05+01:00</c>).</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out Instant result) => TemporalHelpers.TryParse(s, ParseCore, out result);

    /// <summary>Parses an ISO 8601 date and time with a UTC offset or the <c>Z</c> designator (<c>2026-01-03T14:05+01:00</c>).</summary>
    public static bool TryParse(ReadOnlySpan<char> s, out Instant result) => TryParse(s.ToString(), out result);

    /// <summary>Parses an ISO 8601 date and time with a UTC offset or the <c>Z</c> designator (<c>2026-01-03T14:05+01:00</c>).</summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out Instant result) => TryParse(TemporalHelpers.ToUtf16(utf8Text), out result);

    /// <inheritdoc />
    static Instant IParsable<Instant>.Parse(string s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool IParsable<Instant>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out Instant result) => TryParse(s, out result);

    /// <inheritdoc />
    static Instant ISpanParsable<Instant>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => Parse(s);

    /// <inheritdoc />
    static bool ISpanParsable<Instant>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Instant result) => TryParse(s, out result);

    /// <inheritdoc />
    static Instant IUtf8SpanParsable<Instant>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Parse(utf8Text);

    /// <inheritdoc />
    static bool IUtf8SpanParsable<Instant>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out Instant result) => TryParse(utf8Text, out result);

    private static Instant ParseCore(string s)
    {
        var parsed = TemporalParser.ParseIsoDateTime(s, [TemporalParseGoal.Instant]);
        var offsetNanoseconds = parsed.TimeZone.Z ? 0 : ParseDateTimeUtcOffset(parsed.TimeZone.OffsetString!);
        var balanced = BalanceIsoDateTime(new IsoDate(parsed.Year!.Value, parsed.Month, parsed.Day), (Int128)parsed.Time.TotalNanoseconds - offsetNanoseconds);
        CheckIsoDaysRange(balanced.Date);
        var epochNanoseconds = GetUtcEpochNanoseconds(balanced);
        if (!IsValidEpochNanoseconds(epochNanoseconds))
            throw new ArgumentOutOfRangeException(nameof(s), s, "The instant is outside the range of Instant");

        return new Instant(epochNanoseconds);
    }

    /// <summary>Adds a duration (<see cref="Add(Duration)"/>).</summary>
    public static Instant operator +(Instant instant, Duration duration) => instant.Add(duration);

    /// <summary>Subtracts a duration (<see cref="Subtract(Duration)"/>).</summary>
    public static Instant operator -(Instant instant, Duration duration) => instant.Subtract(duration);

    /// <summary>Determines whether two instants are equal.</summary>
    public static bool operator ==(Instant left, Instant right) => left.Equals(right);

    /// <summary>Determines whether two instants are different.</summary>
    public static bool operator !=(Instant left, Instant right) => !left.Equals(right);

    /// <summary>Determines whether an instant is before another.</summary>
    public static bool operator <(Instant left, Instant right) => Compare(left, right) < 0;

    /// <summary>Determines whether an instant is before or equal to another.</summary>
    public static bool operator <=(Instant left, Instant right) => Compare(left, right) <= 0;

    /// <summary>Determines whether an instant is after another.</summary>
    public static bool operator >(Instant left, Instant right) => Compare(left, right) > 0;

    /// <summary>Determines whether an instant is after or equal to another.</summary>
    public static bool operator >=(Instant left, Instant right) => Compare(left, right) >= 0;
}
