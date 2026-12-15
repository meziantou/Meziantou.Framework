namespace Meziantou.Framework.Globalization;

/// <summary>The length of the separators of a list.</summary>
#pragma warning disable CA1720 // Identifier contains type name: the names are the widths of the CLDR (long, short, narrow)
public enum ListStyle
{
    /// <summary>The words in full: "a, b, and c".</summary>
    Long,

    /// <summary>Abbreviated words: "a, b, &amp; c".</summary>
    Short,

    /// <summary>The shortest form: "a, b, c".</summary>
    Narrow,
}
#pragma warning restore CA1720
