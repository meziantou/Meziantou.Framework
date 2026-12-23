namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>The locale of the data of a language tag, and the numbering system of its numbers.</summary>
internal sealed class NumberLocale(CldrLocale dataLocale, string numberingSystem)
{
    public CldrLocale DataLocale { get; } = dataLocale;

    /// <summary>Gets the name of the locale of the data.</summary>
    public string Name => DataLocale.Name;

    public string NumberingSystem { get; } = numberingSystem;
}
