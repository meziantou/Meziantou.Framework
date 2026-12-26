using System.Globalization;
using Meziantou.Xunit;

namespace Meziantou.Framework.Globalization.Tests;

public sealed class DisplayNamesTests
{
    [Fact]
    public void Usage()
    {
        #region DisplayNames_Usage
        var names = DisplayNames.Get("fr");
        Assert.Equal("Allemagne", names.GetRegionName("DE"));
        Assert.Equal("anglais britannique", names.GetLanguageName("en-GB"));
        Assert.Equal("cyrillique", names.GetScriptName("Cyrl"));
        Assert.Equal("dollar des États-Unis", names.GetCurrencyName("USD"));
        Assert.Equal("calendrier hébraïque", names.GetCalendarName("hebrew"));
        #endregion
    }

    [Fact]
    public void LanguageDisplayAndStyle()
    {
        #region DisplayNames_Options
        Assert.Equal("British English", DisplayNames.Get("en").GetLanguageName("en-GB"));
        Assert.Equal("English (United Kingdom)", DisplayNames.Get("en", languageDisplay: LanguageDisplay.Standard).GetLanguageName("en-GB"));
        Assert.Equal("United Kingdom", DisplayNames.Get("en").GetRegionName("GB"));
        Assert.Equal("UK", DisplayNames.Get("en", DisplayNameStyle.Short).GetRegionName("GB"));
        #endregion
    }

    [Fact]
    public void MissingNames()
    {
        #region DisplayNames_Missing
        var names = DisplayNames.Get("en");
        Assert.Null(names.GetRegionName("XY"));
        Assert.Null(names.GetLanguageName("en-XY"));
        Assert.Equal("XY", names.GetRegionName("XY") ?? "XY");
        #endregion
    }

    [Theory]
    [InlineData("en", "fr", "French")]
    [InlineData("en", "FR_ca", "Canadian French")]
    [InlineData("en", "zh-Hant-TW", "Chinese (Traditional, Taiwan)")]
    [InlineData("en", "zh-Hans", "Simplified Chinese")]
    [InlineData("en", "sr-Latn", "Serbian (Latin)")]
    [InlineData("en", "iw", "Hebrew")]
    [InlineData("en", "en-u-ca-gregory", "English")]
    [InlineData("en", "ca-ES-valencia", "Catalan (Spain, Valencian)")]
    [InlineData("en", "und", "Unknown language")]
    [InlineData("ja", "en", "英語")]
    [InlineData("zh", "en-US", "美国英语")]
    [InlineData("de", "en-US", "Englisch (Vereinigte Staaten)")]
    [InlineData("en", "xyz", null)]
    [InlineData("en", "art-lojban", "Lojban")]
    [InlineData("en", "jbo", "Lojban")]
    public void GetLanguageName(string locale, string languageTag, string? expected)
    {
        Assert.Equal(expected, DisplayNames.Get(locale).GetLanguageName(languageTag));
    }

    [Theory]
    [InlineData("en", "us", "United States")]
    [InlineData("en", "419", "Latin America")]
    [InlineData("en", "001", "world")]
    [InlineData("en", "UK", "United Kingdom")]
    [InlineData("es", "US", "Estados Unidos")]
    [InlineData("en", "ZZ", "Unknown Region")]
    [InlineData("en", "999", null)]
    public void GetRegionName(string locale, string region, string? expected)
    {
        Assert.Equal(expected, DisplayNames.Get(locale).GetRegionName(region));
    }

    [Theory]
    [InlineData("en", "latn", "Latin")]
    [InlineData("en", "HANS", "Simplified")]
    [InlineData("en", "Xxxx", null)]
    public void GetScriptName(string locale, string script, string? expected)
    {
        Assert.Equal(expected, DisplayNames.Get(locale).GetScriptName(script));
    }

    [Theory]
    [InlineData("en", "USD", "US Dollar")]
    [InlineData("en", "usd", "US Dollar")]
    [InlineData("en", "DEM", "German Mark")]
    [InlineData("en", "XXX", "Unknown Currency")]
    [InlineData("en", "ZZZ", null)]
    [InlineData("ja", "JPY", "日本円")]
    [InlineData("de", "BYN", "Weißrussischer Rubel")]
    [InlineData("de-CH", "BYN", "Weissrussischer Rubel")]
    [InlineData("de-CH", "USD", "US-Dollar")]
    [InlineData("und", "USD", null)]
    public void GetCurrencyName(string locale, string currency, string? expected)
    {
        Assert.Equal(expected, DisplayNames.Get(locale).GetCurrencyName(currency));
        Assert.Equal(expected, DisplayNames.Get(locale, DisplayNameStyle.Narrow).GetCurrencyName(currency));
    }

    [Theory]
    [InlineData("en", "gregory", "Gregorian Calendar")]
    [InlineData("en", "Gregorian", "Gregorian Calendar")]
    [InlineData("en", "islamic-umalqura", "Hijri Calendar (Umm al-Qura)")]
    [InlineData("en", "ethiopic-amete-alem", "Ethiopic Amete Alem Calendar")]
    [InlineData("en", "abcdef", null)]
    public void GetCalendarName(string locale, string calendar, string? expected)
    {
        Assert.Equal(expected, DisplayNames.Get(locale).GetCalendarName(calendar));
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("en-AU", "en-AU")]
    [InlineData("fr-FR", "fr")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("xx", "und")]
    public void Get_Locale(string locale, string expected)
    {
        Assert.Equal(expected, DisplayNames.Get(locale).Locale);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Get_Culture()
    {
#pragma warning disable MFGS0001 // The test does not run in invariant globalization mode
        var culture = CultureInfo.GetCultureInfo("de-CH", predefinedOnly: false);
#pragma warning restore MFGS0001
        var names = DisplayNames.Get(culture, DisplayNameStyle.Short, LanguageDisplay.Standard);
        Assert.Equal("de-CH", names.Locale);
        Assert.Equal(DisplayNameStyle.Short, names.Style);
        Assert.Equal(LanguageDisplay.Standard, names.LanguageDisplay);
        Assert.Equal("Deutsch (Schweiz)", names.GetLanguageName(culture));
        Assert.Null(names.GetLanguageName(CultureInfo.InvariantCulture));
        Assert.Equal("und", DisplayNames.Get(CultureInfo.InvariantCulture).Locale);
        Assert.Same(DisplayNames.Get("de-CH", DisplayNameStyle.Short, LanguageDisplay.Standard), names);
    }

    [Fact]
    public void InvalidArguments()
    {
        var names = DisplayNames.Get("en");
        Assert.Throws<ArgumentNullException>(() => DisplayNames.Get((string)null!));
        Assert.Throws<ArgumentNullException>(() => DisplayNames.Get((CultureInfo)null!));
        Assert.Throws<ArgumentException>(() => DisplayNames.Get("en").GetLanguageName("en-u"));
        Assert.Throws<ArgumentException>(() => DisplayNames.Get("en").GetLanguageName("en-x-!"));
        Assert.Throws<ArgumentOutOfRangeException>(() => DisplayNames.Get("en", (DisplayNameStyle)3));
        Assert.Throws<ArgumentOutOfRangeException>(() => DisplayNames.Get("en", languageDisplay: (LanguageDisplay)2));
        Assert.Throws<ArgumentException>(() => names.GetLanguageName(""));
        Assert.Throws<ArgumentException>(() => names.GetLanguageName("e"));
        Assert.Throws<ArgumentException>(() => names.GetRegionName("F"));
        Assert.Throws<ArgumentException>(() => names.GetRegionName("12"));
        Assert.Throws<ArgumentException>(() => names.GetScriptName("Lat1"));
        Assert.Throws<ArgumentException>(() => names.GetCurrencyName(""));
        Assert.Throws<ArgumentException>(() => names.GetCurrencyName("US"));
        Assert.Throws<ArgumentException>(() => names.GetCurrencyName("USDN"));
        Assert.Throws<ArgumentException>(() => names.GetCurrencyName("U5D"));
        Assert.Throws<ArgumentException>(() => names.GetCurrencyName("\u017FEK"));
        Assert.Throws<ArgumentException>(() => names.GetCalendarName("ab"));
        Assert.Throws<ArgumentException>(() => names.GetCalendarName(""));
        Assert.Throws<ArgumentNullException>(() => names.GetLanguageName((string)null!));
        Assert.Throws<ArgumentNullException>(() => names.GetLanguageName((CultureInfo)null!));
        Assert.Throws<ArgumentNullException>(() => names.GetRegionName(null!));
        Assert.Throws<ArgumentNullException>(() => names.GetScriptName(null!));
        Assert.Throws<ArgumentNullException>(() => names.GetCurrencyName(null!));
        Assert.Throws<ArgumentNullException>(() => names.GetCalendarName(null!));
    }

    [Fact]
    public void CldrVersion()
    {
        Assert.Equal(IcuTexts.CldrVersion, DisplayNames.CldrVersion);
    }

    [Fact]
    public void Names_SameAsIcu()
    {
        IcuTexts.AssertSameTexts(DisplayNames.CldrVersion, (locale, parts) => parts[0] switch
        {
            "language" => DisplayNames.Get(locale, languageDisplay: Enum.Parse<LanguageDisplay>(parts[1], ignoreCase: true)).GetLanguageName(parts[2]),
            "region" => DisplayNames.Get(locale).GetRegionName(parts[1]),
            "script" => DisplayNames.Get(locale).GetScriptName(parts[1]),
            "currency" => DisplayNames.Get(locale).GetCurrencyName(parts[1]),
            _ => throw new InvalidOperationException("Unknown case: " + parts[0]),
        },
        [
            new("ICU has no data for Coptic", difference => difference.Locale is "cop" or "cop-EG"),
            new("ICU has no data for polytonic Greek", difference => difference.Locale is "el-polyton"),
            new("ICU uses the Latin script of sr-ME, whatever the script of the tag", difference => difference is { Locale: "sr-Cyrl-ME", Case: ["currency", _] }),
            new("ICU gives the code when the locale has no name, the package gives null", difference => difference.Actual is "<null>" && difference.Expected.StartsWith(difference.Case[^1].Split('-')[0], StringComparison.Ordinal)),
        ]);
    }

    [Theory]
    [MemberData(nameof(GlobalizationTestHelpers.Locales), MemberType = typeof(GlobalizationTestHelpers))]
    public void Get_FindsTheDataOfTheLocale(string locale, string expected)
    {
        Assert.Equal(expected, DisplayNames.Get(locale).Locale);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Get_CulturesHaveData()
    {
        GlobalizationTestHelpers.AssertCulturesHaveData(culture => DisplayNames.Get(culture).Locale);
    }

    [Fact]
    public void Get_NorwegianBokmal()
    {
        Assert.Equal("Tyskland", DisplayNames.Get("nb-NO").GetRegionName("DE"));
    }

    [Fact]
    public void Get_AllocatesNothing()
    {
        GlobalizationTestHelpers.AssertAllocatesNothing(() => DisplayNames.Get("en-US", DisplayNameStyle.Short, LanguageDisplay.Standard));
    }
}
