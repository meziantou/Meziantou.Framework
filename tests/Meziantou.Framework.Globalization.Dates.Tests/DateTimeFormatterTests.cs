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

    [Fact]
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

    [Fact]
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
}
