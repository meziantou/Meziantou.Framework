namespace Meziantou.Framework.Temporal;

/// <summary>Specifies whether the string representation of a zoned date and time contains the UTC offset (<c>+01:00</c>).</summary>
public enum OffsetDisplay
{
    /// <summary>The offset is written.</summary>
    Auto,

    /// <summary>The offset is not written.</summary>
    Never,
}
