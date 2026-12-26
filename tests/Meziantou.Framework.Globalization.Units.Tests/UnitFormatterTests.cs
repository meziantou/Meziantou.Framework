using System.Globalization;
using Meziantou.Framework.Globalization.Cldr;
using Meziantou.Xunit;

namespace Meziantou.Framework.Globalization.Tests;

public sealed class UnitFormatterTests
{
    public static TheoryData<string, string, UnitDisplay> DifferentialCases
    {
        get
        {
            var data = new TheoryData<string, string, UnitDisplay>();
            foreach (var locale in new[] { "en", "fr", "de", "ru", "ar", "ar-EG", "ja", "zh-TW", "hi", "pl", "es-419", "pt-PT", "he", "cy" })
            {
                foreach (var unit in new[] { "kilometer-per-hour", "kilogram", "byte", "celsius", "percent", "day", "liter-per-kilometer" })
                {
                    foreach (var display in new[] { UnitDisplay.Short, UnitDisplay.Long, UnitDisplay.Narrow })
                    {
                        data.Add(locale, unit, display);
                    }
                }
            }

            return data;
        }
    }

    [Fact]
    public void Usage()
    {
        #region UnitFormatter_Usage
        var speed = UnitFormatter.Get("en", "kilometer-per-hour");
        Assert.Equal("42.5 km/h", speed.Format(42.5));

        var weight = UnitFormatter.Get("fr", "kilogram", UnitDisplay.Long);
        Assert.Equal("1\u00A0kilogramme", weight.Format(1)); // a no-break space
        Assert.Equal("3\u00A0kilogrammes", weight.Format(3));
        #endregion
    }

    [Fact]
    public void PluralForms()
    {
        #region UnitFormatter_PluralForms
        var days = UnitFormatter.Get("ru", "day", UnitDisplay.Long);
        Assert.Equal("1 день", days.Format(1));
        Assert.Equal("3 дня", days.Format(3));
        Assert.Equal("5 дней", days.Format(5));
        Assert.Equal("1,5 дня", days.Format(1.5));
        #endregion
    }

    [Fact]
    public void Patterns()
    {
        #region UnitFormatter_Patterns
        var days = UnitFormatter.Get("ru", "day", UnitDisplay.Long);
        Assert.Equal("{0} день", days.GetPattern(PluralCategory.One));
        Assert.Equal("{0} дня", days.GetPattern(PluralCategory.Few));
        Assert.Equal("{0} дней", days.GetPattern(PluralCategory.Many));
        #endregion

        Assert.Equal("{0} km/h", UnitFormatter.Get("en", "kilometer-per-hour").GetPattern(PluralCategory.Other));
        Assert.Equal("{0} kilometer per hour", UnitFormatter.Get("en", "kilometer-per-hour", UnitDisplay.Long).GetPattern(PluralCategory.One));
        Assert.Equal("{0} L/km", UnitFormatter.Get("en", "liter-per-kilometer").GetPattern(PluralCategory.Other));

        // English has no form for 2, and Arabic writes it without a number
        Assert.Equal("{0} days", UnitFormatter.Get("en", "day", UnitDisplay.Long).GetPattern(PluralCategory.Two));
        Assert.Equal("يومان", UnitFormatter.Get("ar", "day", UnitDisplay.Long).GetPattern(PluralCategory.Two));

        // The percent has a symbol, whose place depends on the locale, or a name
        Assert.Equal("{0}%", UnitFormatter.Get("en", "percent").GetPattern(PluralCategory.One));
        Assert.Equal("{0} percent", UnitFormatter.Get("en", "percent", UnitDisplay.Long).GetPattern(PluralCategory.One));
        Assert.Equal("%{0}", UnitFormatter.Get("tr", "percent").GetPattern(PluralCategory.Other));
        Assert.Equal("-%5", UnitFormatter.Get("tr", "percent").Format(-5));
    }

    [Fact]
    public void DigitsAndRanges()
    {
        #region UnitFormatter_Digits
        var size = UnitFormatter.Get("en", "megabyte", digits: new NumberDigits { MaximumFractionDigits = 1 });
        Assert.Equal("1.3 MB", size.Format(1.25));
        Assert.Equal("1,234.6 MB", size.Format(1234.56m));

        var distance = UnitFormatter.Get("en", "kilometer");
        Assert.Equal("3–5 km", distance.FormatRange(3, 5));
        #endregion
    }

    [Fact]
    public void NumberingSystems()
    {
        #region UnitFormatter_Locale
        // The data of the nearest locale of the CLDR
        Assert.Equal("fr", UnitFormatter.Get("fr-FR", "meter").Locale);
        Assert.Equal("und", UnitFormatter.Get("tlh", "meter").Locale);

        // The digits of the locale, or of the "nu" keyword
        Assert.Equal("arab", UnitFormatter.Get("ar-EG", "meter").NumberingSystem);
        Assert.Equal("latn", UnitFormatter.Get("ar-EG-u-nu-latn", "meter").NumberingSystem);
        #endregion

        Assert.Equal("\u0663 \u0623\u0645\u062A\u0627\u0631", UnitFormatter.Get("ar-EG", "meter").Format(3));
        Assert.Equal("3 \u0623\u0645\u062A\u0627\u0631", UnitFormatter.Get("ar-EG-u-nu-latn", "meter").Format(3));
        Assert.Equal("deva", UnitFormatter.Get("hi-u-nu-deva", "meter").NumberingSystem);
        Assert.Equal("latn", UnitFormatter.Get("en-u-nu-xxxx", "meter").NumberingSystem);
    }

    [Fact]
    public void Values()
    {
        var formatter = UnitFormatter.Get("en", "meter");
        Assert.Equal("0.1 m", formatter.Format(0.1));
        Assert.Equal("-0 m", formatter.Format(-0.0));
        Assert.Equal("1,234.568 m", formatter.Format(1234.5678));
        Assert.Equal("9,223,372,036,854,775,807 m", formatter.Format(long.MaxValue));
        Assert.Equal("-79,228,162,514,264,337,593,543,950,335 m", formatter.Format(decimal.MinValue));
        Assert.Equal("0.001 m", formatter.Format(0.0010m));
        Assert.Equal("∞ m", formatter.Format(double.PositiveInfinity));
        Assert.Equal("NaN m", formatter.Format(double.NaN));
        Assert.Equal("1,000 m", formatter.Format(1000L));
    }

    [Theory]
    [MemberData(nameof(DifferentialCases))]
    public void Format_SameAsIntlNumberFormat(string locale, string unit, UnitDisplay display)
    {
        var formatter = UnitFormatter.Get(locale, unit, display);
        var displayName = display.ToString().ToLowerInvariant();
        foreach (var value in new[] { 0, 1, 2, 3, 5, 11, 21, 101, 1.5, -2, 1234567.891 })
        {
            var jsValue = value.ToString("R", CultureInfo.InvariantCulture);
            var expected = IntlOracle.Evaluate($"new Intl.NumberFormat('{locale}', {{ style: 'unit', unit: '{unit}', unitDisplay: '{displayName}' }}).format({jsValue})");
            Assert.Equal(expected, formatter.Format(value));
        }

        var expectedRange = IntlOracle.Evaluate($"new Intl.NumberFormat('{locale}', {{ style: 'unit', unit: '{unit}', unitDisplay: '{displayName}' }}).formatRange(1, 5)");
        Assert.Equal(expectedRange, formatter.FormatRange(1, 5));
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("en-AU", "en-AU")]
    [InlineData("fr-FR", "fr")]
    [InlineData("xx", "und")]
    public void Get_Locale(string locale, string expected)
    {
        Assert.Equal(expected, UnitFormatter.Get(locale, "meter").Locale);
    }

    [Fact(DisableParallelization = true)] // The cache is shared by all the tests
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Get_Culture()
    {
#pragma warning disable MFGS0001 // The test does not run in invariant globalization mode
        var culture = CultureInfo.GetCultureInfo("de-CH", predefinedOnly: false);
#pragma warning restore MFGS0001
        var digits = new NumberDigits { MinimumFractionDigits = 2 };
        var formatter = UnitFormatter.Get(culture, "Liter", UnitDisplay.Long, digits);
        Assert.Equal("de-CH", formatter.Locale);
        Assert.Equal("liter", formatter.Unit);
        Assert.Equal(UnitDisplay.Long, formatter.Display);
        Assert.Equal(digits, formatter.Digits);
        Assert.Equal("2.00 Liter", formatter.Format(2));
        Assert.Same(UnitFormatter.Get("de-CH", "liter", UnitDisplay.Long, new NumberDigits { MinimumFractionDigits = 2 }), formatter);
        Assert.Equal("und", UnitFormatter.Get(CultureInfo.InvariantCulture, "meter").Locale);
    }

    [Fact]
    public void SupportedUnits()
    {
        Assert.Contains("kilometer", UnitFormatter.SupportedUnits);
        Assert.Equal(45, UnitFormatter.SupportedUnits.Count);
        Assert.Equal(IcuTexts.CldrVersion, UnitFormatter.CldrVersion);
    }

    [Fact]
    public void InvalidArguments()
    {
        Assert.Throws<ArgumentNullException>(() => UnitFormatter.Get((string)null!, "meter"));
        Assert.Throws<ArgumentNullException>(() => UnitFormatter.Get((CultureInfo)null!, "meter"));
        Assert.Throws<ArgumentNullException>(() => UnitFormatter.Get("en", null!));
        Assert.Throws<ArgumentException>(() => UnitFormatter.Get("en", "parsec"));
        Assert.Throws<ArgumentException>(() => UnitFormatter.Get("en", "meter-per-second-per-second"));
        Assert.Throws<ArgumentException>(() => UnitFormatter.Get("en", ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnitFormatter.Get("en", "meter", (UnitDisplay)3));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnitFormatter.Get("en", "meter", digits: new NumberDigits { MinimumIntegerDigits = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnitFormatter.Get("en", "meter", digits: new NumberDigits { MinimumFractionDigits = 3, MaximumFractionDigits = 2 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnitFormatter.Get("en", "meter", digits: new NumberDigits { MaximumSignificantDigits = 22 }));
        Assert.Throws<ArgumentException>(() => UnitFormatter.Get("en", "meter").FormatRange(double.NaN, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnitFormatter.Get("en", "meter").GetPattern((PluralCategory)(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnitFormatter.Get("en", "meter").GetPattern((PluralCategory)6));
    }

    [Fact]
    public void Format_SameAsIcu()
    {
        AssertSameTextsAsIcu(static (formatter, value) => formatter.Format(value));
    }

    [Fact]
    public void Patterns_SameAsIcu()
    {
        AssertSameTextsAsIcu(static (formatter, value) =>
        {
            // The compact notation writes the numbers below 1000 as they are, and the place of the sign of a percentage depends on the locale
            if (Math.Abs(value) >= 1000 || (value < 0 && formatter is { Unit: "percent", Display: not UnitDisplay.Long }))
                return formatter.Format(value);

            var pattern = formatter.GetPattern(PluralRules.Get(formatter.Locale).Select((decimal)value));
            return pattern.Replace("{0}", CompactNumberFormatter.Get(formatter.Locale).Format(value), StringComparison.Ordinal);
        });
    }

    private static void AssertSameTextsAsIcu(Func<UnitFormatter, double, string> format)
    {
        IcuTexts.AssertSameTexts(UnitFormatter.CldrVersion, (locale, parts) =>
        {
            if (parts[0] is "compact")
                return CompactNumberFormatter.Get(locale, Enum.Parse<CompactDisplay>(parts[1], ignoreCase: true)).Format(ParseNumber(parts[2]));

            var formatter = UnitFormatter.Get(locale, parts[2], Enum.Parse<UnitDisplay>(parts[1], ignoreCase: true));
            return parts[0] is "unit-range" ? formatter.FormatRange(ParseNumber(parts[3]), ParseNumber(parts[4])) : format(formatter, ParseNumber(parts[3]));
        },
        [
            new("ICU has no data for Coptic", difference => difference.Locale is "cop" or "cop-EG"),
            new("ICU has no data for Portuguese in France, and uses the plural rules of pt instead of the ones of its parent, pt-PT", difference => difference.Locale is "pt-FR"),
            new("ICU uses the Latin script of sr-ME, whatever the script of the tag", difference => difference.Locale is "sr-Cyrl-ME"),
        ]);

        static double ParseNumber(string value) => double.Parse(value, CultureInfo.InvariantCulture);
    }

    [Theory]
    [MemberData(nameof(GlobalizationTestHelpers.Locales), MemberType = typeof(GlobalizationTestHelpers))]
    public void Get_FindsTheDataOfTheLocale(string locale, string expected)
    {
        Assert.Equal(expected, UnitFormatter.Get(locale, "meter").Locale);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Get_CulturesHaveData()
    {
        GlobalizationTestHelpers.AssertCulturesHaveData(culture => UnitFormatter.Get(culture, "meter").Locale);
    }

    [Fact]
    public void Get_NorwegianBokmal()
    {
        Assert.Equal("1\u00A0234,5 kilogram", UnitFormatter.Get("nb-NO", "kilogram", UnitDisplay.Long).Format(1234.5));
    }

    [Fact]
    public void Percent()
    {
        #region UnitFormatter_Percent
        Assert.Equal("5%", UnitFormatter.Get("en", "percent").Format(5));
        Assert.Equal("5 percent", UnitFormatter.Get("en", "percent", UnitDisplay.Long).Format(5));
        Assert.Equal("1–2 percent", UnitFormatter.Get("en", "percent", UnitDisplay.Long).FormatRange(1, 2));
        #endregion
    }

    [Theory]
    [InlineData("en", UnitDisplay.Long, "1 percent", "5 percent", "1–2 percent")]
    [InlineData("en", UnitDisplay.Short, "1%", "5%", "1% – 2%")]
    [InlineData("en", UnitDisplay.Narrow, "1%", "5%", "1% – 2%")]
    [InlineData("fr", UnitDisplay.Long, "1 pour cent", "5 pour cent", "1–2 pour cent")]
    [InlineData("ru", UnitDisplay.Long, "1 процент", "5 процентов", "1–2 процента")]
    public void Format_Percent(string locale, UnitDisplay display, string one, string five, string range)
    {
        var formatter = UnitFormatter.Get(locale, "percent", display);
        Assert.Equal(one, formatter.Format(1));
        Assert.Equal(five, formatter.Format(5));
        Assert.Equal(range, formatter.FormatRange(1, 2));
    }

    [Fact]
    public void Get_AllocatesNothing()
    {
        var digits = new NumberDigits { MaximumFractionDigits = 1 };
        GlobalizationTestHelpers.AssertAllocatesNothing(() => UnitFormatter.Get("en-US", "kilometer-per-hour"));
        GlobalizationTestHelpers.AssertAllocatesNothing(() => UnitFormatter.Get("ar-EG-u-nu-latn", "meter", UnitDisplay.Long, digits));
    }

    [Fact]
    public void Format_DoesNotCreateTheDigits()
    {
        var latin = UnitFormatter.Get("ar-EG-u-nu-latn", "meter");
        var arabic = UnitFormatter.Get("ar-EG", "meter");
        Assert.Equal("١٬٢٣٤٬٥٦٧ مترًا", arabic.Format(1_234_567));

        // The strings of the ten digits take 320 bytes, for each group of digits
        var difference = GlobalizationTestHelpers.GetAllocatedBytes(() => arabic.Format(1_234_567)) - GlobalizationTestHelpers.GetAllocatedBytes(() => latin.Format(1_234_567));
        Assert.True(difference < 320, "Additional bytes: " + difference.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void BoundedCache_KeepsTheRecentEntries()
    {
        const int Capacity = 10;
        var cache = new BoundedCache<int, string>(Capacity);
        var frequent = cache.GetOrAdd(-1, "frequent");
        for (var i = 0; i < 1000; i++)
        {
            var value = i.ToString(CultureInfo.InvariantCulture);
            Assert.False(cache.TryGetValue(i, out _));
            Assert.Same(value, cache.GetOrAdd(i, value));
            Assert.Same(value, cache.GetOrAdd(i, "another value"));
            Assert.True(cache.Count <= 2 * Capacity);

            // An entry that is used is not removed
            Assert.True(cache.TryGetValue(-1, out var result));
            Assert.Same(frequent, result);
        }

        Assert.False(cache.TryGetValue(0, out _));
        Parallel.For(0, 10_000, i =>
        {
            var key = i % 50;
            var value = cache.TryGetValue(key, out var existing) ? existing : cache.GetOrAdd(key, key.ToString(CultureInfo.InvariantCulture));
            Assert.Equal(key.ToString(CultureInfo.InvariantCulture), value);
        });
        Assert.True(cache.Count <= 2 * Capacity);
    }

    [Fact(DisableParallelization = true)] // The cache is shared by all the tests
    public void Get_MoreArgumentsThanTheCacheKeeps()
    {
        var formatter = UnitFormatter.Get("en-AU", "meter");
        foreach (var locale in new[] { "en", "fr", "ar-EG", "en-u-nu-thai", "ja", "ru", "de", "es", "it", "pl", "sv", "tr", "uk" })
        {
            for (var digits = 0; digits <= 100; digits++)
            {
                Assert.Equal(digits, UnitFormatter.Get(locale, "meter", UnitDisplay.Short, new NumberDigits { MinimumFractionDigits = digits }).Digits!.MinimumFractionDigits);
            }
        }

        Assert.NotSame(formatter, UnitFormatter.Get("en-AU", "meter"));
        Assert.Equal(formatter.Format(1234.5), UnitFormatter.Get("en-AU", "meter").Format(1234.5));
    }
}
