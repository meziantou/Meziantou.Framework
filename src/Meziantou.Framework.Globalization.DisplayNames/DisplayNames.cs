using System.Collections.Concurrent;
using System.Globalization;
using Meziantou.Framework.Globalization.Cldr;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// Gets the names of languages, regions, scripts, currencies and calendars in a locale ("Allemagne", "British English"), with the data of the Unicode CLDR.
/// Unlike <see cref="CultureInfo.DisplayName"/> and <see cref="RegionInfo.DisplayName"/>, the names are in the locale you choose, not in the UI culture.
/// The instances are immutable and thread-safe.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.DisplayNames.Tests/DisplayNamesTests.cs" ref:region="DisplayNames_Usage" ref:dedent="true">
/// var names = DisplayNames.Get("fr");
/// Assert.Equal("Allemagne", names.GetRegionName("DE"));
/// Assert.Equal("anglais britannique", names.GetLanguageName("en-GB"));
/// Assert.Equal("cyrillique", names.GetScriptName("Cyrl"));
/// Assert.Equal("dollar des États-Unis", names.GetCurrencyName("USD"));
/// Assert.Equal("calendrier hébraïque", names.GetCalendarName("hebrew"));
/// </code>
/// </example>
public sealed class DisplayNames
{
    private static readonly ConcurrentDictionary<(string Locale, DisplayNameStyle Style, LanguageDisplay LanguageDisplay), DisplayNames> Cache = new();

    private readonly DisplayNamesData _data;

    private DisplayNames(CldrLocale locale, DisplayNameStyle style, LanguageDisplay languageDisplay)
    {
        Locale = locale.Name;
        Style = style;
        LanguageDisplay = languageDisplay;
        _data = new DisplayNamesData(locale, isShort: style is not DisplayNameStyle.Long);
    }

    /// <summary>Gets the version of the Unicode CLDR the data comes from.</summary>
    public static string CldrVersion => CldrPackageData.CldrVersion;

    /// <summary>
    /// Gets the name of the locale whose data is used, in the CLDR (<c>fr</c>, <c>en-001</c>, <c>zh-Hant</c>). It is <c>und</c> (the root) when
    /// no locale matches.
    /// </summary>
    public string Locale { get; }

    /// <summary>Gets the length of the names.</summary>
    public DisplayNameStyle Style { get; }

    /// <summary>Gets how the names of the languages show their region and script.</summary>
    public LanguageDisplay LanguageDisplay { get; }

    /// <summary>Gets the display names of a locale.</summary>
    /// <param name="locale">
    /// The locale of the names: a BCP 47 language tag, such as <c>fr</c>, <c>en-AU</c> or <c>zh-TW</c>. The case is ignored, and <c>_</c> is accepted as a
    /// separator. The data comes from the locale or its nearest parent in the CLDR (<c>en-AU</c> uses <c>en-001</c>, <c>zh-TW</c> uses <c>zh-Hant</c>).
    /// </param>
    /// <param name="style">The length of the names.</param>
    /// <param name="languageDisplay">How the names of the languages show their region and script.</param>
    /// <returns>The display names. When no locale matches, they use the data of the root, which has almost no name.</returns>
    public static DisplayNames Get(string locale, DisplayNameStyle style = DisplayNameStyle.Long, LanguageDisplay languageDisplay = LanguageDisplay.Dialect)
    {
        ArgumentNullException.ThrowIfNull(locale);
        if (style is not (DisplayNameStyle.Long or DisplayNameStyle.Short or DisplayNameStyle.Narrow))
            throw new ArgumentOutOfRangeException(nameof(style), style, "The style is not valid.");

        if (languageDisplay is not (LanguageDisplay.Dialect or LanguageDisplay.Standard))
            throw new ArgumentOutOfRangeException(nameof(languageDisplay), languageDisplay, "The language display is not valid.");

        var data = CldrPackageData.FindLocale(locale);
        var key = (data.Name, style, languageDisplay);
        return Cache.TryGetValue(key, out var names) ? names : Cache.GetOrAdd(key, static (key, data) => new DisplayNames(data, key.Style, key.LanguageDisplay), data);
    }

    /// <summary>Gets the display names of a culture.</summary>
    /// <param name="culture">The culture of the names. The invariant culture has no language: the names are the ones of the root, which has almost no name.</param>
    /// <param name="style">The length of the names.</param>
    /// <param name="languageDisplay">How the names of the languages show their region and script.</param>
    /// <returns>The display names.</returns>
    public static DisplayNames Get(CultureInfo culture, DisplayNameStyle style = DisplayNameStyle.Long, LanguageDisplay languageDisplay = LanguageDisplay.Dialect)
    {
        ArgumentNullException.ThrowIfNull(culture);

        return Get(culture.Name, style, languageDisplay);
    }

    /// <summary>Gets the name of a language, with its script, region and variants (<c>en-GB</c> is "British English" or "English (United Kingdom)").</summary>
    /// <param name="languageTag">
    /// A BCP 47 language tag, such as <c>fr</c>, <c>en-GB</c> or <c>zh-Hant-TW</c>. The case is ignored, <c>_</c> is accepted as a separator, the deprecated
    /// codes are replaced (<c>iw</c> is <c>he</c>, <c>art-lojban</c> is <c>jbo</c>), and the extensions are ignored.
    /// </param>
    /// <returns>The name, or <see langword="null"/> when the CLDR has no name for one of the subtags.</returns>
    /// <exception cref="ArgumentException"><paramref name="languageTag"/> is not a well-formed language tag.</exception>
    public string? GetLanguageName(string languageTag)
    {
        ArgumentNullException.ThrowIfNull(languageTag);

        // The whole tag must be well-formed, its extensions included; the language id is canonicalized (the aliases of
        // the language, the region, the script and the variants, such as "art-lojban" -> "jbo"), and the extensions are ignored
        if (LanguageTag.Parse(languageTag.Replace('_', '-')) is not { } tag)
            throw new ArgumentException("The language tag is not well-formed: " + languageTag, nameof(languageTag));

        LocaleCanonicalizer.CanonicalizeLanguageId(tag, transformed: false);
        return _data.GetLocaleDisplayName(tag.Language, tag.Script, tag.Region, [.. tag.Variants], LanguageDisplay is LanguageDisplay.Dialect, substitute: false);
    }

    /// <summary>Gets the name of the language of a culture (<c>en-GB</c> is "British English" or "English (United Kingdom)").</summary>
    /// <param name="culture">The culture.</param>
    /// <returns>The name, or <see langword="null"/> when the CLDR has no name for one of the subtags or when the culture is the invariant culture.</returns>
    public string? GetLanguageName(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        if (culture.Name.Length == 0)
            return null;

        return LanguageTag.Parse(culture.Name.Replace('_', '-')) is not null ? GetLanguageName(culture.Name) : null;
    }

    /// <summary>Gets the name of a region (<c>FR</c> is "France", <c>419</c> is "Latin America").</summary>
    /// <param name="regionCode">An ISO 3166-1 alpha-2 code or a UN M49 code of three digits. The case is ignored.</param>
    /// <returns>The name, or <see langword="null"/> when the CLDR has none.</returns>
    /// <exception cref="ArgumentException"><paramref name="regionCode"/> is not two letters or three digits.</exception>
    public string? GetRegionName(string regionCode)
    {
        ArgumentNullException.ThrowIfNull(regionCode);
        if (!((regionCode.Length == 2 && char.IsAsciiLetter(regionCode[0]) && char.IsAsciiLetter(regionCode[1])) ||
              (regionCode.Length == 3 && char.IsAsciiDigit(regionCode[0]) && char.IsAsciiDigit(regionCode[1]) && char.IsAsciiDigit(regionCode[2]))))
        {
            throw new ArgumentException("The region code is not two letters or three digits: " + regionCode, nameof(regionCode));
        }

        return _data.GetRegionName(regionCode.ToUpperInvariant());
    }

    /// <summary>Gets the name of a script (<c>Cyrl</c> is "Cyrillic").</summary>
    /// <param name="scriptCode">An ISO 15924 code of four letters. The case is ignored.</param>
    /// <returns>The name, or <see langword="null"/> when the CLDR has none.</returns>
    /// <exception cref="ArgumentException"><paramref name="scriptCode"/> is not four letters.</exception>
    public string? GetScriptName(string scriptCode)
    {
        ArgumentNullException.ThrowIfNull(scriptCode);
        if (scriptCode.Length != 4 || !scriptCode.All(char.IsAsciiLetter))
            throw new ArgumentException("The script code is not four letters: " + scriptCode, nameof(scriptCode));

        return _data.GetScriptName(string.Concat(scriptCode[..1].ToUpperInvariant(), scriptCode[1..].ToLowerInvariant()));
    }

    /// <summary>Gets the name of a currency (<c>USD</c> is "US Dollar"). It does not depend on <see cref="Style"/>.</summary>
    /// <param name="currencyCode">An ISO 4217 code of three letters. The case is ignored. The CLDR also has the names of many currencies that are no longer in use.</param>
    /// <returns>The name, or <see langword="null"/> when the CLDR has none.</returns>
    /// <exception cref="ArgumentException"><paramref name="currencyCode"/> is not three letters.</exception>
    public string? GetCurrencyName(string currencyCode)
    {
        ArgumentNullException.ThrowIfNull(currencyCode);
        if (currencyCode.Length != 3 || !currencyCode.All(char.IsAsciiLetter))
            throw new ArgumentException("The currency code is not three letters: " + currencyCode, nameof(currencyCode));

        return _data.GetCurrencyName(currencyCode.ToUpperInvariant());
    }

    /// <summary>Gets the name of a calendar (<c>gregory</c> is "Gregorian Calendar").</summary>
    /// <param name="calendar">
    /// A calendar identifier of BCP 47, such as <c>gregory</c>, <c>hebrew</c> or <c>islamic-umalqura</c>. The case is ignored, and the identifiers of the CLDR
    /// (<c>gregorian</c>, <c>ethiopic-amete-alem</c>) are accepted.
    /// </param>
    /// <returns>The name, or <see langword="null"/> when the CLDR has none.</returns>
    /// <exception cref="ArgumentException"><paramref name="calendar"/> is not a well-formed calendar identifier.</exception>
    public string? GetCalendarName(string calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        var code = calendar.ToLowerInvariant() switch
        {
            "gregorian" => "gregory",
            "ethiopic-amete-alem" => "ethioaa",
            "islamicc" => "islamic-civil",
            var value => value,
        };

        if (code.Split('-').Any(part => part.Length is < 3 or > 8 || !part.All(char.IsAsciiLetterOrDigit)))
            throw new ArgumentException("The calendar identifier is not well-formed: " + calendar, nameof(calendar));

        return _data.GetCalendarName(code);
    }
}
