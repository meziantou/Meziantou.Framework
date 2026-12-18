namespace Meziantou.Framework.Temporal;

/// <summary>Specifies what happens when a field of a date or a time is out of range (for example, February 30).</summary>
public enum TemporalOverflow
{
    /// <summary>The field is clamped to the closest valid value (February 30 becomes February 28 or 29).</summary>
    Constrain,

    /// <summary>An <see cref="ArgumentOutOfRangeException"/> is thrown.</summary>
    Reject,
}
