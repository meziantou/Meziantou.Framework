using System.Globalization;
using Meziantou.Framework.Globalization.Cldr;
using Meziantou.Xunit;
using Microsoft.Extensions.Time.Testing;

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
    public void Patterns()
    {
        #region RelativeTimeFormatter_Patterns
        var formatter = RelativeTimeFormatter.Get("en");
        Assert.Equal("in {0} day", formatter.GetPattern(RelativeTimeUnit.Day, RelativeTimeTense.Future, PluralCategory.One));
        Assert.Equal("{0} days ago", formatter.GetPattern(RelativeTimeUnit.Day, RelativeTimeTense.Past, PluralCategory.Other));

        // The words that RelativeTimeNumeric.Auto uses instead of a number
        Assert.Equal("yesterday", formatter.GetPhrase(-1, RelativeTimeUnit.Day));
        Assert.Null(formatter.GetPhrase(-5, RelativeTimeUnit.Day));
        #endregion

        Assert.Equal("in {0}mo", RelativeTimeFormatter.Get("en", RelativeTimeStyle.Narrow).GetPattern(RelativeTimeUnit.Month, RelativeTimeTense.Future, PluralCategory.Other));
        Assert.Equal("za {0} dni", RelativeTimeFormatter.Get("pl").GetPattern(RelativeTimeUnit.Day, RelativeTimeTense.Future, PluralCategory.Few));

        // English has no form for 2, and Arabic writes it without a number
        Assert.Equal("in {0} days", formatter.GetPattern(RelativeTimeUnit.Day, RelativeTimeTense.Future, PluralCategory.Two));
        Assert.Equal("خلال يومين", RelativeTimeFormatter.Get("ar").GetPattern(RelativeTimeUnit.Day, RelativeTimeTense.Future, PluralCategory.Two));
    }

    [Theory]
    [InlineData("en", 0, RelativeTimeUnit.Second, "now")]
    [InlineData("en", 1, RelativeTimeUnit.Year, "next year")]
    [InlineData("en", 2, RelativeTimeUnit.Day, null)]
    [InlineData("de", 2, RelativeTimeUnit.Day, "übermorgen")]
    [InlineData("de", -2, RelativeTimeUnit.Day, "vorgestern")]
    [InlineData("de", int.MinValue, RelativeTimeUnit.Day, null)]
    [InlineData("de", int.MaxValue, RelativeTimeUnit.Day, null)]
    public void GetPhrase(string locale, int value, RelativeTimeUnit unit, string? expected)
    {
        Assert.Equal(expected, RelativeTimeFormatter.Get(locale).GetPhrase(value, unit));
        Assert.Equal(expected, RelativeTimeFormatter.Get(locale, numeric: RelativeTimeNumeric.Auto).GetPhrase(value, unit));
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

    [Fact]
    public void Dates()
    {
        #region RelativeTimeFormatter_Dates
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero));
        var formatter = RelativeTimeFormatter.Get("en", numeric: RelativeTimeNumeric.Auto);
        Assert.Equal("now", formatter.Format(timeProvider.GetUtcNow(), timeProvider));
        Assert.Equal("5 minutes ago", formatter.Format(new DateTimeOffset(2026, 12, 19, 11, 55, 0, TimeSpan.Zero), timeProvider));
        Assert.Equal("yesterday", formatter.Format(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero), timeProvider));
        Assert.Equal("in 3 weeks", formatter.Format(new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.Zero), timeProvider));

        // The time between two dates, or a time from now
        Assert.Equal("next year", formatter.Format(new DateTimeOffset(2028, 3, 1, 0, 0, 0, TimeSpan.Zero), relativeTo: new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal("il y a 2 heures", RelativeTimeFormatter.Get("fr", numeric: RelativeTimeNumeric.Auto).Format(TimeSpan.FromHours(-2)));
        #endregion
    }

    [Theory]
    [InlineData(0L, "in 0 seconds")]
    [InlineData(-1L, "0 seconds ago")]
    [InlineData(-5_000_000L, "0 seconds ago")]
    [InlineData(9_999_999L, "in 0 seconds")]
    [InlineData(10_000_000L, "in 1 second")]
    [InlineData(-599_999_999L, "59 seconds ago")]
    [InlineData(600_000_000L, "in 1 minute")]
    [InlineData(-35_999_999_999L, "59 minutes ago")]
    [InlineData(36_000_000_000L, "in 1 hour")]
    [InlineData(71_999_999_999L, "in 1 hour")]
    [InlineData(-863_999_999_999L, "23 hours ago")]
    [InlineData(864_000_000_000L, "in 1 day")]
    [InlineData(-6_047_999_999_999L, "6 days ago")]
    [InlineData(6_048_000_000_000L, "in 1 week")]
    [InlineData(25_920_000_000_000L, "in 4 weeks")] // 30 days
    [InlineData(-26_297_459_999_999L, "4 weeks ago")]
    [InlineData(26_297_460_000_000L, "in 1 month")] // 30.436875 days
    [InlineData(-314_496_000_000_000L, "11 months ago")] // 364 days
    [InlineData(315_569_520_000_000L, "in 1 year")] // 365.2425 days
    [InlineData(-3_155_695_200_000_000L, "10 years ago")]
    public void Format_TimeSpan(long ticks, string expected)
    {
        Assert.Equal(expected, RelativeTimeFormatter.Get("en").Format(TimeSpan.FromTicks(ticks)));
    }

    [Fact]
    public void Format_TimeSpan_Limits()
    {
        var formatter = RelativeTimeFormatter.Get("en");
        Assert.Equal("in 29,227 years", formatter.Format(TimeSpan.MaxValue));
        Assert.Equal("29,227 years ago", formatter.Format(TimeSpan.MinValue));
        Assert.Equal("in 9,998 years", formatter.Format(DateTimeOffset.MaxValue, DateTimeOffset.MinValue));
    }

    [Fact]
    public void Format_Dates()
    {
        var formatter = RelativeTimeFormatter.Get("en", numeric: RelativeTimeNumeric.Auto);
        var relativeTo = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

        // The offsets of the dates are taken into account: 13:00 at UTC+2 is 11:00 UTC
        Assert.Equal("1 hour ago", formatter.Format(new DateTimeOffset(2026, 12, 19, 13, 0, 0, TimeSpan.FromHours(2)), relativeTo));
        Assert.Equal("in 1 hour", formatter.Format(new DateTimeOffset(2026, 12, 19, 13, 0, 0, TimeSpan.Zero), relativeTo.ToOffset(TimeSpan.FromHours(-5))));
        Assert.Equal("last week", formatter.Format(relativeTo.AddDays(-10), relativeTo));
        Assert.Equal("next month", formatter.Format(relativeTo.AddDays(45), relativeTo));
        Assert.Equal("in 0 seconds", RelativeTimeFormatter.Get("en").Format(relativeTo, relativeTo));

        // The system time provider is used when none is given
        Assert.Equal("next year", formatter.Format(DateTimeOffset.UtcNow.AddDays(400)));
        Assert.Equal("last year", formatter.Format(DateTime.UtcNow.AddDays(-400)));
    }

    [Fact]
    public void Format_DateTime()
    {
        var formatter = RelativeTimeFormatter.Get("en", numeric: RelativeTimeNumeric.Auto);
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("UTC+3", TimeSpan.FromHours(3), "UTC+3", "UTC+3");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero));
        timeProvider.SetLocalTimeZone(timeZone);

        Assert.Equal("tomorrow", formatter.Format(new DateTime(2026, 12, 20, 13, 0, 0, DateTimeKind.Utc), timeProvider));

        // 14:00 in UTC+3 is 11:00 UTC
        Assert.Equal("1 hour ago", formatter.Format(new DateTime(2026, 12, 19, 14, 0, 0, DateTimeKind.Local), timeProvider));
        Assert.Throws<ArgumentException>(() => formatter.Format(new DateTime(2026, 12, 19, 14, 0, 0, DateTimeKind.Unspecified), timeProvider));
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

    [Fact(DisableParallelization = true)] // The cache is shared by all the tests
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
        Assert.Equal(IcuTexts.CldrVersion, RelativeTimeFormatter.CldrVersion);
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
        Assert.Throws<ArgumentOutOfRangeException>(() => formatter.GetPhrase(1, (RelativeTimeUnit)(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => formatter.GetPattern((RelativeTimeUnit)8, RelativeTimeTense.Past, PluralCategory.Other));
        Assert.Throws<ArgumentOutOfRangeException>(() => formatter.GetPattern(RelativeTimeUnit.Day, (RelativeTimeTense)2, PluralCategory.Other));
        Assert.Throws<ArgumentOutOfRangeException>(() => formatter.GetPattern(RelativeTimeUnit.Day, RelativeTimeTense.Past, (PluralCategory)6));
    }

    [Fact]
    public void Format_SameAsIcu()
    {
        AssertSameTextsAsIcu(static (formatter, value, unit) => formatter.Format(value, unit));
    }

    [Fact]
    public void Patterns_SameAsIcu()
    {
        AssertSameTextsAsIcu(static (formatter, value, unit) =>
        {
            if (formatter.Numeric is RelativeTimeNumeric.Auto && formatter.GetPhrase((int)value, unit) is { } phrase)
                return phrase;

            // The number alone, in the digits of the locale
            var digits = new NumberFormatRecord(static () => CldrPackageData.Supplemental)
            {
                DataLocale = CldrPackageData.FindLocale(formatter.Locale),
                NumberingSystem = formatter.NumberingSystem,
                Digits = DigitOptions.Create(minimumIntegerDigits: 1, minimumFractionDigits: null, maximumFractionDigits: null, minimumSignificantDigits: null, maximumSignificantDigits: null, mnfdDefault: 0, mxfdDefault: 3, compact: false),
            };
            var pattern = formatter.GetPattern(unit, value < 0 ? RelativeTimeTense.Past : RelativeTimeTense.Future, PluralRules.Get(formatter.Locale).Select((decimal)value));
            return pattern.Replace("{0}", NumberFormatter.Format(digits, IntlDecimal.FromNumber(Math.Abs(value))), StringComparison.Ordinal);
        });
    }

    private static void AssertSameTextsAsIcu(Func<RelativeTimeFormatter, double, RelativeTimeUnit, string> format)
    {
        IcuTexts.AssertSameTexts(RelativeTimeFormatter.CldrVersion, (locale, parts) =>
        {
            var formatter = RelativeTimeFormatter.Get(locale, Enum.Parse<RelativeTimeStyle>(parts[1], ignoreCase: true), Enum.Parse<RelativeTimeNumeric>(parts[0], ignoreCase: true));
            return format(formatter, double.Parse(parts[3], CultureInfo.InvariantCulture), Enum.Parse<RelativeTimeUnit>(parts[2], ignoreCase: true));
        },
        [
            new("ICU has no data for Coptic", difference => difference.Locale is "cop" or "cop-EG"),
            new("ICU has no data for Portuguese in France, and uses the plural rules of pt instead of the ones of its parent, pt-PT", difference => difference.Locale is "pt-FR" && difference.Case[^1] is "1.5"),
            new("The short texts of be-tarask inherit from its long ones in the JSON files of the CLDR, and from the ones of be in ICU", difference => difference is { Locale: "be-tarask", Case: ["auto", "short" or "narrow", "hour" or "minute", "0"] }),
        ]);
    }

    [Theory]
    [MemberData(nameof(GlobalizationTestHelpers.Locales), MemberType = typeof(GlobalizationTestHelpers))]
    public void Get_FindsTheDataOfTheLocale(string locale, string expected)
    {
        Assert.Equal(expected, RelativeTimeFormatter.Get(locale).Locale);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Get_CulturesHaveData()
    {
        GlobalizationTestHelpers.AssertCulturesHaveData(culture => RelativeTimeFormatter.Get(culture).Locale);
    }

    [Fact]
    public void Get_NorwegianBokmal()
    {
        Assert.Equal("om 3 døgn", RelativeTimeFormatter.Get("nb-NO").Format(3, RelativeTimeUnit.Day));
    }

    [Fact]
    public void Get_AllocatesNothing()
    {
        GlobalizationTestHelpers.AssertAllocatesNothing(() => RelativeTimeFormatter.Get("ar-EG-u-nu-latn", RelativeTimeStyle.Short, RelativeTimeNumeric.Auto));
    }

    [Fact(DisableParallelization = true)] // The cache is shared by all the tests
    public void Get_MoreLocalesThanTheCacheKeeps()
    {
        string[] locales = ["en", "en-GB", "fr", "fr-CA", "de", "es", "es-MX", "it", "ja", "ko", "pl", "ru", "sv", "tr", "uk", "vi", "zh", "pt", "pt-PT", "nl"];
        string[] numberingSystems = ["adlm", "arab", "arabext", "bali", "beng", "cakm", "deva", "fullwide", "gujr", "guru", "khmr", "knda", "laoo", "latn", "mlym", "mymr", "orya", "tamldec", "telu", "thai", "tibt", "vaii", "brah", "cham", "java", "kali", "lana", "lepc", "limb", "mong"];
        var formatter = RelativeTimeFormatter.Get("en-AU");
        foreach (var locale in locales)
        {
            foreach (var numberingSystem in numberingSystems)
            {
                foreach (var numeric in new[] { RelativeTimeNumeric.Always, RelativeTimeNumeric.Auto })
                {
                    Assert.Equal(numberingSystem, RelativeTimeFormatter.Get(locale + "-u-nu-" + numberingSystem, RelativeTimeStyle.Short, numeric).NumberingSystem);
                }
            }
        }

        Assert.NotSame(formatter, RelativeTimeFormatter.Get("en-AU"));
        Assert.Equal(formatter.Format(3, RelativeTimeUnit.Day), RelativeTimeFormatter.Get("en-AU").Format(3, RelativeTimeUnit.Day));
    }
}
