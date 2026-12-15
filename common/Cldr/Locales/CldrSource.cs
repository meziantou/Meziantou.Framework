namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>
/// The CLDR data of the assembly that compiles the shared code: each assembly (the JavaScript engine, a
/// Meziantou.Framework.Globalization.* package) implements the properties with the data it embeds.
/// </summary>
internal static partial class CldrSource
{
    /// <summary>Gets the locale data.</summary>
    public static partial CldrLocaleData Locales { get; }

    /// <summary>Gets the supplemental data.</summary>
    public static partial CldrSupplemental Supplemental { get; }
}
