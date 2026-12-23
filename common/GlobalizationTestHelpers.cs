using System.Globalization;

namespace Meziantou.Framework.Globalization.Tests;

/// <summary>The checks that the tests of the Meziantou.Framework.Globalization.* packages share: every package must find the same data for a locale.</summary>
internal static class GlobalizationTestHelpers
{
    private const int MeasuredCalls = 100;
    private const int MaximumAttempts = 20;

    // The languages of the CLDR 49 with a "modern" coverage (cldr-core/coverageLevels.json)
    private const string ModernLanguages = "af ak am ar as az be bg bn bs ca chr cs cv cy da de dsb el en es et eu fa fi fil fr ga gd gl gu ha he hi hr hsb hu hy id ig is it ja jv ka kk km kn ko kok ky lo lt lv mk ml mn mr ms my nb ne nl nn no or pa pcm pl ps pt qu ro ru sd si sk sl so sq sr sv sw ta te th tk tr uk ur uz vi yo yue zh zu";

    // The scripts of these languages that have a lower coverage, and the regions that use them
    private static readonly string[] LocalesWithoutModernCoverage = ["az-Cyrl", "bs-Cyrl", "ha-Arab", "jv-Java", "kok-Latn", "mn-Mong", "ms-Arab", "pa-Arab", "pa-Aran", "pa-PK", "sd-Deva", "sd-IN", "uz-Arab", "uz-AF", "uz-Cyrl"];

    /// <summary>Gets language tags, and the name of the locale whose data each package must use for them.</summary>
    public static TheoryData<string, string> Locales => new()
    {
        { "en-US", "en" },
        { "en-GB", "en-GB" },
        { "zh-TW", "zh-Hant" },
        { "zh-HK", "zh-Hant-HK" },
        { "zh-Hant-MY", "zh-Hant-MY" },
        { "sr-ME", "sr-Latn-ME" },
        { "sr-Cyrl-ME", "sr-Cyrl-ME" },

        // The locales whose data is the one of their parent
        { "nb", "nb" },
        { "nb-NO", "nb" },
        { "nb-SJ", "nb" },
        { "no-NO", "no" },
        { "nn-NO", "nn" },

        // Deprecated codes
        { "iw", "he" },
        { "iw-IL", "he" },
        { "sh", "sr-Latn" },
        { "en-UK", "en-GB" },
        { "EN_uk", "en-GB" },

        // The likely script of the region changes nothing
        { "en-Latn-GB", "en-GB" },
        { "en-Latn-UK", "en-GB" },
        { "es-Latn-MX", "es-MX" },
        { "fr-Latn-CA", "fr-CA" },
        { "pt-Latn-PT", "pt-PT" },
        { "de-Latn-AT", "de-AT" },
        { "ar-Arab-EG", "ar-EG" },

        // The Nastaliq style of the Arabic script, in the names of cultures of macOS
        { "ur-Aran-PK", "ur" },
        { "ur-Aran-IN", "ur-IN" },
        { "fa-Aran-IR", "fa" },
        { "pa-Aran-PK", "und" },

        // Another script than the one of the data
        { "pa-PK", "und" },
        { "pa-Arab", "und" },
        { "uz-AF", "und" },
        { "uz-Cyrl", "und" },
        { "uz-Cyrl-UZ", "und" },
        { "az-Cyrl", "und" },
        { "bs-Cyrl-BA", "und" },
        { "sd-Deva", "und" },
        { "en-Cyrl-GB", "und" },
        { "pa-Guru-PK", "pa-Guru" },

        // The subtags that do not change the data
        { "en-GB-oxendict", "en-GB" },
        { "en-GB-x-private", "en-GB" },
        { "en-GB-u-nu-latn", "en-GB" },
        { "en-Latn-GB-u-" + CreateSubtags(50), "en-GB" },
        { "xx", "und" },
        { "xx-GB", "und" },
    };

    /// <summary>Creates distinct subtags that are valid as variants, as attributes of a Unicode extension and as private subtags.</summary>
    public static string CreateSubtags(int count) => string.Join('-', Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"v{i:D7}")));

    /// <summary>Checks that the cultures of the runtime do not use the root when the CLDR has the data of their language.</summary>
    /// <param name="getLocale">Gets the name of the locale that a package uses for a culture.</param>
    public static void AssertCulturesHaveData(Func<CultureInfo, string> getLocale)
    {
        var languages = ModernLanguages.Split(' ').ToHashSet(StringComparer.Ordinal);
        var count = 0;
        var missing = new List<string>();
#pragma warning disable MFGS0001 // The tests that call this method do not run in invariant globalization mode
        var cultures = CultureInfo.GetCultures(CultureTypes.SpecificCultures);
#pragma warning restore MFGS0001
        foreach (var culture in cultures)
        {
            if (!languages.Contains(culture.Name.Split('-')[0]) || LocalesWithoutModernCoverage.Any(name => culture.Name == name || culture.Name.StartsWith(name + "-", StringComparison.Ordinal)))
                continue;

            count++;
            if (getLocale(culture) is "und")
            {
                missing.Add(culture.Name);
            }
        }

        Assert.Empty(missing);
        Assert.True(count > 200, "The runtime has too few cultures: " + count.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Checks that the calls after the first ones allocate nothing.</summary>
    public static void AssertAllocatesNothing(Action action)
    {
        var allocated = long.MaxValue;
        for (var attempt = 0; attempt < MaximumAttempts && allocated > 0; attempt++)
        {
            allocated = GetAllocatedBytes(action);
        }

        // Another test can remove the entries of the caches between two calls, so one attempt without allocation is enough
        Assert.Equal(0, allocated);
    }

    /// <summary>Gets the number of bytes that a call allocates once the caches have its data.</summary>
    public static long GetAllocatedBytes(Action action)
    {
        action();
        var start = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < MeasuredCalls; i++)
        {
            action();
        }

        return (GC.GetAllocatedBytesForCurrentThread() - start) / MeasuredCalls;
    }
}
