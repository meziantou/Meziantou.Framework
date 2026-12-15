namespace Meziantou.Framework.Globalization;

/// <summary>The length of the display names.</summary>
#pragma warning disable CA1720 // Identifier contains type name: the names are the widths of the CLDR (long, short, narrow)
public enum DisplayNameStyle
{
    /// <summary>The names in full: "United Kingdom".</summary>
    Long,

    /// <summary>The short names when the CLDR has one, else the long ones: "UK".</summary>
    Short,

    /// <summary>The same names as <see cref="Short"/>: the CLDR has no narrow display name.</summary>
    Narrow,
}
#pragma warning restore CA1720
