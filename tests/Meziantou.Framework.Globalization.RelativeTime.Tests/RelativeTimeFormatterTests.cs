using System.Globalization;

namespace Meziantou.Framework.Globalization.Tests;

public sealed class RelativeTimeFormatterTests
{
    public static TheoryData<string, RelativeTimeStyle, RelativeTimeNumeric> DifferentialCases
    {
        get
        {
            var data = new TheoryData<string, RelativeTimeStyle, RelativeTimeNumeric>();
            foreach (var locale in new[] { "en", "fr", "de", "ru", "ar", "ar-EG", "ja", "zh-TW", "hi", "pl", "es", "pt-PT", "he", "cy", "lv", "sl" })
            {
                foreach (var style in new[] { RelativeTimeStyle.Long, RelativeTimeStyle.Short, RelativeTimeStyle.Narrow })
                {
                    data.Add(locale, style, RelativeTimeNumeric.Always);
                    data.Add(locale, style, RelativeTimeNumeric.Auto);
                }
            }

            return data;
        }
    }

    [Fact]
    public void Usage()
    {
        #region RelativeTimeFormatter_Usage
        var formatter = RelativeTimeFormatter.Get("en");
        Assert.Equal("in 3 days", formatter.Format(3, RelativeTimeUnit.Day));
        Assert.Equal("1 day ago", formatter.Format(-1, RelativeTimeUnit.Day));

        var words = RelativeTimeFormatter.Get("fr", numeric: RelativeTimeNumeric.Auto);
        Assert.Equal("hier", words.Format(-1, RelativeTimeUnit.Day));
        Assert.Equal("il y a 2 heures", words.Format(-2, RelativeTimeUnit.Hour));
        #endregion
    }

    [Fact]
    public void Styles()
    {
        #region RelativeTimeFormatter_Styles
        Assert.Equal("in 3 months", RelativeTimeFormatter.Get("en").Format(3, RelativeTimeUnit.Month));
        Assert.Equal("in 3 mo.", RelativeTimeFormatter.Get("en", RelativeTimeStyle.Short).Format(3, RelativeTimeUnit.Month));
        Assert.Equal("in 3mo", RelativeTimeFormatter.Get("en", RelativeTimeStyle.Narrow).Format(3, RelativeTimeUnit.Month));
        #endregion
    }

    [Fact]
    public void Values()
    {
        var formatter = RelativeTimeFormatter.Get("en");
        Assert.Equal("in 0 seconds", formatter.Format(0, RelativeTimeUnit.Second));
        Assert.Equal("0 seconds ago", formatter.Format(-0.0, RelativeTimeUnit.Second));
        Assert.Equal("in 1.5 hours", formatter.Format(1.5, RelativeTimeUnit.Hour));
        Assert.Equal("in 1,234,567 years", formatter.Format(1_234_567, RelativeTimeUnit.Year));
        Assert.Equal("in 1.235 years", formatter.Format(1.23456, RelativeTimeUnit.Year));
        Assert.Equal("now", RelativeTimeFormatter.Get("en", numeric: RelativeTimeNumeric.Auto).Format(0, RelativeTimeUnit.Second));
        Assert.Equal("in 2 days", RelativeTimeFormatter.Get("en", numeric: RelativeTimeNumeric.Auto).Format(2, RelativeTimeUnit.Day));
    }

    [Theory]
    [MemberData(nameof(DifferentialCases))]
    public void Format_SameAsIntlRelativeTimeFormat(string locale, RelativeTimeStyle style, RelativeTimeNumeric numeric)
    {
        var formatter = RelativeTimeFormatter.Get(locale, style, numeric);
        var options = $"{{ style: '{style.ToString().ToLowerInvariant()}', numeric: '{numeric.ToString().ToLowerInvariant()}' }}";
        foreach (var unit in Enum.GetValues<RelativeTimeUnit>())
        {
            foreach (var value in new[] { -3, -2, -1, -0.0, 0, 1, 2, 3, 5, 11, 22, 1.5, -100 })
            {
                var jsValue = double.IsNegative(value) && value == 0 ? "-0" : value.ToString("R", CultureInfo.InvariantCulture);
                var expected = IntlOracle.Evaluate($"new Intl.RelativeTimeFormat('{locale}', {options}).format({jsValue}, '{unit.ToString().ToLowerInvariant()}')");
                Assert.Equal(expected, formatter.Format(value, unit));
            }
        }
    }

    [Fact]
    public void Get()
    {
        var formatter = RelativeTimeFormatter.Get(CultureInfo.InvariantCulture, RelativeTimeStyle.Short, RelativeTimeNumeric.Auto);
        Assert.Equal("und", formatter.Locale);
        Assert.Equal("latn", formatter.NumberingSystem);
        Assert.Equal(RelativeTimeStyle.Short, formatter.Style);
        Assert.Equal(RelativeTimeNumeric.Auto, formatter.Numeric);
        Assert.Equal("arab", RelativeTimeFormatter.Get("ar-EG").NumberingSystem);
        Assert.Equal("latn", RelativeTimeFormatter.Get("ar-EG-u-nu-latn").NumberingSystem);
        Assert.Same(RelativeTimeFormatter.Get("fr-FR"), RelativeTimeFormatter.Get("fr"));
        Assert.Equal("49.0.0", RelativeTimeFormatter.CldrVersion);
    }

    [Fact]
    public void InvalidArguments()
    {
        var formatter = RelativeTimeFormatter.Get("en");
        Assert.Throws<ArgumentNullException>(() => RelativeTimeFormatter.Get((string)null!));
        Assert.Throws<ArgumentNullException>(() => RelativeTimeFormatter.Get((CultureInfo)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => RelativeTimeFormatter.Get("en", (RelativeTimeStyle)3));
        Assert.Throws<ArgumentOutOfRangeException>(() => RelativeTimeFormatter.Get("en", numeric: (RelativeTimeNumeric)2));
        Assert.Throws<ArgumentOutOfRangeException>(() => formatter.Format(double.NaN, RelativeTimeUnit.Day));
        Assert.Throws<ArgumentOutOfRangeException>(() => formatter.Format(double.PositiveInfinity, RelativeTimeUnit.Day));
        Assert.Throws<ArgumentOutOfRangeException>(() => formatter.Format(1, (RelativeTimeUnit)8));
    }
}
