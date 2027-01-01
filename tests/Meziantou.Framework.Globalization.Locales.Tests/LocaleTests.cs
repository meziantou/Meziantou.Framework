using System.Globalization;
using System.Text.Json;
using Meziantou.Xunit;

namespace Meziantou.Framework.Globalization.Tests;

public sealed class LocaleTests
{
    public static TheoryData<string> DifferentialCases =>
    [
        "en", "en-US", "en-GB", "en-AU", "en-IN", "fr", "fr-FR", "fr-CA", "de-CH", "es-419", "pt-BR", "pt-PT", "it",
        "ru", "pl", "ar", "ar-SA", "ar-EG", "ar-MA", "he", "iw-IL", "fa-IR", "ur-PK", "hi-IN", "bn", "th-TH", "ja-JP",
        "ko-KR", "zh", "zh-TW", "zh-HK", "zh-Hans-SG", "und", "und-Arab", "sr-Latn", "az-Cyrl", "mo", "sh", "no",
        "en-US-u-fw-mon", "en-US-u-hc-h23", "en-u-ca-islamic", "en-u-nu", "ar-EG-u-nu-ca", "en-US-u-fw", "ar-EG-u-nu-latn", "en-GB-u-rg-uszzzz", "fr-u-sd-cazzzz",
        "en-US-u-rg-gbeng", "ar-SA-u-rg-gbzzzz", "en-US-u-ca-iso8601", "en-u-sd-xxxx",
        "es-MX", "sv-SE", "fi", "tr-TR", "uk", "id", "ms-MY", "vi", "ps-AF", "dv", "yi", "en-Shaw", "ckb-IQ",
    ];

    [Fact]
    public void Usage()
    {
        #region Locale_Usage
        var us = Locale.Get("en-US");
        Assert.Equal(DayOfWeek.Sunday, us.FirstDayOfWeek);
        Assert.Equal(HourCycle.H12, us.HourCycle);

        var france = Locale.Get("fr-FR");
        Assert.Equal(DayOfWeek.Monday, france.FirstDayOfWeek);
        Assert.Equal(4, france.MinimalDaysInFirstWeek); // ISO 8601 weeks
        Assert.Equal(HourCycle.H23, france.HourCycle);
        Assert.Equal([DayOfWeek.Saturday, DayOfWeek.Sunday], france.Weekend);
        #endregion
    }

    [Fact]
    public void Weekend()
    {
        #region Locale_Weekend
        var saudiArabia = Locale.Get("ar-SA");
        Assert.Equal([DayOfWeek.Friday, DayOfWeek.Saturday], saudiArabia.Weekend);
        Assert.Equal(DayOfWeek.Sunday, saudiArabia.FirstDayOfWeek);
        Assert.True(saudiArabia.IsRightToLeft);
        #endregion
    }

    [Fact]
    public void Keywords()
    {
        #region Locale_Keywords
        var locale = Locale.Get("en-US-u-fw-mon-hc-h23");
        Assert.Equal(DayOfWeek.Monday, locale.FirstDayOfWeek);
        Assert.Equal(HourCycle.H23, locale.HourCycle);
        #endregion
    }

    [Fact]
    public void Keywords_Region()
    {
        #region Locale_RegionOverride
        // English texts with the conventions of the United Kingdom
        var locale = Locale.Get("en-US-u-rg-gbzzzz");
        Assert.Equal(DayOfWeek.Monday, locale.FirstDayOfWeek);
        Assert.Equal(HourCycle.H23, locale.HourCycle);
        #endregion
    }

    // The expected values are the ones of Intl.Locale in Node.js (ICU 78.2), except the minimal days, which it does not give, the hour cycle
    // of en-u-sd-gbeng, as ICU reads sd only for the week, and the first day of iso8601 with an invalid rg, which ICU does not ignore
    [Theory]
    [InlineData("en-US-u-rg-gbzzzz", DayOfWeek.Monday, 4, "Saturday Sunday", HourCycle.H23, "gregory")]
    [InlineData("en-US-u-rg-gbeng", DayOfWeek.Monday, 4, "Saturday Sunday", HourCycle.H23, "gregory")]
    [InlineData("ar-SA-u-rg-gbzzzz", DayOfWeek.Monday, 4, "Saturday Sunday", HourCycle.H23, "gregory")]
    [InlineData("en-SA-u-rg-gbzzzz", DayOfWeek.Monday, 4, "Saturday Sunday", HourCycle.H23, "gregory")]
    [InlineData("en-SA-u-rg-aqzzzz", DayOfWeek.Monday, 1, "Saturday Sunday", HourCycle.H23, "gregory")] // no data: the conventions of the world
    [InlineData("en-US-u-rg-gb", DayOfWeek.Sunday, 1, "Saturday Sunday", HourCycle.H12, "gregory")]
    [InlineData("en-US-u-rg-gbabcde", DayOfWeek.Sunday, 1, "Saturday Sunday", HourCycle.H12, "gregory")]
    [InlineData("en-US-u-rg-gbeng-gbsct", DayOfWeek.Sunday, 1, "Saturday Sunday", HourCycle.H12, "gregory")]
    [InlineData("en-US-u-rg-xxzzzz", DayOfWeek.Sunday, 1, "Saturday Sunday", HourCycle.H12, "gregory")]
    [InlineData("en-US-u-rg-zzzzzz", DayOfWeek.Sunday, 1, "Saturday Sunday", HourCycle.H12, "gregory")]
    [InlineData("en-US-u-rg-euzzzz", DayOfWeek.Sunday, 1, "Saturday Sunday", HourCycle.H12, "gregory")]
    [InlineData("en-US-u-rg-419zzzz", DayOfWeek.Sunday, 1, "Saturday Sunday", HourCycle.H12, "gregory")]
    [InlineData("en-u-sd-xxxx", DayOfWeek.Sunday, 1, "Saturday Sunday", HourCycle.H12, "gregory")]
    [InlineData("en-u-sd-uszzz9", DayOfWeek.Sunday, 1, "Saturday Sunday", HourCycle.H12, "gregory")]
    [InlineData("en-u-sd-gbeng", DayOfWeek.Monday, 4, "Saturday Sunday", HourCycle.H23, "gregory")]
    [InlineData("en-US-u-sd-gbeng", DayOfWeek.Sunday, 1, "Saturday Sunday", HourCycle.H12, "gregory")]
    [InlineData("en-US-u-ca-iso8601", DayOfWeek.Monday, 4, "Saturday Sunday", HourCycle.H12, "iso8601")]
    [InlineData("en-SA-u-ca-iso8601", DayOfWeek.Monday, 4, "Friday Saturday", HourCycle.H12, "iso8601")]
    [InlineData("en-US-u-ca-iso8601-fw-sun", DayOfWeek.Sunday, 4, "Saturday Sunday", HourCycle.H12, "iso8601")]
    [InlineData("en-US-u-ca-iso8601-rg-uszzzz", DayOfWeek.Sunday, 4, "Saturday Sunday", HourCycle.H12, "iso8601")]
    [InlineData("en-US-u-ca-iso8601-rg-xxzzzz", DayOfWeek.Monday, 4, "Saturday Sunday", HourCycle.H12, "iso8601")]
    public void Keywords_Overrides(string name, DayOfWeek firstDay, int minimalDays, string weekend, HourCycle hourCycle, string calendars)
    {
        var locale = Locale.Get(name);
        Assert.Equal(firstDay, locale.FirstDayOfWeek);
        Assert.Equal(minimalDays, locale.MinimalDaysInFirstWeek);
        Assert.Equal(weekend, string.Join(' ', locale.Weekend));
        Assert.Equal(hourCycle, locale.HourCycle);
        Assert.Equal(calendars, string.Join(' ', locale.Calendars));
    }

    [Theory]
    [InlineData("en-US-u-nu")]
    [InlineData("en-US-u-nu-hc-h10-ca")]
    [InlineData("en-US-u-ca-hc")]
    public void Keywords_WithoutValue(string name)
    {
        var locale = Locale.Get(name);
        Assert.Equal("latn", locale.NumberingSystem);
        Assert.Equal(HourCycle.H12, locale.HourCycle);
        Assert.Equal(["gregory"], locale.Calendars);
    }

    [Fact]
    public void Lists_AreReadOnly()
    {
        var locale = Locale.Get("fr-FR");
        Assert.True(((ICollection<string>)locale.Calendars).IsReadOnly);
        Assert.True(((ICollection<string>)locale.TimeZones).IsReadOnly);
        Assert.True(((ICollection<DayOfWeek>)locale.Weekend).IsReadOnly);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)locale.Calendars)[0] = "buddhist");
        Assert.Equal("gregory", locale.Calendars[0]);
    }

    [Fact]
    public void Tags()
    {
        #region Locale_Tags
        Assert.Equal("zh-Hant-TW", Locale.Get("zh-TW").Maximize().Name);
        Assert.Equal("zh-TW", Locale.Get("zh-Hant-TW").Minimize().Name);
        Assert.Equal("he-IL", Locale.Get("iw_il").Name); // a deprecated code, "_" and any case
        Assert.Equal("en-Latn-US", Locale.Get("en").Maximize().Name);
        #endregion
    }

    [Fact]
    public void Calendars()
    {
        #region Locale_Calendars
        Assert.Equal(["gregory"], Locale.Get("en-US").Calendars);
        Assert.Equal(["gregory", "islamic-umalqura"], Locale.Get("ar-SA").Calendars);
        Assert.Equal("arab", Locale.Get("ar-EG").NumberingSystem);
        Assert.Equal(["Europe/Paris"], Locale.Get("fr-FR").TimeZones);
        #endregion
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Get_Culture()
    {
#pragma warning disable MFGS0001 // The test does not run in invariant globalization mode
        var culture = CultureInfo.GetCultureInfo("fr-CA", predefinedOnly: false);
#pragma warning restore MFGS0001
        Assert.Equal("fr-CA", Locale.Get(culture).Name);
        Assert.Equal("und", Locale.Get(CultureInfo.InvariantCulture).Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("e")]
    [InlineData("en--US")]
    [InlineData("en-US-")]
    [InlineData("i-klingon")]
    [InlineData("en-a-b")]
    [InlineData("en US")]
    public void Get_Invalid(string name)
    {
        Assert.False(Locale.TryGet(name, out var locale));
        Assert.Null(locale);
        Assert.Throws<ArgumentException>(() => Locale.Get(name));
    }

    [Fact]
    public void TryGet_Null()
    {
        Assert.False(Locale.TryGet(null, out _));
        Assert.Throws<ArgumentNullException>(() => Locale.Get((string)null!));
    }

    [Fact]
    public void ToString_IsName()
    {
        var locale = Locale.Get("EN-latn-us-U-CA-GREGORY");
        Assert.Equal("en-Latn-US-u-ca-gregory", locale.Name);
        Assert.Equal("en-Latn-US", locale.BaseName);
        Assert.Equal("en", locale.Language);
        Assert.Equal("Latn", locale.Script);
        Assert.Equal("US", locale.Region);
        Assert.Equal(locale.Name, locale.ToString());
        Assert.Null(Locale.Get("fr").Script);
        Assert.Null(Locale.Get("fr").Region);
    }

    [Theory]
    [MemberData(nameof(DifferentialCases))]
    public void SameAsIntlLocale(string name)
    {
        var json = IntlOracle.Evaluate($$"""
            const l = new Intl.Locale("{{name}}");
            JSON.stringify({
              name: l.toString(),
              baseName: l.baseName,
              maximized: l.maximize().toString(),
              minimized: l.minimize().toString(),
              firstDay: l.getWeekInfo().firstDay,
              weekend: l.getWeekInfo().weekend,
              hourCycle: l.getHourCycles()[0],
              calendars: l.getCalendars(),
              numberingSystem: l.getNumberingSystems()[0],
              timeZones: l.getTimeZones() ?? [],
              direction: l.getTextInfo().direction ?? null,
            })
            """);
        using var expected = JsonDocument.Parse(json);
        var root = expected.RootElement;
        var locale = Locale.Get(name);

        Assert.Equal(root.GetProperty("name").GetString(), locale.Name);
        Assert.Equal(root.GetProperty("baseName").GetString(), locale.BaseName);
        Assert.Equal(root.GetProperty("maximized").GetString(), locale.Maximize().Name);
        Assert.Equal(root.GetProperty("minimized").GetString(), locale.Minimize().Name);
        Assert.Equal(root.GetProperty("firstDay").GetInt32() % 7, (int)locale.FirstDayOfWeek);
        Assert.Equal([.. root.GetProperty("weekend").EnumerateArray().Select(day => (DayOfWeek)(day.GetInt32() % 7))], locale.Weekend);
        Assert.Equal(root.GetProperty("hourCycle").GetString(), locale.HourCycle.ToString().ToLowerInvariant());

        // Intl gives an empty name for a keyword without value ("en-u-nu"); the locale uses the default of the locale instead
        string[] calendars = [.. root.GetProperty("calendars").EnumerateArray().Select(value => value.GetString()!)];
        if (calendars is not [""])
        {
            Assert.Equal(calendars, locale.Calendars);
        }

        if (root.GetProperty("numberingSystem").GetString() is { Length: > 0 } numberingSystem)
        {
            Assert.Equal(numberingSystem, locale.NumberingSystem);
        }

        Assert.Equal([.. root.GetProperty("timeZones").EnumerateArray().Select(value => value.GetString()!)], locale.TimeZones);
        Assert.Equal(root.GetProperty("direction").GetString() is "rtl", locale.IsRightToLeft);
    }

    [Fact]
    public void Properties_SameAsIcu()
    {
        IcuTexts.AssertSameTexts(Locale.CldrVersion, (name, parts) =>
        {
            var locale = Locale.Get(name);
            return parts[0] switch
            {
                nameof(Locale.FirstDayOfWeek) => locale.FirstDayOfWeek.ToString(),
                nameof(Locale.MinimalDaysInFirstWeek) => locale.MinimalDaysInFirstWeek.ToString(CultureInfo.InvariantCulture),
                nameof(Locale.Weekend) => string.Join(' ', locale.Weekend.Order()),
                nameof(Locale.HourCycle) => locale.HourCycle.ToString(),
                nameof(Locale.NumberingSystem) => locale.NumberingSystem,
                nameof(Locale.IsRightToLeft) => locale.IsRightToLeft ? "true" : "false",
                nameof(Locale.Maximize) => locale.Maximize().Name,
                _ => throw new InvalidOperationException("Unknown case: " + parts[0]),
            };
        },
        [
            new("ICU writes the variants in upper case", difference => difference.Case is ["Maximize"] && string.Equals(difference.Expected, difference.Actual, StringComparison.OrdinalIgnoreCase)),
        ]);
    }

    [Fact]
    public void Get_LongTags()
    {
        // Each tag takes minutes when the time is quadratic
        var subtags = GlobalizationTestHelpers.CreateSubtags(300_000);
        foreach (var prefix in new[] { "en-", "en-u-", "en-x-" })
        {
            var stopwatch = ThreadCpuStopwatch.StartNew();
            Assert.True(Locale.TryGet(prefix + subtags, out var locale));
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"{prefix}: {stopwatch.Elapsed}");
            Assert.Equal("en", locale.Language);
            Assert.Equal(prefix + subtags, locale.Name);
        }

        Assert.False(Locale.TryGet("en-" + subtags + "-v0000000", out _));
    }
}
