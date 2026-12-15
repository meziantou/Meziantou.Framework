namespace Meziantou.Framework.Globalization;

/// <summary>The length of the names of the units.</summary>
#pragma warning disable CA1720 // Identifier contains type name: the names are the widths of the CLDR (long, short, narrow)
public enum UnitDisplay
{
    /// <summary>The abbreviated names: "16 km/h".</summary>
    Short,

    /// <summary>The names in full: "16 kilometers per hour".</summary>
    Long,

    /// <summary>The shortest names: "16km/h".</summary>
    Narrow,
}
#pragma warning restore CA1720
