namespace Meziantou.Framework.Temporal;

/// <summary>Specifies which exact time a wall-clock time designates when it occurs twice in a time zone (a fold) or does not occur (a gap).</summary>
public enum TemporalDisambiguation
{
    /// <summary>The earlier time in a fold; in a gap, the time is moved forward by the length of the gap.</summary>
    Compatible,

    /// <summary>The earlier time in a fold; in a gap, the time is moved backward by the length of the gap.</summary>
    Earlier,

    /// <summary>The later time in a fold; in a gap, the time is moved forward by the length of the gap.</summary>
    Later,

    /// <summary>An <see cref="ArgumentException"/> is thrown.</summary>
    Reject,
}
