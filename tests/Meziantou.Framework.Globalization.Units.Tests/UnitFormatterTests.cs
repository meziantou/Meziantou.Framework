using System.Globalization;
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

    [Fact]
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
        Assert.Equal("49.0.0", UnitFormatter.CldrVersion);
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
    }
}
