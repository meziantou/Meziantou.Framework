using System.Globalization;
using Meziantou.Xunit;

namespace Meziantou.Framework.Globalization.Tests;

public sealed class ListFormatterTests
{
    [Fact]
    public void Usage()
    {
        #region ListFormatter_Usage
        var formatter = ListFormatter.Get("en");
        Assert.Equal("apples, pears, and plums", formatter.Format("apples", "pears", "plums"));

        var french = ListFormatter.Get("fr", ListType.Disjunction);
        Assert.Equal("pommes, poires ou prunes", french.Format("pommes", "poires", "prunes"));
        #endregion
    }

    [Fact]
    public void Parts()
    {
        #region ListFormatter_Parts
        var formatter = ListFormatter.Get("en");
        var parts = formatter.FormatToParts("apples", "pears");

        Assert.Equal(
            [
                new ListPart(ListPartKind.Element, "apples"),
                new ListPart(ListPartKind.Literal, " and "),
                new ListPart(ListPartKind.Element, "pears"),
            ],
            parts);
        #endregion
    }

    [Fact]
    public void Styles()
    {
        #region ListFormatter_Styles
        Assert.Equal("a, b, and c", ListFormatter.Get("en", ListType.Conjunction, ListStyle.Long).Format("a", "b", "c"));
        Assert.Equal("a, b, & c", ListFormatter.Get("en", ListType.Conjunction, ListStyle.Short).Format("a", "b", "c"));
        Assert.Equal("a, b, c", ListFormatter.Get("en", ListType.Conjunction, ListStyle.Narrow).Format("a", "b", "c"));
        Assert.Equal("5 lb, 12 oz", ListFormatter.Get("en", ListType.Unit).Format("5 lb", "12 oz"));
        #endregion
    }

    [Fact]
    public void Patterns()
    {
        #region ListFormatter_Patterns
        var patterns = ListFormatter.Get("en").Patterns;
        Assert.Equal("{0} and {1}", patterns.Two);
        Assert.Equal("{0}, {1}", patterns.Start);
        Assert.Equal("{0}, {1}", patterns.Middle);
        Assert.Equal("{0}, and {1}", patterns.End);
        #endregion

        Assert.Equal(new ListPatterns("{0} ou {1}", "{0}, {1}", "{0}, {1}", "{0} ou {1}"), ListFormatter.Get("fr", ListType.Disjunction).Patterns);
        Assert.Equal(new ListPatterns("{0}, {1}", "{0}, {1}", "{0}, {1}", "{0}, {1}"), ListFormatter.Get("xx").Patterns);
    }

    [Fact]
    public void Patterns_DoNotDependOnTheItems()
    {
        // "pan e iglesia", "siete u ocho" and "\u05D0 \u05D5-a" have another pattern than the one of the other items
        Assert.Equal("{0} y {1}", ListFormatter.Get("es").Patterns.Two);
        Assert.Equal("{0} o {1}", ListFormatter.Get("es", ListType.Disjunction).Patterns.End);
        Assert.Equal("{0} \u05D5{1}", ListFormatter.Get("he").Patterns.Two);
    }

    [Theory]
    [InlineData("en", ListType.Conjunction, ListStyle.Long, "a and b", "a, b, and c")]
    [InlineData("en-GB", ListType.Conjunction, ListStyle.Long, "a and b", "a, b and c")]
    [InlineData("en", ListType.Disjunction, ListStyle.Long, "a or b", "a, b, or c")]
    [InlineData("fr", ListType.Conjunction, ListStyle.Long, "a et b", "a, b et c")]
    [InlineData("de", ListType.Conjunction, ListStyle.Long, "a und b", "a, b und c")]
    [InlineData("ja", ListType.Conjunction, ListStyle.Long, "a、b", "a、b、c")]
    [InlineData("zh", ListType.Conjunction, ListStyle.Long, "a和b", "a、b和c")]
    [InlineData("zh-TW", ListType.Conjunction, ListStyle.Long, "a和b", "a、b和c")]
    [InlineData("xx", ListType.Conjunction, ListStyle.Long, "a, b", "a, b, c")]
    public void Format(string locale, ListType type, ListStyle style, string two, string three)
    {
        var formatter = ListFormatter.Get(locale, type, style);
        Assert.Equal(two, formatter.Format("a", "b"));
        Assert.Equal(three, formatter.Format("a", "b", "c"));
    }

    [Fact]
    public void Format_EmptyAndSingle()
    {
        var formatter = ListFormatter.Get("en");
        Assert.Equal("", formatter.Format());
        Assert.Equal("a", formatter.Format("a"));
        Assert.Equal("a, b, c, and d", formatter.Format(new List<string> { "a", "b", "c", "d" }));
        Assert.Empty(formatter.FormatToParts());
        Assert.Equal([new ListPart(ListPartKind.Element, "a")], formatter.FormatToParts("a"));
    }

    [Theory]
    [InlineData("pan", "vino", "pan y vino")]
    [InlineData("pan", "iglesia", "pan e iglesia")]
    [InlineData("pan", "hilo", "pan e hilo")]
    [InlineData("pan", "hierba", "pan y hierba")]
    [InlineData("pan", "hielo", "pan y hielo")]
    public void Format_SpanishConjunction(string first, string second, string expected)
    {
        Assert.Equal(expected, ListFormatter.Get("es").Format(first, second));
    }

    [Theory]
    [InlineData("siete", "ocho", "siete u ocho")]
    [InlineData("siete", "8", "siete u 8")]
    [InlineData("siete", "11", "siete u 11")]
    [InlineData("siete", "110", "siete o 110")]
    [InlineData("siete", "nueve", "siete o nueve")]
    public void Format_SpanishDisjunction(string first, string second, string expected)
    {
        Assert.Equal(expected, ListFormatter.Get("es", ListType.Disjunction).Format(first, second));
    }

    [Theory]
    [InlineData("א", "ב", "א וב")]
    [InlineData("א", "a", "א ו-a")]
    [InlineData("א", "1", "א ו-1")]
    public void Format_Hebrew(string first, string second, string expected)
    {
        Assert.Equal(expected, ListFormatter.Get("he").Format(first, second));
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("EN_us", "en")]
    [InlineData("en-AU", "en-AU")]
    [InlineData("en-GB-u-nu-latn", "en-GB")]
    [InlineData("fr-FR", "fr")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-Hant-TW", "zh-Hant")]
    [InlineData("iw", "he")]
    [InlineData("pt-AO", "pt-AO")]
    [InlineData("xx", "und")]
    [InlineData("", "und")]
    [InlineData("-", "und")]
    [InlineData("en--US", "und")]
    public void Get_Locale(string locale, string expected)
    {
        Assert.Equal(expected, ListFormatter.Get(locale).Locale);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Get_Culture()
    {
#pragma warning disable MFGS0001 // The test does not run in invariant globalization mode
        var culture = CultureInfo.GetCultureInfo("fr-CA", predefinedOnly: false);
#pragma warning restore MFGS0001
        var formatter = ListFormatter.Get(culture, ListType.Disjunction, ListStyle.Short);
        Assert.Equal("fr-CA", formatter.Locale);
        Assert.Equal(ListType.Disjunction, formatter.Type);
        Assert.Equal(ListStyle.Short, formatter.Style);
        Assert.Equal("und", ListFormatter.Get(CultureInfo.InvariantCulture).Locale);
        Assert.Same(ListFormatter.Get("fr-CA", ListType.Disjunction, ListStyle.Short), formatter);
    }

    [Fact]
    public void InvalidArguments()
    {
        Assert.Throws<ArgumentNullException>(() => ListFormatter.Get((string)null!));
        Assert.Throws<ArgumentNullException>(() => ListFormatter.Get((CultureInfo)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => ListFormatter.Get("en", (ListType)3));
        Assert.Throws<ArgumentOutOfRangeException>(() => ListFormatter.Get("en", style: (ListStyle)(-1)));
        Assert.Throws<ArgumentNullException>(() => ListFormatter.Get("en").Format((IEnumerable<string>)null!));
        Assert.Throws<ArgumentException>(() => ListFormatter.Get("en").Format("a", null!));
        Assert.Throws<ArgumentException>(() => ListFormatter.Get("en").FormatToParts(new List<string> { null! }));
    }

    [Fact]
    public void CldrVersion()
    {
        Assert.Equal(IcuTexts.CldrVersion, ListFormatter.CldrVersion);
    }

    [Fact]
    public void Format_SameAsIcu()
    {
        IcuTexts.AssertSameTexts(ListFormatter.CldrVersion, (locale, parts) =>
        {
            var formatter = ListFormatter.Get(locale, Enum.Parse<ListType>(parts[0], ignoreCase: true), Enum.Parse<ListStyle>(parts[1], ignoreCase: true));
            return parts[2] is "2" ? formatter.Format("a", "b") : formatter.Format("a", "b", "c");
        },
        [
            new("ICU has no data for Coptic", difference => difference.Locale is "cop" or "cop-EG"),
        ]);
    }

    [Fact]
    public void Patterns_SameAsIcu()
    {
        IcuTexts.AssertSameTexts(ListFormatter.CldrVersion, (locale, parts) =>
        {
            var formatter = ListFormatter.Get(locale, Enum.Parse<ListType>(parts[0], ignoreCase: true), Enum.Parse<ListStyle>(parts[1], ignoreCase: true));
            var patterns = formatter.Patterns;
            return parts[2] is "2" ? Fill(patterns.Two, "a", "b") : Fill(patterns.Start, "a", Fill(patterns.End, "b", "c"));
        },
        [
            new("ICU has no data for Coptic", difference => difference.Locale is "cop" or "cop-EG"),
            new("Hebrew writes a dash before the items that are not in the Hebrew script", difference => difference is { Locale: "he" or "he-IL", Case: ["conjunction", ..] }),
        ]);

        static string Fill(string pattern, string first, string second) => pattern.Replace("{0}", first, StringComparison.Ordinal).Replace("{1}", second, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(GlobalizationTestHelpers.Locales), MemberType = typeof(GlobalizationTestHelpers))]
    public void Get_FindsTheDataOfTheLocale(string locale, string expected)
    {
        Assert.Equal(expected, ListFormatter.Get(locale).Locale);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Get_CulturesHaveData()
    {
        GlobalizationTestHelpers.AssertCulturesHaveData(culture => ListFormatter.Get(culture).Locale);
    }

    [Fact]
    public void Get_NorwegianBokmal()
    {
        Assert.Equal("a, b og c", ListFormatter.Get("nb-NO").Format("a", "b", "c"));
    }

    [Fact]
    public void Get_AllocatesNothing()
    {
        GlobalizationTestHelpers.AssertAllocatesNothing(() => ListFormatter.Get("en-US", ListType.Disjunction, ListStyle.Short));
    }

    [Fact]
    public void Format_ManyItems()
    {
        var items = Enumerable.Range(0, 20_000).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
        foreach (var (locale, last) in new[] { ("en", ", and "), ("zh", "和"), ("ur", "، اور ") })
        {
            var formatter = ListFormatter.Get(locale);
            var start = GC.GetAllocatedBytesForCurrentThread();
            var text = formatter.Format(items);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.EndsWith("19998" + last + "19999", text);
            Assert.Equal(text, string.Concat(formatter.FormatToParts(items).Select(part => part.Value)));

            // 6 GB when each item copies the parts of the previous ones
            Assert.True(allocated < 50_000_000, "Allocated bytes: " + allocated.ToString(CultureInfo.InvariantCulture));
        }
    }
}
