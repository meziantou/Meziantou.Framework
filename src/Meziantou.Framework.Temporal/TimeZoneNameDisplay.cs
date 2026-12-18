namespace Meziantou.Framework.Temporal;

/// <summary>Specifies whether the string representation of a zoned date and time contains the time zone annotation (<c>[Europe/Paris]</c>).</summary>
public enum TimeZoneNameDisplay
{
    /// <summary>The time zone is written.</summary>
    Auto,

    /// <summary>The time zone is not written.</summary>
    Never,

    /// <summary>The time zone is written, with the critical flag (<c>[!Europe/Paris]</c>).</summary>
    Critical,
}
