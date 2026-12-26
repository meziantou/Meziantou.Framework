using System.Globalization;
using Meziantou.Xunit;

namespace Meziantou.Framework.Globalization.Tests;

public sealed class CompactNumberFormatterTests
{
    public static TheoryData<string, CompactDisplay> DifferentialCases
    {
        get
        {
            var data = new TheoryData<string, CompactDisplay>();
            foreach (var locale in new[] { "en", "en-IN", "fr", "de", "ru", "ar", "ja", "zh", "ko", "hi", "es", "pt", "sw" })
            {
                data.Add(locale, CompactDisplay.Short);
                data.Add(locale, CompactDisplay.Long);
            }

            return data;
        }
    }

    [Fact]
    public void Usage()
    {
        #region CompactNumberFormatter_Usage
        var formatter = CompactNumberFormatter.Get("en");
        Assert.Equal("1.2K", formatter.Format(1234));
        Assert.Equal("15M", formatter.Format(15_300_000));

        var german = CompactNumberFormatter.Get("de", CompactDisplay.Long);
        Assert.Equal("1,2 Millionen", german.Format(1_234_567));
        #endregion
    }

    [Fact]
    public void Digits()
    {
        var formatter = CompactNumberFormatter.Get("en", digits: new NumberDigits { MaximumFractionDigits = 2 });
        Assert.Equal("1.23K", formatter.Format(1234));
        Assert.Equal("12", formatter.Format(12));
        Assert.Equal("0.12", formatter.Format(0.1234));
        Assert.Equal("-1.5M", CompactNumberFormatter.Get("en").Format(-1_500_000m));
    }

    [Theory]
    [MemberData(nameof(DifferentialCases))]
    public void Format_SameAsIntlNumberFormat(string locale, CompactDisplay display)
    {
        var formatter = CompactNumberFormatter.Get(locale, display);
        var displayName = display is CompactDisplay.Long ? "long" : "short";
        foreach (var value in new[] { 0, 1, 12, 999, 1000, 1234, 15_300, 123_456, 1_000_000, 2_500_000, 1.2e9, 7.5e12, -4321, 1e16 })
        {
            var jsValue = value.ToString("R", CultureInfo.InvariantCulture);
            var expected = IntlOracle.Evaluate($"new Intl.NumberFormat('{locale}', {{ notation: 'compact', compactDisplay: '{displayName}' }}).format({jsValue})");
            Assert.Equal(expected, formatter.Format(value));
        }
    }

    [Fact(DisableParallelization = true)] // The cache is shared by all the tests
    public void Get()
    {
        var formatter = CompactNumberFormatter.Get(CultureInfo.InvariantCulture, CompactDisplay.Long);
        Assert.Equal("und", formatter.Locale);
        Assert.Equal(CompactDisplay.Long, formatter.Display);
        Assert.Null(formatter.Digits);
        Assert.Same(CompactNumberFormatter.Get("fr-FR"), CompactNumberFormatter.Get("fr"));
        Assert.Equal(IcuTexts.CldrVersion, CompactNumberFormatter.CldrVersion);
        Assert.Throws<ArgumentNullException>(() => CompactNumberFormatter.Get((string)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => CompactNumberFormatter.Get("en", (CompactDisplay)2));
        Assert.Throws<ArgumentOutOfRangeException>(() => CompactNumberFormatter.Get("en", digits: new NumberDigits { MaximumFractionDigits = 101 }));
    }

    [Theory]
    [MemberData(nameof(GlobalizationTestHelpers.Locales), MemberType = typeof(GlobalizationTestHelpers))]
    public void Get_FindsTheDataOfTheLocale(string locale, string expected)
    {
        Assert.Equal(expected, CompactNumberFormatter.Get(locale).Locale);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Get_CulturesHaveData()
    {
        GlobalizationTestHelpers.AssertCulturesHaveData(culture => CompactNumberFormatter.Get(culture).Locale);
    }

    [Fact]
    public void Get_AllocatesNothing()
    {
        GlobalizationTestHelpers.AssertAllocatesNothing(() => CompactNumberFormatter.Get("en-US", CompactDisplay.Long));
    }

    [Fact(DisableParallelization = true)] // The cache is shared by all the tests
    public void Get_MoreArgumentsThanTheCacheKeeps()
    {
        var formatter = CompactNumberFormatter.Get("en-AU");
        foreach (var locale in new[] { "en", "fr", "ar-EG", "en-u-nu-thai", "ja", "ru", "de", "es", "it", "pl", "sv", "tr", "uk" })
        {
            for (var digits = 0; digits <= 100; digits++)
            {
                Assert.Equal(digits, CompactNumberFormatter.Get(locale, digits: new NumberDigits { MinimumFractionDigits = digits }).Digits!.MinimumFractionDigits);
            }
        }

        Assert.NotSame(formatter, CompactNumberFormatter.Get("en-AU"));
        Assert.Equal(formatter.Format(12345), CompactNumberFormatter.Get("en-AU").Format(12345));
    }
}
