namespace Meziantou.Framework.Globalization;

/// <summary>The length of the relative times.</summary>
#pragma warning disable CA1720 // Identifier contains type name: the names are the widths of the CLDR (long, short, narrow)
public enum RelativeTimeStyle
{
    /// <summary>The names of the units in full: "in 3 months".</summary>
    Long,

    /// <summary>The abbreviated names of the units: "in 3 mo.".</summary>
    Short,

    /// <summary>The shortest names of the units: "in 3mo".</summary>
    Narrow,
}
#pragma warning restore CA1720
