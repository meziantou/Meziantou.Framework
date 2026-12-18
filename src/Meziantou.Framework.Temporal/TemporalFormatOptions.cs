namespace Meziantou.Framework.Temporal;

/// <summary>The options of the <c>ToString</c> methods. A type ignores the options that do not apply to it.</summary>
public sealed record TemporalFormatOptions
{
    /// <summary>Gets the number of digits of the fraction of the seconds, from 0 to 9. <see langword="null"/> writes as many digits as needed.</summary>
    public int? FractionalSecondDigits { get; init; }

    /// <summary>Gets the smallest unit to write (<see cref="TemporalUnit.Minute"/> to <see cref="TemporalUnit.Nanosecond"/>). It takes precedence over <see cref="FractionalSecondDigits"/>.</summary>
    public TemporalUnit? SmallestUnit { get; init; }

    /// <summary>Gets how the time is rounded to the precision. The default value is <see cref="TemporalRoundingMode.Trunc"/>.</summary>
    public TemporalRoundingMode RoundingMode { get; init; } = TemporalRoundingMode.Trunc;

    /// <summary>Gets whether the calendar annotation is written.</summary>
    public CalendarNameDisplay CalendarName { get; init; }

    /// <summary>Gets whether the time zone annotation of a <see cref="ZonedDateTime"/> is written.</summary>
    public TimeZoneNameDisplay TimeZoneName { get; init; }

    /// <summary>Gets whether the UTC offset of a <see cref="ZonedDateTime"/> is written.</summary>
    public OffsetDisplay Offset { get; init; }

    /// <summary>Gets the time zone an <see cref="Instant"/> is written in. <see langword="null"/> writes the time in UTC, with the <c>Z</c> designator.</summary>
    public TemporalTimeZone? TimeZone { get; init; }
}
