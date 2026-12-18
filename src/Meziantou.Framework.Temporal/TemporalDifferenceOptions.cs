namespace Meziantou.Framework.Temporal;

/// <summary>The options of the <c>Until</c> and <c>Since</c> methods: the units of the result and how it is rounded.</summary>
public sealed record TemporalDifferenceOptions
{
    /// <summary>Gets the largest unit of the result. <see langword="null"/> uses the default of the method (the larger of the default unit and <see cref="SmallestUnit"/>).</summary>
    public TemporalUnit? LargestUnit { get; init; }

    /// <summary>Gets the smallest unit of the result. <see langword="null"/> uses the default of the method (the smallest unit of the type).</summary>
    public TemporalUnit? SmallestUnit { get; init; }

    /// <summary>Gets the multiple of <see cref="SmallestUnit"/> the result is rounded to. The default value is 1.</summary>
    public int RoundingIncrement { get; init; } = 1;

    /// <summary>Gets how the result is rounded. The default value is <see cref="TemporalRoundingMode.Trunc"/>.</summary>
    public TemporalRoundingMode RoundingMode { get; init; } = TemporalRoundingMode.Trunc;
}
