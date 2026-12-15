namespace Meziantou.Framework.Globalization;

/// <summary>The length of a date or time format of the locale, from the most detailed to the shortest.</summary>
#pragma warning disable CA1720 // Identifier contains type name: the names are the styles of the CLDR (full, long, medium, short)
public enum DateTimeStyle
{
    /// <summary>The most detailed format ("Saturday, January 3, 2026", "1:05:00 PM Central European Standard Time").</summary>
    Full,

    /// <summary>A long format ("January 3, 2026", "1:05:00 PM CET").</summary>
    Long,

    /// <summary>A medium format ("Jan 3, 2026", "1:05:00 PM").</summary>
    Medium,

    /// <summary>The shortest format ("1/3/26", "1:05 PM").</summary>
    Short,
}
#pragma warning restore CA1720
