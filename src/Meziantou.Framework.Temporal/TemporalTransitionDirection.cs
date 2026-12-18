namespace Meziantou.Framework.Temporal;

/// <summary>Specifies the direction to search for a time zone transition.</summary>
public enum TemporalTransitionDirection
{
    /// <summary>The first transition after the time.</summary>
    Next,

    /// <summary>The last transition before the time.</summary>
    Previous,
}
