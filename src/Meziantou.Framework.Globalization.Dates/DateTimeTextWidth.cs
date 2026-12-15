namespace Meziantou.Framework.Globalization;

/// <summary>The length of the name of a field of a date (the weekday, the era or the day period).</summary>
#pragma warning disable CA1720 // Identifier contains type name: the names are the widths of the CLDR (long, short, narrow)
public enum DateTimeTextWidth
{
    /// <summary>The shortest name, often one letter ("S" for Saturday, "A" for AD).</summary>
    Narrow,

    /// <summary>The abbreviated name ("Sat", "AD").</summary>
    Short,

    /// <summary>The full name ("Saturday", "Anno Domini").</summary>
    Long,
}
#pragma warning restore CA1720
