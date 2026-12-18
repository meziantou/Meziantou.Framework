namespace Meziantou.Framework.Temporal;

/// <summary>Specifies whether the string representation of a date contains the calendar annotation (<c>[u-ca=hebrew]</c>).</summary>
public enum CalendarNameDisplay
{
    /// <summary>The calendar is written when it is not the ISO 8601 calendar.</summary>
    Auto,

    /// <summary>The calendar is always written.</summary>
    Always,

    /// <summary>The calendar is never written.</summary>
    Never,

    /// <summary>The calendar is always written, with the critical flag (<c>[!u-ca=hebrew]</c>).</summary>
    Critical,
}
