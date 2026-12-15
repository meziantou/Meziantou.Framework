namespace Meziantou.Framework.Globalization;

/// <summary>The length of the magnitudes of the compact numbers.</summary>
#pragma warning disable CA1720 // Identifier contains type name: the names are the widths of the CLDR (long, short)
public enum CompactDisplay
{
    /// <summary>The symbols: "1.2K", "3.4M".</summary>
    Short,

    /// <summary>The words: "1.2 thousand", "3.4 million".</summary>
    Long,
}
#pragma warning restore CA1720
