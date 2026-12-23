using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Globalization.Fuzz;

/// <summary>The locales: the parsing and the canonicalization of the language tags, and the conventions of the locales.</summary>
public static class LocaleFuzzTargets
{
    private static readonly string[] Tags =
    [
        "en", "en-US", "fr-FR", "ar-SA", "zh-TW", "zh-Hant-TW", "iw_il", "EN-latn-us-U-CA-GREGORY", "en-US-u-fw-mon-hc-h23", "und", "und-Arab",
        "mo", "sh", "no", "en-GB-u-rg-uszzzz", "fr-u-sd-cazzzz", "sl-rozaj-biske-1994", "en-a-bbb-x-private", "de-t-en-us", "x-private", "", "e",
        "en--US", "en-US-", "i-klingon", "en-a-b", "root", "en-u-ca", "art-lojban", "zh-min-nan", "es-419", "sr-Latn-RS",
        "en-" + string.Join('-', Enumerable.Range(0, 40).Select(i => $"vari{1000 + i}")), "en-u-" + string.Join('-', Enumerable.Range(0, 40).Select(i => $"attr{i}")),
    ];

    private static readonly string[] Tokens = ["-", "_", "u", "t", "x", "ca", "hc", "fw", "nu", "rg", "sd", "Latn", "Hant", "US", "419", "und", "gregory", "h23", "mon"];

    /// <summary>
    /// The input is a language tag. A well-formed tag gives a locale whose name is canonical (parsing it again gives the same name), whose
    /// maximized and minimized forms are stable, and whose conventions are in range; another tag is rejected by Get and TryGet.
    /// </summary>
    [FuzzTarget("locale-tag", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Tag(string text)
    {
        if (!Locale.TryGet(text, out var locale))
        {
            try
            {
                _ = Locale.Get(text);
                FuzzAssert.Fail("Get accepts a tag that TryGet rejects");
            }
            catch (ArgumentException)
            {
            }

            return;
        }

        FuzzAssert.Equal(locale.Name, Locale.Get(locale.Name).Name, "The name is not canonical");
        FuzzAssert.True(locale.Name.StartsWith(locale.BaseName, StringComparison.Ordinal), "The base name is not a prefix of the name");
        FuzzAssert.Equal(locale.Name, locale.ToString(), "ToString differs from the name");

        var maximized = locale.Maximize();
        FuzzAssert.Equal(maximized.Name, maximized.Maximize().Name, "Maximize is not idempotent");
        var minimized = locale.Minimize();
        FuzzAssert.Equal(minimized.Name, minimized.Minimize().Name, "Minimize is not idempotent");

        FuzzAssert.True(Enum.IsDefined(locale.FirstDayOfWeek), "The first day is not a day");
        FuzzAssert.True(locale.MinimalDaysInFirstWeek is >= 1 and <= 7, "The minimal days are out of range");
        FuzzAssert.True(locale.Weekend.Count is >= 1 and <= 7, "The weekend is empty");
        FuzzAssert.True(locale.Weekend.Distinct().Count() == locale.Weekend.Count, "A day of the weekend is repeated");
        FuzzAssert.True(Enum.IsDefined(locale.HourCycle), "The hour cycle is not defined");
        FuzzAssert.True(locale.Calendars.Count > 0, "There is no calendar");
        FuzzAssert.True(locale.NumberingSystem.Length > 0, "There is no numbering system");
        FuzzAssert.True(locale.TimeZones.SequenceEqual(locale.TimeZones.Order(StringComparer.Ordinal)), "The time zones are not sorted");
        FuzzAssert.True(locale.Region is not null || locale.TimeZones.Count == 0, "A locale without region has time zones");
        _ = locale.IsRightToLeft;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < Tags.Length; i++)
        {
            yield return FuzzSeed.FromText($"tag-{i}", Tags[i]);
        }
    }
}
