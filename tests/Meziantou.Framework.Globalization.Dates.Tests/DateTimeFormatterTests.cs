using System.Globalization;
using System.Text.Json;
using Meziantou.Xunit;

namespace Meziantou.Framework.Globalization.Tests;

public sealed class DateTimeFormatterTests
{
    private static readonly string[] Locales = ["en", "en-GB", "en-IN", "fr", "fr-CA", "de", "es", "it", "pt-BR", "ru", "pl", "ar-EG", "he", "fa-u-ca-gregory", "hi", "ja", "zh", "zh-TW", "ko", "sv", "fi", "nl", "tr", "uk", "vi"];

    private static readonly (string Name, string Options)[] OptionSets =
    [
        ("default", "{}"),
        ("dateStyle full", """{"dateStyle":"full"}"""),
        ("dateStyle long", """{"dateStyle":"long"}"""),
        ("dateStyle medium", """{"dateStyle":"medium"}"""),
        ("dateStyle short", """{"dateStyle":"short"}"""),
        ("timeStyle full", """{"timeStyle":"full"}"""),
        ("timeStyle short", """{"timeStyle":"short"}"""),
        ("both medium", """{"dateStyle":"medium","timeStyle":"medium"}"""),
        ("weekday month day", """{"weekday":"long","month":"long","day":"numeric"}"""),
        ("year month", """{"year":"numeric","month":"short"}"""),
        ("two digits", """{"year":"2-digit","month":"2-digit","day":"2-digit"}"""),
        ("time", """{"hour":"numeric","minute":"2-digit","second":"2-digit"}"""),
        ("time h23", """{"hour":"numeric","minute":"2-digit","hourCycle":"h23"}"""),
        ("time h12", """{"hour":"2-digit","minute":"2-digit","hourCycle":"h12"}"""),
        ("fraction", """{"minute":"2-digit","second":"2-digit","fractionalSecondDigits":3}"""),
        ("day period", """{"hour":"numeric","dayPeriod":"long","hourCycle":"h12"}"""),
        ("era", """{"year":"numeric","era":"short"}"""),
        ("narrow month", """{"month":"narrow","day":"numeric"}"""),
        ("tz short", """{"hour":"numeric","minute":"numeric","timeZoneName":"short"}"""),
        ("tz long", """{"hour":"numeric","timeZoneName":"long"}"""),
        ("tz shortOffset", """{"hour":"numeric","timeZoneName":"shortOffset"}"""),
        ("tz longOffset", """{"hour":"numeric","timeZoneName":"longOffset"}"""),
        ("tz shortGeneric", """{"hour":"numeric","timeZoneName":"shortGeneric"}"""),
        ("tz longGeneric", """{"hour":"numeric","timeZoneName":"longGeneric"}"""),
    ];

    private static readonly string[] TimeZones = ["UTC", "Europe/Paris", "America/Los_Angeles", "Asia/Kolkata", "Australia/Lord_Howe", "+05:45"];

    private static readonly DateTimeOffset[] Instants =
    [
        new(2026, 1, 3, 13, 5, 9, 45, TimeSpan.Zero),
        new(2026, 7, 14, 0, 30, 0, TimeSpan.Zero),
        new(1999, 12, 31, 23, 59, 59, 999, TimeSpan.Zero),
        new(1, 1, 1, 0, 0, 0, TimeSpan.Zero),
        new(9999, 12, 31, 12, 0, 0, TimeSpan.Zero),
    ];

    public static TheoryData<string, string> DifferentialCases
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var locale in Locales)
            {
                foreach (var (name, _) in OptionSets)
                {
                    data.Add(locale, name);
                }
            }

            return data;
        }
    }

    public static TheoryData<string, string> RangeCases
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var locale in Locales)
            {
                foreach (var name in new[] { "default", "dateStyle long", "both medium", "weekday month day", "year month", "time", "tz short" })
                {
                    data.Add(locale, name);
                }
            }

            return data;
        }
    }

    [Fact]
    public void Usage()
    {
        #region DateTimeFormatter_Usage
        var date = new DateTimeOffset(2026, 1, 3, 13, 5, 0, TimeSpan.Zero);

        var formatter = DateTimeFormatter.Get("en-US", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium });
        Assert.Equal("Jan 3, 2026", formatter.Format(date));

        var french = DateTimeFormatter.Get("fr", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium });
        Assert.Equal("3 janv. 2026", french.Format(date));
        #endregion
    }

    [Fact]
    public void Fields()
    {
        #region DateTimeFormatter_Fields
        var options = new DateTimeFormatOptions { Weekday = DateTimeTextWidth.Long, Month = MonthDisplay.Long, Day = DateTimeNumericDisplay.Numeric };
        var date = new DateOnly(2026, 1, 3);
        Assert.Equal("Saturday, January 3", DateTimeFormatter.Get("en", options).Format(date));
        Assert.Equal("samedi 3 janvier", DateTimeFormatter.Get("fr", options).Format(date));
        Assert.Equal("1月3日土曜日", DateTimeFormatter.Get("ja", options).Format(date));
        #endregion
    }

    [Fact]
    public void TimeZones_Names()
    {
        #region DateTimeFormatter_TimeZones
        var instant = new DateTimeOffset(2026, 7, 14, 12, 0, 0, TimeSpan.Zero);
        var options = new DateTimeFormatOptions
        {
            Hour = DateTimeNumericDisplay.Numeric,
            Minute = DateTimeNumericDisplay.TwoDigit,
            TimeZoneName = TimeZoneNameDisplay.Long,
            TimeZone = "Europe/Paris",
        };
        Assert.Equal("2:00 PM Central European Summer Time", DateTimeFormatter.Get("en", options).Format(instant));

        // Without a time zone, an instant is displayed in its own offset
        var local = new DateTimeOffset(2026, 7, 14, 9, 30, 0, TimeSpan.FromHours(-4));
        var offset = DateTimeFormatter.Get("en", new DateTimeFormatOptions { TimeStyle = DateTimeStyle.Long });
        Assert.Equal("9:30:00 AM GMT-4", offset.Format(local));
        #endregion
    }

    [Fact]
    public void Ranges()
    {
        #region DateTimeFormatter_Ranges
        var formatter = DateTimeFormatter.Get("en", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium });
        Assert.Equal("Jan 3\u2009–\u20095, 2026", formatter.FormatRange(new DateOnly(2026, 1, 3), new DateOnly(2026, 1, 5))); // thin spaces
        Assert.Equal("Jan 3\u2009–\u2009Feb 5, 2026", formatter.FormatRange(new DateOnly(2026, 1, 3), new DateOnly(2026, 2, 5)));
        #endregion
    }

    [Fact]
    public void HourCycles()
    {
        #region DateTimeFormatter_HourCycle
        var time = new TimeOnly(13, 5);
        var options = new DateTimeFormatOptions { TimeStyle = DateTimeStyle.Short };
        Assert.Equal("1:05 PM", DateTimeFormatter.Get("en-US", options).Format(time));
        Assert.Equal("13:05", DateTimeFormatter.Get("en-US", options with { HourCycle = HourCycle.H23 }).Format(time));
        Assert.Equal("13:05", DateTimeFormatter.Get("en-US-u-hc-h23", options).Format(time));
        #endregion
    }

    [Fact(DisableParallelization = true)] // The cache is shared by all the tests
    public void Properties()
    {
        var formatter = DateTimeFormatter.Get("EN_us-u-nu-arab-ca-buddhist", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Short });
        Assert.Equal("en-US-u-nu-arab", formatter.Locale);
        Assert.Equal("M/d/yy", formatter.Pattern);
        Assert.Equal("١/٣/٢٦", formatter.Format(new DateOnly(2026, 1, 3)));
        Assert.Equal(DateTimeStyle.Short, formatter.Options.DateStyle);
        Assert.Same(formatter, DateTimeFormatter.Get("EN_us-u-nu-arab-ca-buddhist", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Short }));
        Assert.Equal(DateTimeFormatter.CldrVersion, Locale.CldrVersion);
    }

    [Fact(DisableParallelization = true)] // The cache is shared by all the tests
    public void Get_SharesTheFormatterOfASpelling()
    {
        var options = new DateTimeFormatOptions { TimeStyle = DateTimeStyle.Short, TimeZone = "europe/paris" };
        var formatter = DateTimeFormatter.Get("en-US", options);
        Assert.Same(formatter, DateTimeFormatter.Get("EN_us", options));
        Assert.Same(formatter, DateTimeFormatter.Get("en-US-x-private", options));
        Assert.Same(formatter, DateTimeFormatter.Get("en-US", options with { TimeZone = "Europe/Paris" }));
        Assert.Equal("Europe/Paris", formatter.Options.TimeZone);
        Assert.Equal("+05:30", DateTimeFormatter.Get("en", new DateTimeFormatOptions { TimeZone = "+0530" }).Options.TimeZone);
    }

    [Theory]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-TW-abcde", "zh-TW")]
    [InlineData("zh-HK-abcde", "zh-HK")]
    [InlineData("zh-Hant-TW-abcde", "zh-Hant-TW")]
    [InlineData("sr-ME-abcde-u-hc-h23", "sr-ME-u-hc-h23")]
    [InlineData("en-US-abcde", "en-US")]
    [InlineData("ca-ES-valencia", "ca-ES-valencia")]
    public void Locale_IgnoresTheVariantsWithoutData(string locale, string expected)
    {
        var formatter = DateTimeFormatter.Get(locale);
        Assert.Equal(expected, formatter.Locale);
        Assert.Equal(IntlOracle.Evaluate($$"""new Intl.DateTimeFormat("{{locale}}").resolvedOptions().locale"""), formatter.Locale);
    }

    [Theory]
    [InlineData("en-US-u-hc-h23", HourCycle.H23, "en-US-u-hc-h23", "13:05")]
    [InlineData("en-US-u-hc-h23", HourCycle.H12, "en-US", "1:05 PM")]
    [InlineData("en-US", HourCycle.H23, "en-US", "13:05")]
    public void HourCycle_OptionAndKeyword(string locale, HourCycle hourCycle, string expectedLocale, string expected)
    {
        var formatter = DateTimeFormatter.Get(locale, new DateTimeFormatOptions { TimeStyle = DateTimeStyle.Short, HourCycle = hourCycle });
        var oracle = IntlOracle.Evaluate($$"""new Intl.DateTimeFormat("{{locale}}", { timeStyle: "short", hourCycle: "{{hourCycle.ToString().ToLowerInvariant()}}" }).resolvedOptions().locale""");
        Assert.Equal(oracle, formatter.Locale);
        Assert.Equal(expectedLocale, formatter.Locale);
        Assert.Equal(expected, formatter.Format(new TimeOnly(13, 5)));
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Get_Culture()
    {
#pragma warning disable MFGS0001 // The test does not run in invariant globalization mode
        var culture = CultureInfo.GetCultureInfo("fr-CA", predefinedOnly: false);
#pragma warning restore MFGS0001
        Assert.Equal("fr-CA", DateTimeFormatter.Get(culture).Locale);
        Assert.Equal("und", DateTimeFormatter.Get(CultureInfo.InvariantCulture).Locale);
        Assert.Equal("fr-CA", DateTimeFormatter.Get(Locale.Get("fr-CA")).Locale);
    }

    [Fact]
    public void Format_DateTime()
    {
        var formatter = DateTimeFormatter.Get("en", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium, TimeStyle = DateTimeStyle.Medium, TimeZone = "UTC" });
        Assert.Equal("Jan 3, 2026, 1:05:00 PM", formatter.Format(new DateTime(2026, 1, 3, 13, 5, 0, DateTimeKind.Utc)));
        Assert.Equal("Jan 3, 2026, 1:05:00 PM\u2009–\u2009Jan 4, 2026, 1:05:00 PM", formatter.FormatRange(new DateTime(2026, 1, 3, 13, 5, 0, DateTimeKind.Utc), new DateTime(2026, 1, 4, 13, 5, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void Format_MissingFields()
    {
        var timeOnly = DateTimeFormatter.Get("en", new DateTimeFormatOptions { TimeStyle = DateTimeStyle.Short });
        Assert.Throws<InvalidOperationException>(() => timeOnly.Format(new DateOnly(2026, 1, 3)));
        Assert.Throws<InvalidOperationException>(() => timeOnly.FormatRange(new DateOnly(2026, 1, 3), new DateOnly(2026, 1, 4)));

        var dateOnly = DateTimeFormatter.Get("en", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Short });
        Assert.Throws<InvalidOperationException>(() => dateOnly.Format(new TimeOnly(13, 5)));
    }

    [Fact]
    public void Get_InvalidArguments()
    {
        Assert.Throws<ArgumentNullException>(() => DateTimeFormatter.Get((string)null!));
        Assert.Throws<ArgumentException>(() => DateTimeFormatter.Get("en--US"));
        Assert.Throws<ArgumentException>(() => DateTimeFormatter.Get("en", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Short, Hour = DateTimeNumericDisplay.Numeric }));
        Assert.Equal("options", Assert.Throws<ArgumentException>(() => DateTimeFormatter.Get("en", new DateTimeFormatOptions { TimeZone = "Mars/Olympus_Mons" })).ParamName);
        Assert.Throws<ArgumentException>(() => DateTimeFormatter.Get("en", new DateTimeFormatOptions { TimeZone = "+25:00" }));
        Assert.Throws<ArgumentException>(() => DateTimeFormatter.Get("en", new DateTimeFormatOptions { TimeZone = "\u221203:00" })); // the minus sign U+2212, as Intl
        Assert.Throws<ArgumentException>(() => DateTimeFormatter.Get("en", new DateTimeFormatOptions { TimeZone = "+0\0" }));
        Assert.Throws<ArgumentException>(() => DateTimeFormatter.Get("en", new DateTimeFormatOptions { TimeZone = "+00\0\0" }));
        Assert.Throws<ArgumentException>(() => DateTimeFormatter.Get("en", new DateTimeFormatOptions { TimeZone = "+00:0\0" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DateTimeFormatter.Get("en", new DateTimeFormatOptions { FractionalSecondDigits = 4 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DateTimeFormatter.Get("en", new DateTimeFormatOptions { Month = (MonthDisplay)42 }));
    }

    [Theory]
    [InlineData("+05:30")]
    [InlineData("+0530")]
    [InlineData("-08")]
    [InlineData("-03:00")]
    public void TimeZone_Offsets(string timeZone)
    {
        var formatter = DateTimeFormatter.Get("en", new DateTimeFormatOptions { Hour = DateTimeNumericDisplay.Numeric, TimeZoneName = TimeZoneNameDisplay.ShortOffset, TimeZone = timeZone });
        var expected = IntlOracle.Evaluate($$"""new Intl.DateTimeFormat("en", { hour: "numeric", timeZoneName: "shortOffset", timeZone: "{{timeZone}}" }).format(new Date(Date.UTC(2026, 0, 3, 13)))""");
        Assert.Equal(expected, formatter.Format(new DateTimeOffset(2026, 1, 3, 13, 0, 0, TimeSpan.Zero)));
    }

    [Theory]
    [MemberData(nameof(DifferentialCases))]
    public void SameAsIntlDateTimeFormat(string locale, string optionSet)
    {
        var json = OptionSets.Single(set => set.Name == optionSet).Options;
        foreach (var timeZone in TimeZones)
        {
            var options = ParseOptions(json) with { TimeZone = timeZone };
            var formatter = DateTimeFormatter.Get(locale, options);
            var expected = IntlOracle.Evaluate($$"""
                const dtf = new Intl.DateTimeFormat("{{locale}}", { ...{{json}}, timeZone: "{{timeZone}}" });
                JSON.stringify([dtf.resolvedOptions().locale, {{string.Join(", ", Instants.Select(instant => "dtf.format(new Date(" + instant.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + "))"))}}])
                """);
            var values = JsonSerializer.Deserialize<string[]>(expected)!;
            Assert.Equal(values[0], formatter.Locale);
            for (var i = 0; i < Instants.Length; i++)
            {
                Assert.Equal(values[i + 1], formatter.Format(Instants[i]));
            }
        }
    }

    [Theory]
    [MemberData(nameof(DifferentialCases))]
    public void SameAsTemporalPlainValues(string locale, string optionSet)
    {
        var json = OptionSets.Single(set => set.Name == optionSet).Options;
        var formatter = DateTimeFormatter.Get(locale, ParseOptions(json));
        var expected = IntlOracle.Evaluate($$"""
            const dtf = new Intl.DateTimeFormat("{{locale}}", {{json}});
            function format(value) {
              try { return dtf.format(value); } catch (e) { return null; }
            }
            JSON.stringify([
              format(Temporal.PlainDate.from("2026-01-03")),
              format(Temporal.PlainDate.from("0001-01-01")),
              format(Temporal.PlainTime.from("13:05:09.045")),
              format(Temporal.PlainTime.from("00:30")),
            ])
            """);
        var values = JsonSerializer.Deserialize<string?[]>(expected)!;
        AssertSame(values[0], () => formatter.Format(new DateOnly(2026, 1, 3)));
        AssertSame(values[1], () => formatter.Format(new DateOnly(1, 1, 1)));
        AssertSame(values[2], () => formatter.Format(new TimeOnly(13, 5, 9, 45)));
        AssertSame(values[3], () => formatter.Format(new TimeOnly(0, 30)));

        static void AssertSame(string? expected, Func<string> format)
        {
            if (expected is null)
            {
                Assert.Throws<InvalidOperationException>(() => format());
            }
            else
            {
                Assert.Equal(expected, format());
            }
        }
    }

    [Theory]
    [MemberData(nameof(RangeCases))]
    public void SameAsIntlFormatRange(string locale, string optionSet)
    {
        var json = OptionSets.Single(set => set.Name == optionSet).Options;
        (DateTimeOffset Start, DateTimeOffset End)[] ranges =
        [
            (Instants[0], Instants[0]),
            (Instants[0], Instants[0].AddHours(3)),
            (Instants[0], Instants[0].AddDays(2)),
            (Instants[0], Instants[0].AddDays(40)),
            (Instants[0], Instants[0].AddYears(1)),
            (Instants[1], Instants[1].AddMinutes(1)),
        ];

        foreach (var timeZone in TimeZones)
        {
            var formatter = DateTimeFormatter.Get(locale, ParseOptions(json) with { TimeZone = timeZone });
            var expected = IntlOracle.Evaluate($$"""
                const dtf = new Intl.DateTimeFormat("{{locale}}", { ...{{json}}, timeZone: "{{timeZone}}" });
                JSON.stringify([{{string.Join(", ", ranges.Select(range => "dtf.formatRange(new Date(" + range.Start.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + "), new Date(" + range.End.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + "))"))}}])
                """);
            var values = JsonSerializer.Deserialize<string[]>(expected)!;
            for (var i = 0; i < ranges.Length; i++)
            {
                Assert.Equal(values[i], formatter.FormatRange(ranges[i].Start, ranges[i].End));
            }
        }
    }

    // The expected texts are the ones of Intl.DateTimeFormat in Node.js (ICU 78.2), with a space instead of U+202F
    [Theory]
    [InlineData("en", """{"timeZoneName":"long"}""", 40, "1/3/2026, Eastern Standard Time")]
    [InlineData("en", """{"timeZoneName":"long"}""", 120, "1/3/2026, Eastern Standard Time")]
    [InlineData("en", """{"timeZoneName":"long"}""", 300, "1/3/2026, Eastern Standard Time")]
    [InlineData("en", """{"timeZoneName":"long"}""", 2880, "1/3/2026, Eastern Standard Time\u2009–\u20091/5/2026, Eastern Standard Time")]
    [InlineData("en", """{"year":"numeric","month":"long","day":"numeric","timeZoneName":"long"}""", 120, "January 3, 2026 at Eastern Standard Time")]
    [InlineData("en", """{"year":"numeric","month":"long","day":"numeric","timeZoneName":"long"}""", 263520, "January 3, 2026 at Eastern Standard Time\u2009–\u2009July 5, 2026 at Eastern Daylight Time")]
    [InlineData("en", """{"year":"numeric","month":"numeric","timeZoneName":"long"}""", 2880, "1/2026, Eastern Standard Time")]
    [InlineData("en", """{"timeZoneName":"longGeneric"}""", 300, "1/3/2026, Eastern Time")]
    [InlineData("en", """{"timeZoneName":"shortOffset"}""", 120, "1/3/2026, GMT-5")]
    [InlineData("en", """{"year":"numeric","month":"short","day":"numeric","timeZoneName":"longOffset"}""", 300, "Jan 3, 2026, GMT-05:00")]
    [InlineData("en", """{"hour":"numeric","timeZoneName":"long"}""", 40, "8 AM Eastern Standard Time")]
    [InlineData("en", """{"hour":"numeric","timeZoneName":"long"}""", 120, "8\u2009–\u200910 AM EST")]
    [InlineData("en", """{"hour":"numeric","timeZoneName":"long"}""", 2880, "1/3/2026, 8 AM Eastern Standard Time\u2009–\u20091/5/2026, 8 AM Eastern Standard Time")]
    [InlineData("en", """{"year":"numeric","month":"short","day":"numeric","hour":"numeric","timeZoneName":"long"}""", 40, "Jan 3, 2026, 8 AM Eastern Standard Time")]
    [InlineData("fr", """{"timeZoneName":"long"}""", 120, "03/01/2026 heure normale de l’Est nord-américain")]
    [InlineData("ja", """{"hour":"numeric","timeZoneName":"long"}""", 40, "8時 米国東部標準時")]
    public void FormatRange_TimeZoneName(string locale, string options, int minutes, string expected)
    {
        var formatter = DateTimeFormatter.Get(locale, ParseOptions(options) with { TimeZone = "America/New_York" });
        var start = new DateTimeOffset(2026, 1, 3, 13, 5, 0, TimeSpan.Zero);
        Assert.Equal(expected, formatter.FormatRange(start, start.AddMinutes(minutes)));
    }

    private static DateTimeFormatOptions ParseOptions(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new DateTimeFormatOptions
        {
            DateStyle = GetString("dateStyle") is { } dateStyle ? Enum.Parse<DateTimeStyle>(dateStyle, ignoreCase: true) : null,
            TimeStyle = GetString("timeStyle") is { } timeStyle ? Enum.Parse<DateTimeStyle>(timeStyle, ignoreCase: true) : null,
            Weekday = GetWidth("weekday"),
            Era = GetWidth("era"),
            Year = GetNumeric("year"),
            Month = GetString("month") switch
            {
                null => null,
                "2-digit" => MonthDisplay.TwoDigit,
                var value => Enum.Parse<MonthDisplay>(value, ignoreCase: true),
            },
            Day = GetNumeric("day"),
            DayPeriod = GetWidth("dayPeriod"),
            Hour = GetNumeric("hour"),
            Minute = GetNumeric("minute"),
            Second = GetNumeric("second"),
            FractionalSecondDigits = root.TryGetProperty("fractionalSecondDigits", out var digits) ? digits.GetInt32() : null,
            TimeZoneName = GetString("timeZoneName") is { } timeZoneName ? Enum.Parse<TimeZoneNameDisplay>(timeZoneName, ignoreCase: true) : null,
            HourCycle = GetString("hourCycle") is { } hourCycle ? Enum.Parse<HourCycle>(hourCycle, ignoreCase: true) : null,
        };

        string? GetString(string name) => root.TryGetProperty(name, out var value) ? value.GetString() : null;

        DateTimeTextWidth? GetWidth(string name) => GetString(name) is { } value ? Enum.Parse<DateTimeTextWidth>(value, ignoreCase: true) : null;

        DateTimeNumericDisplay? GetNumeric(string name) => GetString(name) switch
        {
            null => null,
            "2-digit" => DateTimeNumericDisplay.TwoDigit,
            _ => DateTimeNumericDisplay.Numeric,
        };
    }

    [Fact]
    public void Format_SameAsIcu()
    {
        var instant = new DateTimeOffset(2026, 1, 3, 14, 5, 9, TimeSpan.Zero);
        var fields = new Dictionary<string, DateTimeFormatOptions>(StringComparer.Ordinal)
        {
            ["yMd"] = new() { Year = DateTimeNumericDisplay.Numeric, Month = MonthDisplay.Numeric, Day = DateTimeNumericDisplay.Numeric },
            ["yMMMd"] = new() { Year = DateTimeNumericDisplay.Numeric, Month = MonthDisplay.Short, Day = DateTimeNumericDisplay.Numeric },
            ["yMMMMEEEEd"] = new() { Year = DateTimeNumericDisplay.Numeric, Month = MonthDisplay.Long, Weekday = DateTimeTextWidth.Long, Day = DateTimeNumericDisplay.Numeric },
            ["MMMd"] = new() { Month = MonthDisplay.Short, Day = DateTimeNumericDisplay.Numeric },
            ["yMMM"] = new() { Year = DateTimeNumericDisplay.Numeric, Month = MonthDisplay.Short },
            ["jm"] = new() { Hour = DateTimeNumericDisplay.Numeric, Minute = DateTimeNumericDisplay.Numeric },
            ["jmB"] = new() { Hour = DateTimeNumericDisplay.Numeric, Minute = DateTimeNumericDisplay.Numeric, DayPeriod = DateTimeTextWidth.Short },
            ["ms"] = new() { Minute = DateTimeNumericDisplay.Numeric, Second = DateTimeNumericDisplay.Numeric },
        };

        IcuTexts.AssertSameTexts(DateTimeFormatter.CldrVersion, (locale, parts) =>
        {
            var options = parts[0] switch
            {
                "date" => new DateTimeFormatOptions { DateStyle = Enum.Parse<DateTimeStyle>(parts[1], ignoreCase: true) },
                "time" => new DateTimeFormatOptions { TimeStyle = Enum.Parse<DateTimeStyle>(parts[1], ignoreCase: true) },
                "fields" or "range" => fields[parts[1]],
                "longOffset" => new DateTimeFormatOptions { Hour = DateTimeNumericDisplay.Numeric, TimeZoneName = TimeZoneNameDisplay.LongOffset, TimeZone = parts[1] },
                "shortOffset" => new DateTimeFormatOptions { Hour = DateTimeNumericDisplay.Numeric, TimeZoneName = TimeZoneNameDisplay.ShortOffset, TimeZone = parts[1] },
                _ => throw new InvalidOperationException("Unknown case: " + parts[0]),
            };

            var formatter = DateTimeFormatter.Get(locale + "-u-ca-gregory", options with { TimeZone = options.TimeZone ?? "UTC" });
            return parts[0] is "range" ? formatter.FormatRange(instant, instant.AddMilliseconds(double.Parse(parts[2], CultureInfo.InvariantCulture))) : formatter.Format(instant);
        },
        normalizeIcuText: text => text.Replace('\u202F', ' '), // as the package, and Intl.DateTimeFormat in the browsers
        [
            new("ICU has no data for Coptic", difference => difference.Locale is "cop" or "cop-EG"),
            new("Intl.DateTimeFormat and the package choose the pattern of a range with the fields of the pattern of a date, where the month is a number in these languages", difference => difference.Case is ["range", "yMMMd", _] && difference.Locale.Split('-')[0] is "cs" or "fi" or "ja" or "lt" or "pt" or "sk" or "yue" or "zh"),
            new("ICU does not use the time formats of the CLDR when the region is not in the name of the locale that has the data", difference => difference.Locale is "kok-IN" or "zh-MY" && difference.Case[0] is "time"),
            new("ICU uses the Latin script of sr-ME, whatever the script of the tag", difference => difference is { Locale: "sr-Cyrl-ME", Case: ["time", "full"] }),
        ]);
    }

    [Theory]
    [MemberData(nameof(GlobalizationTestHelpers.Locales), MemberType = typeof(GlobalizationTestHelpers))]
    public void Get_FindsTheDataOfTheLocale(string locale, string expected)
    {
        foreach (var options in new[] { new DateTimeFormatOptions { DateStyle = DateTimeStyle.Full, TimeStyle = DateTimeStyle.Short, TimeZone = "UTC" }, new DateTimeFormatOptions { DateStyle = DateTimeStyle.Short, TimeStyle = DateTimeStyle.Medium, TimeZone = "UTC" } })
        {
            var formatter = DateTimeFormatter.Get(locale, options);
            var expectedFormatter = DateTimeFormatter.Get(expected, options);
            Assert.Equal(expectedFormatter.Format(Instants[0]), formatter.Format(Instants[0]));
            Assert.Equal(expectedFormatter.FormatRange(Instants[0], Instants[1]), formatter.FormatRange(Instants[0], Instants[1]));
            Assert.Equal(expected is "und", formatter.Locale is "und");
        }
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Get_CulturesHaveData()
    {
        GlobalizationTestHelpers.AssertCulturesHaveData(culture => DateTimeFormatter.Get(culture).Locale);
    }

    [Fact]
    public void Get_NorwegianBokmal()
    {
        Assert.Equal("3. januar 2026", DateTimeFormatter.Get("nb-NO", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Long }).Format(new DateOnly(2026, 1, 3)));
    }

    [Theory]
    [InlineData("pa-PK")]
    [InlineData("uz-AF")]
    [InlineData("uz-Cyrl")]
    [InlineData("az-Cyrl")]
    public void Get_DoesNotUseTheDataOfAnotherScript(string locale)
    {
        Assert.Equal("2026 M01 3", DateTimeFormatter.Get(locale, new DateTimeFormatOptions { DateStyle = DateTimeStyle.Long }).Format(new DateOnly(2026, 1, 3)));
    }

    [Theory]
    [InlineData("ur-IN", "hour minute", "۲:۰۵ PM", "۲:۰۵\u2013۵:۱۰ PM")]
    [InlineData("en-DK", "hour minute dayPeriod", "2:05 in the afternoon", null)]
    [InlineData("en-FI", "hour minute dayPeriod", "2:05 in the afternoon", null)]
    [InlineData("ms-ID", "minute second", "05:09", null)]
    [InlineData("da", "hour minute", "14.05", "14.05\u201317.10")]
    [InlineData("fi", "hour minute", "14.05", "14.05\u201317.10")]
    public void Format_TimeSeparator(string locale, string fields, string expected, string? expectedRange)
    {
        var formatter = DateTimeFormatter.Get(locale, new DateTimeFormatOptions
        {
            Hour = fields.Contains("hour", StringComparison.Ordinal) ? DateTimeNumericDisplay.Numeric : null,
            Minute = DateTimeNumericDisplay.Numeric,
            Second = fields.Contains("second", StringComparison.Ordinal) ? DateTimeNumericDisplay.Numeric : null,
            DayPeriod = fields.Contains("dayPeriod", StringComparison.Ordinal) ? DateTimeTextWidth.Short : null,
            HourCycle = fields.Contains("dayPeriod", StringComparison.Ordinal) ? HourCycle.H12 : null,
            TimeZone = "UTC",
        });
        var start = new DateTimeOffset(2026, 1, 3, 14, 5, 9, TimeSpan.Zero);
        Assert.Equal(expected, formatter.Format(start));
        if (expectedRange is not null)
        {
            Assert.Equal(expectedRange, formatter.FormatRange(start, start.AddMinutes(185)));
        }
    }

    [Theory]
    [InlineData("cs", "Asia/Kathmandu", "GMT+05:45", "GMT+5:45")]
    [InlineData("cs", "America/St_Johns", "GMT-03:30", "GMT-3:30")]
    [InlineData("cs", "America/New_York", "GMT-05:00", "GMT-5")]
    [InlineData("fi", "Asia/Kathmandu", "UTC+05.45", "UTC+5.45")]
    [InlineData("fi", "America/St_Johns", "UTC-03.30", "UTC-3.30")]
    [InlineData("en", "Asia/Kathmandu", "GMT+05:45", "GMT+5:45")]
    [InlineData("he", "America/New_York", "GMT-05:00\u200E\u200E", "GMT-5\u200E")]
    public void Format_Offsets(string locale, string timeZone, string expectedLong, string expectedShort)
    {
        var instant = new DateTimeOffset(2026, 1, 3, 14, 5, 9, TimeSpan.Zero);
        var options = new DateTimeFormatOptions { Hour = DateTimeNumericDisplay.Numeric, TimeZone = timeZone, TimeZoneName = TimeZoneNameDisplay.LongOffset };
        Assert.EndsWith(" " + expectedLong, DateTimeFormatter.Get(locale, options).Format(instant));
        Assert.EndsWith(" " + expectedShort, DateTimeFormatter.Get(locale, options with { TimeZoneName = TimeZoneNameDisplay.ShortOffset }).Format(instant));
    }

    [Fact]
    public void Get_AllocatesNothing()
    {
        var options = new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium, TimeZone = "Europe/Paris" };
        GlobalizationTestHelpers.AssertAllocatesNothing(() => DateTimeFormatter.Get("en-US"));
        GlobalizationTestHelpers.AssertAllocatesNothing(() => DateTimeFormatter.Get("ar-EG-u-nu-latn", options));
    }

    [Fact(DisableParallelization = true)] // The cache is shared by all the tests
    public void Get_MoreTimeZonesThanTheCacheKeeps()
    {
        var formatter = DateTimeFormatter.Get("en-AU");
        for (var offset = 0; offset < 1200; offset++)
        {
            var timeZone = string.Create(CultureInfo.InvariantCulture, $"+{offset / 60:D2}:{offset % 60:D2}");
            Assert.Equal(timeZone, DateTimeFormatter.Get("en", new DateTimeFormatOptions { TimeZone = timeZone }).Options.TimeZone);
        }

        Assert.NotSame(formatter, DateTimeFormatter.Get("en-AU"));
        Assert.Equal(formatter.Format(Instants[0]), DateTimeFormatter.Get("en-AU").Format(Instants[0]));
    }
}
