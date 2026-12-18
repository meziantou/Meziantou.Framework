namespace Meziantou.Framework.Temporal;

/// <summary>The options of <see cref="Duration.Round(DurationRoundingOptions)"/>.</summary>
public sealed record DurationRoundingOptions
{
    /// <summary>Gets the largest unit of the result. <see langword="null"/> uses the larger of the largest unit of the duration and <see cref="SmallestUnit"/>.</summary>
    public TemporalUnit? LargestUnit { get; init; }

    /// <summary>Gets the unit to round to. <see langword="null"/> is <see cref="TemporalUnit.Nanosecond"/>. One of <see cref="LargestUnit"/> and <see cref="SmallestUnit"/> is required.</summary>
    public TemporalUnit? SmallestUnit { get; init; }

    /// <summary>Gets the multiple of <see cref="SmallestUnit"/> to round to. The default value is 1.</summary>
    public int RoundingIncrement { get; init; } = 1;

    /// <summary>Gets how the value is rounded. The default value is <see cref="TemporalRoundingMode.HalfExpand"/>.</summary>
    public TemporalRoundingMode RoundingMode { get; init; } = TemporalRoundingMode.HalfExpand;

    /// <summary>Gets the date the duration starts from. It is required when the duration or the result has years, months or weeks.</summary>
    public DurationRelativeTo RelativeTo { get; init; }
}
