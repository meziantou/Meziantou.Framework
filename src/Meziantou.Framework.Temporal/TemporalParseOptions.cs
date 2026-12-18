namespace Meziantou.Framework.Temporal;

/// <summary>The options of <see cref="ZonedDateTime.Parse(string, TemporalParseOptions?)"/>.</summary>
public sealed record TemporalParseOptions
{
    /// <summary>Gets which exact time a wall-clock time designates when it is ambiguous or does not exist. The default value is <see cref="TemporalDisambiguation.Compatible"/>.</summary>
    public TemporalDisambiguation Disambiguation { get; init; }

    /// <summary>Gets how the UTC offset of the string is used. The default value is <see cref="TemporalOffsetOption.Reject"/>.</summary>
    public TemporalOffsetOption Offset { get; init; } = TemporalOffsetOption.Reject;
}
