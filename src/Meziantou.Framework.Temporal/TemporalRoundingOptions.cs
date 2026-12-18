namespace Meziantou.Framework.Temporal;

/// <summary>The options of the <c>Round</c> methods of the dates and times.</summary>
public sealed record TemporalRoundingOptions
{
    /// <summary>Gets the unit to round to.</summary>
    public required TemporalUnit SmallestUnit { get; init; }

    /// <summary>Gets the multiple of <see cref="SmallestUnit"/> to round to. The default value is 1.</summary>
    public int RoundingIncrement { get; init; } = 1;

    /// <summary>Gets how the value is rounded. The default value is <see cref="TemporalRoundingMode.HalfExpand"/>.</summary>
    public TemporalRoundingMode RoundingMode { get; init; } = TemporalRoundingMode.HalfExpand;
}
