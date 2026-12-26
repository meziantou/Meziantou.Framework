using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Globalization.Fuzz;

/// <summary>The display names: the codes of the languages, regions, scripts, currencies and calendars, and the locales of the names.</summary>
public static class DisplayNamesFuzzTargets
{
    private static readonly string[] Locales = ["en", "fr", "de", "ja", "ar", "zh-Hant", "und", "en-GB", "es-419", "sr-Latn"];

    private static readonly string[] Codes =
    [
        "en", "en-GB", "fr_CA", "zh-Hant-TW", "zh-Hans", "iw", "sr-Latn-RS", "en-US-posix", "de-CH-1996", "x-private", "en-u-ca-hebrew", "",
        "-", "en-", "EN-gb", "root", "und", "und-Latn", "GB", "419", "001", "XY", "ZZ", "Cyrl", "Latn", "Qaaa", "gregorian", "Gregorian",
        "islamic-civil", "ethiopic-amete-alem", "abc", "1234", "de-DE_phoneb",
    ];

    private static readonly string[] CurrencyCodes = ["USD", "eur", "Gbp", "DEM", "XXX", "XAF", "ZZZ", "US", "USDN", "U5D", "", "\u017FEK", "\u212AWD"];

    private static readonly string[] Tokens = ["-", "_", "en", "GB", "Latn", "419", "u", "x", "ca", "1996"];

    // The tags of the unit tests: aliases, likely scripts, other scripts than the one of the data, extensions, and tags that are not well-formed
    private static readonly string[] LocaleTags =
    [
        "en", "EN_us", "en-UK", "en-Latn-GB", "en-GB-oxendict", "en-GB-x-private", "nb-NO", "iw-IL", "sh", "zh-TW", "zh-Hant-MY", "sr-Cyrl-ME", "pa-PK", "ur-Aran-PK", "uz-Cyrl-UZ", "pt-Latn-PT",
        "ar-EG", "ar-EG-u-nu-latn", "en-u-nu-thai", "en-u-nu", "en-US-u-hc-h23-nu-arab", "en-t-fr-u-nu-deva", "en-a-bbb-x-u-nu-thai", "ja-Latn-hepburn-heploc", "art-lojban", "xx", "und", "", "-",
        "en-", "en--US", "en-u-attr0-attr1-attr2-nu-beng", "x-private", "Latn", "root", "en-GB-u-" + string.Join('-', Enumerable.Range(0, 40).Select(i => $"attr{i}")),
    ];

    private static readonly string[] LocaleTokens = ["-", "_", "u", "x", "t", "nu", "ca", "hc", "h23", "latn", "arab", "thai", "en", "UK", "GB", "Latn", "Cyrl", "Hant", "419", "und", "iw", "nb", "gregory"];

    /// <summary>
    /// The input is a byte that picks the locale, the style, the language display and the kind of code, then the code. A name is null or
    /// not empty, it does not depend on the case of the code, and the same arguments give the same name.
    /// </summary>
    [FuzzTarget("display-name", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Name(byte options, string code)
    {
        var style = (DisplayNameStyle)(options % 3);
        var languageDisplay = (LanguageDisplay)(options / 3 % 2);
        var names = DisplayNames.Get(FuzzReader.Pick(Locales, (byte)(options / 24)), style, languageDisplay);
        FuzzAssert.True(ReferenceEquals(names, DisplayNames.Get(names.Locale, style, languageDisplay)), $"{names.Locale} does not give its own names");

        Func<string, string?> getName = (options / 6 % 4) switch
        {
            0 => names.GetLanguageName,
            1 => names.GetRegionName,
            2 => names.GetScriptName,
            _ => names.GetCalendarName,
        };

        // A code that is not well-formed is rejected, whatever its case
        string? name;
        try
        {
            name = getName(code);
        }
        catch (ArgumentException)
        {
            FuzzAssert.True(Throws(getName, ToAsciiCase(code, upper: true)) && Throws(getName, ToAsciiCase(code, upper: false)), $"The case of '{code}' changes whether it is well-formed");
            return;
        }

        var upper = getName(ToAsciiCase(code, upper: true));
        FuzzAssert.True(name is null || name.Length > 0, "The name is empty");
        FuzzAssert.Equal(name, upper, $"The case of '{code}' changes its name");
    }

    /// <summary>
    /// The input is a byte that picks the locale, then the code of a currency. The codes are the ones of three ASCII letters, a name is null or not empty, and it
    /// depends neither on the case of the code nor on the style.
    /// </summary>
    [FuzzTarget("currency-name", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetCurrencySeeds))]
    internal static void CurrencyName(byte options, string code)
    {
        var locale = FuzzReader.Pick(Locales, options);
        var names = DisplayNames.Get(locale);
        if (code.Length != 3 || !code.All(char.IsAsciiLetter))
        {
            FuzzAssert.True(Throws(names.GetCurrencyName, code), $"'{code}' is accepted");
            return;
        }

        var name = names.GetCurrencyName(code);
        FuzzAssert.True(name is null || name.Length > 0, "The name is empty");
        FuzzAssert.Equal(name, names.GetCurrencyName(ToAsciiCase(code, upper: true)), $"The case of '{code}' changes its name");
        FuzzAssert.Equal(name, DisplayNames.Get(locale, DisplayNameStyle.Short).GetCurrencyName(code), $"The style changes the name of '{code}'");
    }

    /// <summary>
    /// The input is the name of a culture. The names of a culture are the names of its language tag, and its language has no name when the tag is
    /// not well-formed, as for the invariant culture.
    /// </summary>
    [FuzzTarget("display-name-culture", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetCultureSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Culture(string name)
    {
        var culture = new NamedCulture(name);
        FuzzAssert.True(ReferenceEquals(DisplayNames.Get(name), DisplayNames.Get(culture)), $"The culture '{name}' and its name do not give the same names");

        var names = DisplayNames.Get("en");
        string? expected;
        try
        {
            expected = names.GetLanguageName(name);
        }
        catch (ArgumentException)
        {
            expected = null;
        }

        FuzzAssert.Equal(expected, names.GetLanguageName(culture), $"The culture '{name}' and its name differ");
    }

    // The codes are ASCII: ToUpperInvariant would change "\u017F" (long s) into "S"
    private static string ToAsciiCase(string code, bool upper)
    {
        return string.Create(code.Length, (code, upper), static (span, state) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var c = state.code[i];
                span[i] = char.IsAsciiLetter(c) ? (state.upper ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c)) : c;
            }
        });
    }

    private static bool Throws(Func<string, string?> getName, string code)
    {
        try
        {
            getName(code);
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    /// <summary>
    /// The input is the language tag of the locale of the names. Every text has a locale, the root when it is not a well-formed tag, and the names do not depend on
    /// the spelling of the tag: its case, its separators and its private subtags change nothing.
    /// </summary>
    [FuzzTarget("display-name-locale", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetLocaleSeeds))]
    [FuzzDictionary(nameof(LocaleTokens))]
    internal static void LocaleTag(string text)
    {
        var names = DisplayNames.Get(text);
        FuzzAssert.True(ReferenceEquals(names, DisplayNames.Get(names.Locale)), $"{names.Locale} does not give its own names");
        FuzzAssert.True(ReferenceEquals(names, DisplayNames.Get(ToAsciiCase(text, upper: true).Replace('-', '_'))), "The case or the separator changes the names");
        FuzzAssert.True(ReferenceEquals(names, DisplayNames.Get(text + "-x-private")), "A private subtag changes the names");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < Codes.Length; i++)
        {
            for (var kind = 0; kind < 4; kind++)
            {
                yield return FuzzSeed.FromText($"code-{i}-{kind}", [(byte)((kind * 6) + (i % 6) + (i % 10 * 24 % 240))], Codes[i]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCurrencySeeds()
    {
        for (var i = 0; i < CurrencyCodes.Length; i++)
        {
            yield return FuzzSeed.FromText($"currency-{i}", [(byte)i], CurrencyCodes[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCultureSeeds()
    {
        for (var i = 0; i < Codes.Length; i++)
        {
            yield return FuzzSeed.FromText($"culture-{i}", Codes[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLocaleSeeds()
    {
        for (var i = 0; i < LocaleTags.Length; i++)
        {
            yield return FuzzSeed.FromText($"locale-{i}", LocaleTags[i]);
        }
    }

    /// <summary>
    /// A culture with any name. The runtime keeps every culture that <see cref="CultureInfo.GetCultureInfo(string)"/> and the constructors create from a name, for
    /// the life of the process, and ICU accepts nearly any name on Linux: a campaign that creates the cultures of its inputs runs out of memory.
    /// </summary>
#pragma warning disable RS0030 // A derived class must call a constructor, and the invariant culture is the one that creates nothing
    private sealed class NamedCulture(string name) : CultureInfo("")
#pragma warning restore RS0030
    {
        public override string Name => name;
    }
}
