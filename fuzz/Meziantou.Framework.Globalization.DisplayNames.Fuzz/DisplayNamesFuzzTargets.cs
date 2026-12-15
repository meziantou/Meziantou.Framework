using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Globalization.Fuzz;

/// <summary>The display names: the codes of the languages, regions, scripts and calendars, and the locales of the names.</summary>
public static class DisplayNamesFuzzTargets
{
    private static readonly string[] Locales = ["en", "fr", "de", "ja", "ar", "zh-Hant", "und", "en-GB", "es-419", "sr-Latn"];

    private static readonly string[] Codes =
    [
        "en", "en-GB", "fr_CA", "zh-Hant-TW", "zh-Hans", "iw", "sr-Latn-RS", "en-US-posix", "de-CH-1996", "x-private", "en-u-ca-hebrew", "",
        "-", "en-", "EN-gb", "root", "und", "und-Latn", "GB", "419", "001", "XY", "ZZ", "Cyrl", "Latn", "Qaaa", "gregorian", "Gregorian",
        "islamic-civil", "ethiopic-amete-alem", "abc", "1234",
    ];

    private static readonly string[] Tokens = ["-", "_", "en", "GB", "Latn", "419", "u", "x", "ca", "1996"];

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

    /// <summary>The names of a culture are the names of its language tag.</summary>
    [FuzzTarget("display-name-culture", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetCultureSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Culture(string name)
    {
        CultureInfo culture;
        try
        {
#pragma warning disable MFGS0001 // The target compares the culture with its name: the ICU data of the culture is not used
            culture = CultureInfo.GetCultureInfo(name, predefinedOnly: false);
#pragma warning restore MFGS0001
        }
        catch (CultureNotFoundException)
        {
            return;
        }

        var names = DisplayNames.Get("en");
        if (culture.Name.Length == 0)
        {
            FuzzAssert.Equal(null, names.GetLanguageName(culture), "The invariant culture has a name");
            return;
        }

        string? expected;
        try
        {
            expected = names.GetLanguageName(culture.Name);
        }
        catch (ArgumentException)
        {
            return;
        }

        FuzzAssert.Equal(expected, names.GetLanguageName(culture), $"The culture {culture.Name} and its name differ");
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

    private static IEnumerable<(string Name, byte[] Data)> GetCultureSeeds()
    {
        for (var i = 0; i < Codes.Length; i++)
        {
            yield return FuzzSeed.FromText($"culture-{i}", Codes[i]);
        }
    }
}
