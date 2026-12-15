namespace Meziantou.Framework.Globalization;

/// <summary>The way the month of a date is displayed.</summary>
#pragma warning disable CA1720 // Identifier contains type name: the names are the widths of the CLDR (long, short, narrow)
public enum MonthDisplay
{
    /// <summary>The number of the month without padding ("1").</summary>
    Numeric,

    /// <summary>The number of the month on two digits ("01").</summary>
    TwoDigit,

    /// <summary>The shortest name of the month, often one letter ("J").</summary>
    Narrow,

    /// <summary>The abbreviated name of the month ("Jan").</summary>
    Short,

    /// <summary>The full name of the month ("January").</summary>
    Long,
}
#pragma warning restore CA1720
