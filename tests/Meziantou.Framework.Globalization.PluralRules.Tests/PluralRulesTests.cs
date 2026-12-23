using System.Globalization;

namespace Meziantou.Framework.Globalization.Tests;

public sealed class PluralRulesTests
{
    [Fact]
    public void Usage()
    {
        #region PluralRules_Usage
        var rules = PluralRules.Get("pl");

        // "1 plik", "3 pliki", "5 plików", "22 pliki"
        Assert.Equal(PluralCategory.One, rules.Select(1));
        Assert.Equal(PluralCategory.Few, rules.Select(3));
        Assert.Equal(PluralCategory.Many, rules.Select(5));
        Assert.Equal(PluralCategory.Few, rules.Select(22));
        #endregion
    }

    [Fact]
    public void SelectText()
    {
        #region PluralRules_SelectText
        var texts = new Dictionary<PluralCategory, string>
        {
            [PluralCategory.One] = "{0} plik",
            [PluralCategory.Few] = "{0} pliki",
            [PluralCategory.Many] = "{0} plików",
            [PluralCategory.Other] = "{0} pliku",
        };

        Assert.Equal("22 pliki", Format(22));
        Assert.Equal("25 plików", Format(25));

        string Format(int count)
        {
            var category = PluralRules.Get("pl").Select(count);
            return string.Format(CultureInfo.InvariantCulture, texts[category], count);
        }
        #endregion
    }

    [Fact]
    public void Ordinals()
    {
        #region PluralRules_Ordinal
        var rules = PluralRules.Get("en", PluralRuleType.Ordinal);

        Assert.Equal("1st", Format(1));
        Assert.Equal("2nd", Format(2));
        Assert.Equal("3rd", Format(3));
        Assert.Equal("11th", Format(11));
        Assert.Equal("21st", Format(21));

        string Format(int position) => rules.Select(position) switch
        {
            PluralCategory.One => $"{position}st",
            PluralCategory.Two => $"{position}nd",
            PluralCategory.Few => $"{position}rd",
            _ => $"{position}th",
        };
        #endregion
    }

    [Fact]
    public void Decimals()
    {
        #region PluralRules_Decimal
        var rules = PluralRules.Get("en");

        // "1 day", but "1.0 days" and "1.5 days"
        Assert.Equal(PluralCategory.One, rules.Select(1m));
        Assert.Equal(PluralCategory.Other, rules.Select(1.0m));
        Assert.Equal(PluralCategory.Other, rules.Select(1.5m));
        #endregion
    }

    [Fact]
    public void DisplayedText()
    {
        #region PluralRules_DisplayedText
        // The number, with the digits that are displayed
        var text = 1.04.ToString("F1", CultureInfo.InvariantCulture);
        Assert.Equal("1.0", text);
        Assert.Equal(PluralCategory.Other, PluralRules.Get("en").Select(PluralOperands.Parse(text)));

        // "1,2 million de fichiers", but "1 200 000 fichiers"
        var french = PluralRules.Get("fr");
        Assert.Equal(PluralCategory.Many, french.Select(PluralOperands.Parse("1.2c6")));
        Assert.Equal(PluralCategory.Other, french.Select(1_200_000));
        #endregion
    }

    [Fact]
    public void Ranges()
    {
        #region PluralRules_Range
        // "0–1 jour", "1–3 jours"
        var rules = PluralRules.Get("fr");
        Assert.Equal(PluralCategory.One, rules.SelectRange(rules.Select(0), rules.Select(1)));
        Assert.Equal(PluralCategory.Other, rules.SelectRange(rules.Select(1), rules.Select(3)));
        #endregion
    }

    [Fact]
    public void CategoriesOfLanguage()
    {
        #region PluralRules_Categories
        Assert.Equal([PluralCategory.One, PluralCategory.Other], PluralRules.Get("en").Categories);
        Assert.Equal([PluralCategory.One, PluralCategory.Few, PluralCategory.Many, PluralCategory.Other], PluralRules.Get("ru").Categories);
        Assert.Equal([PluralCategory.Other], PluralRules.Get("ja").Categories);
        #endregion

        Assert.Equal([PluralCategory.Zero, PluralCategory.One, PluralCategory.Two, PluralCategory.Few, PluralCategory.Many, PluralCategory.Other], PluralRules.Get("ar").Categories);
        Assert.Equal([PluralCategory.One, PluralCategory.Two, PluralCategory.Few, PluralCategory.Other], PluralRules.Get("en", PluralRuleType.Ordinal).Categories);
    }

    [Theory]
    [InlineData("en", "1", PluralCategory.One)]
    [InlineData("en", "2", PluralCategory.Other)]
    [InlineData("en", "0", PluralCategory.Other)]
    [InlineData("en", "1.0", PluralCategory.Other)]
    [InlineData("fr", "0", PluralCategory.One)]
    [InlineData("fr", "1", PluralCategory.One)]
    [InlineData("fr", "1.5", PluralCategory.One)]
    [InlineData("fr", "2", PluralCategory.Other)]
    [InlineData("fr", "1000000", PluralCategory.Many)]
    [InlineData("fr", "1c6", PluralCategory.Many)]
    [InlineData("fr", "1.1c6", PluralCategory.Many)]
    [InlineData("fr", "1000001", PluralCategory.Other)]
    [InlineData("ar", "0", PluralCategory.Zero)]
    [InlineData("ar", "1", PluralCategory.One)]
    [InlineData("ar", "2", PluralCategory.Two)]
    [InlineData("ar", "3", PluralCategory.Few)]
    [InlineData("ar", "110", PluralCategory.Few)]
    [InlineData("ar", "11", PluralCategory.Many)]
    [InlineData("ar", "100", PluralCategory.Other)]
    [InlineData("ar", "0.5", PluralCategory.Other)]
    [InlineData("ru", "1", PluralCategory.One)]
    [InlineData("ru", "21", PluralCategory.One)]
    [InlineData("ru", "11", PluralCategory.Many)]
    [InlineData("ru", "2", PluralCategory.Few)]
    [InlineData("ru", "5", PluralCategory.Many)]
    [InlineData("ru", "1.5", PluralCategory.Other)]
    [InlineData("pl", "1", PluralCategory.One)]
    [InlineData("pl", "2", PluralCategory.Few)]
    [InlineData("pl", "22", PluralCategory.Few)]
    [InlineData("pl", "5", PluralCategory.Many)]
    [InlineData("pl", "12", PluralCategory.Many)]
    [InlineData("pl", "1.5", PluralCategory.Other)]
    [InlineData("pt-PT", "0", PluralCategory.Other)]
    [InlineData("pt", "0", PluralCategory.One)]
    [InlineData("pt-BR", "0", PluralCategory.One)]
    [InlineData("xx", "1", PluralCategory.Other)]
    [InlineData("en", "12345678901234567890123", PluralCategory.Other)]
    [InlineData("en", "1000000000000000000000001", PluralCategory.Other)]
    [InlineData("en", "1.0000000000000000000000001", PluralCategory.Other)]
    [InlineData("ru", "1000000000000000000000001", PluralCategory.One)]
    public void Select_Cardinal(string locale, string number, PluralCategory expected)
    {
        Assert.Equal(expected, PluralRules.Get(locale).Select(PluralOperands.Parse(number)));
    }

    [Theory]
    [InlineData("en", 4, PluralCategory.Other)]
    [InlineData("en", 12, PluralCategory.Other)]
    [InlineData("fr", 1, PluralCategory.One)]
    [InlineData("fr", 2, PluralCategory.Other)]
    [InlineData("cy", 5, PluralCategory.Many)]
    public void Select_Ordinal(string locale, int number, PluralCategory expected)
    {
        Assert.Equal(expected, PluralRules.Get(locale, PluralRuleType.Ordinal).Select(number));
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("EN-us", "en")]
    [InlineData("pt-BR", "pt")]
    [InlineData("pt-PT", "pt-PT")]
    [InlineData("pt_pt", "pt-PT")]
    [InlineData("pt-PT-u-nu-latn", "pt-PT")]
    [InlineData("zh-Hant-TW", "zh")]
    [InlineData("kok-Latn-IN", "kok-Latn")]
    [InlineData("kok-IN", "kok")]
    [InlineData("xx-YY", "und")]
    [InlineData("und", "und")]
    [InlineData("", "und")]
    [InlineData("-", "und")]
    public void Get_Locale(string locale, string expected)
    {
        Assert.Equal(expected, PluralRules.Get(locale).Locale);
        Assert.Same(PluralRules.Get(expected), PluralRules.Get(locale));
        Assert.Equal(PluralRuleType.Cardinal, PluralRules.Get(locale).Type);
        Assert.Equal(PluralRuleType.Ordinal, PluralRules.Get(locale, PluralRuleType.Ordinal).Type);
    }

    [Fact]
    public void Get_Culture()
    {
        Assert.Equal("und", PluralRules.Get(CultureInfo.InvariantCulture).Locale);
        Assert.Equal([PluralCategory.Other], PluralRules.Get(CultureInfo.InvariantCulture).Categories);
        Assert.Equal(PluralCategory.Other, PluralRules.Get(CultureInfo.InvariantCulture).Select(1));
    }

    [Fact]
    public void Get_InvalidArguments()
    {
        Assert.Throws<ArgumentNullException>(() => PluralRules.Get((string)null!));
        Assert.Throws<ArgumentNullException>(() => PluralRules.Get((CultureInfo)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => PluralRules.Get("en", (PluralRuleType)2));
    }

    [Fact]
    public void SelectRange_WithoutData()
    {
        // The CLDR has no range for Breton: the category is the one of the end
        var rules = PluralRules.Get("br");
        Assert.Equal(PluralCategory.Few, rules.SelectRange(PluralCategory.One, PluralCategory.Few));
        Assert.False(rules.TrySelectRange(PluralCategory.One, PluralCategory.Few, out var result));
        Assert.Equal(PluralCategory.Other, result);

        // No number is "zero" in English
        Assert.False(PluralRules.Get("en").TrySelectRange(PluralCategory.Zero, PluralCategory.One, out _));
        Assert.False(PluralRules.Get("en").TrySelectRange((PluralCategory)(-1), (PluralCategory)6, out _));
    }

    [Theory]
    [InlineData("sl", PluralCategory.One, PluralCategory.Two, PluralCategory.Two)]
    [InlineData("sl-SI", PluralCategory.One, PluralCategory.One, PluralCategory.Few)]
    [InlineData("fa", PluralCategory.One, PluralCategory.One, PluralCategory.Other)]
    [InlineData("pt-PT", PluralCategory.One, PluralCategory.Other, PluralCategory.Other)]
    public void TrySelectRange_WithData(string locale, PluralCategory start, PluralCategory end, PluralCategory expected)
    {
        var rules = PluralRules.Get(locale);
        Assert.True(rules.TrySelectRange(start, end, out var result));
        Assert.Equal(expected, result);
        Assert.Equal(expected, rules.SelectRange(start, end));
    }

    // Every sample of the rules (e.g. "@integer 0, 2~16, 100 @decimal 0.0~1.5") must select its category
    [Fact]
    public void Select_CldrSamples()
    {
        var count = 0;
        foreach (var (locales, type, category, samples) in PluralRulesSamples.All)
        {
            foreach (var locale in locales.Split(' '))
            {
                var rules = PluralRules.Get(locale, type);
                Assert.Equal(locale, rules.Locale);
                Assert.Contains(category, rules.Categories);
                foreach (var sample in samples.Split((char[])[' ', ',', '~'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (sample[0] is '@' || sample is "…")
                        continue;

                    var actual = rules.Select(PluralOperands.Parse(sample));
                    Assert.Equal((locale, type, sample, category), (locale, type, sample, actual));
                    count++;
                }
            }
        }

        Assert.True(count > 5000, $"{count} samples");
    }

    [Fact]
    public void PluralOperands_Parse()
    {
        var operands = PluralOperands.Parse("-1.2300");
        Assert.Equal(1UL, operands.I);
        Assert.Equal(4, operands.V);
        Assert.Equal(2, operands.W);
        Assert.Equal(2300UL, operands.F);
        Assert.Equal(23UL, operands.T);
        Assert.Equal(0, operands.E);

        operands = PluralOperands.Parse("1.2c3");
        Assert.Equal(1200UL, operands.I);
        Assert.Equal(0, operands.V);
        Assert.Equal(3, operands.E);
        Assert.Equal(PluralOperands.Parse("1.2e3"), operands);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("--1")]
    [InlineData("+1")]
    [InlineData("1.")]
    [InlineData(".1")]
    [InlineData("1,000")]
    [InlineData("1c")]
    [InlineData("1c-1")]
    [InlineData("1c12345")]
    [InlineData("abc")]
    [InlineData("١")]
    public void PluralOperands_ParseInvalid(string text)
    {
        Assert.False(PluralOperands.TryParse(text, out var result));
        Assert.Equal(default, result);
        Assert.Throws<FormatException>(() => PluralOperands.Parse(text));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-21)]
    [InlineData(999_999_999_999_999_999)]
    [InlineData(1_000_000_000_000_000_000)]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void PluralOperands_CreateInteger(long value)
    {
        var expected = PluralOperands.Parse(value.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(expected, PluralOperands.Create(value));
        Assert.Equal(expected, PluralOperands.Create((decimal)value));
    }

    [Fact]
    public void PluralOperands_CreateDecimal()
    {
        Assert.Equal(PluralOperands.Parse("1.50"), PluralOperands.Create(1.50m));
        Assert.Equal(PluralOperands.Parse("79228162514264337593543950335"), PluralOperands.Create(decimal.MinValue));
        Assert.Equal(PluralOperands.Parse("7.9228162514264337593543950335"), PluralOperands.Create(-7.9228162514264337593543950335m));
        Assert.Equal(PluralOperands.Parse("0.0000000000000000000000000001"), PluralOperands.Create(-0.0000000000000000000000000001m));
    }

    [Theory]
    [InlineData("iw", "he")]
    [InlineData("iw-IL", "he")]
    [InlineData("ji", "yi")]
    [InlineData("JI", "yi")]
    [InlineData("pt-Latn-PT", "pt-PT")]
    [InlineData("pt_latn_pt", "pt-PT")]
    [InlineData("pt-Latn-BR", "pt")]
    [InlineData("en-Latn-GB", "en")]
    public void Get_Aliases(string locale, string expected)
    {
        foreach (var type in new[] { PluralRuleType.Cardinal, PluralRuleType.Ordinal })
        {
            Assert.Same(PluralRules.Get(expected, type), PluralRules.Get(locale, type));
        }

        Assert.Equal(expected, PluralRules.Get(locale).Locale);
    }

    [Fact]
    public void Get_AliasesOfTheCldr()
    {
        var count = 0;
        foreach (var (aliases, locale) in PluralRulesData.Aliases)
        {
            foreach (var alias in aliases.Split(' '))
            {
                count++;
                foreach (var type in new[] { PluralRuleType.Cardinal, PluralRuleType.Ordinal })
                {
                    // The CLDR also has the rules of some deprecated codes ("tl"), which are the ones of their replacement
                    var expected = PluralRules.Get(locale, type);
                    var actual = PluralRules.Get(alias, type);
                    Assert.True(ReferenceEquals(expected, actual) || actual.Locale == alias, alias);
                    Assert.Equal(expected.Categories, actual.Categories);
                }
            }
        }

        Assert.True(count > 100, "The aliases are incomplete");
    }

    [Fact]
    public void Get_LongTags()
    {
        // The last tag takes minutes when the time is quadratic
        foreach (var tag in new[] { "pl-x-" + GlobalizationTestHelpers.CreateSubtags(5_000), "pl" + new string('-', 100_000), string.Concat(Enumerable.Repeat("pl-", 1_000_000)) })
        {
            var stopwatch = ThreadCpuStopwatch.StartNew();
            Assert.Equal("pl", PluralRules.Get(tag).Locale);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"{tag.Length} characters: {stopwatch.Elapsed}");
        }
    }
}
