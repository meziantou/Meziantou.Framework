namespace Meziantou.Framework.Temporal;

/// <summary>Specifies how the UTC offset of a zoned date and time is used when it does not match the time zone.</summary>
public enum TemporalOffsetOption
{
    /// <summary>The offset is used when it is valid for the time zone; otherwise, the wall-clock time is used.</summary>
    Prefer,

    /// <summary>The offset is used, and the wall-clock time is ignored.</summary>
    Use,

    /// <summary>The offset is ignored, and the wall-clock time is used.</summary>
    Ignore,

    /// <summary>An <see cref="ArgumentException"/> is thrown when the offset is not valid for the time zone.</summary>
    Reject,
}
