using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Globalization.Fuzz;

/// <summary>The dates: the options, the time zones and the values of the formats.</summary>
public static class DateTimeFormatterFuzzTargets
{
    // Languages with other digits, other calendars by default, other hour cycles and right-to-left scripts
    private static readonly string[] Locales = ["en", "en-GB", "fr", "de", "ar-EG", "ar-EG-u-nu-latn", "fa", "he", "hi", "ja", "zh-TW", "ko", "th", "ru", "en-US-u-hc-h23", "und"];

    private static readonly string[] TimeZones = ["UTC", "Europe/Paris", "America/Los_Angeles", "Asia/Kolkata", "Australia/Lord_Howe", "Pacific/Chatham", "America/St_Johns", "+05:45", "-12:00"];

    private static readonly string[] TimeZoneInputs =
    [
        "UTC", "utc", "Europe/Paris", "europe/paris", "US/Pacific", "Etc/GMT+5", "Asia/Calcutta", "+05:30", "+0530", "-08", "+24:00", "+05:60", "+5", "", "Mars/Base",
        "+0\0", "+00\0\0", "+00:0\0", "−03:00", "Z", "GMT", "America/Argentina/Buenos_Aires", "Antarctica/Troll",
    ];

    private static readonly string[] TimeZoneTokens = ["/", "+", "-", ":", "Europe", "America", "Etc", "GMT", "UTC", "00", "30", "\0"];

    // The tags of the unit tests: aliases, likely scripts, other scripts than the one of the data, extensions, and tags that are not well-formed
    private static readonly string[] LocaleTags =
    [
        "en", "EN_us", "en-UK", "en-Latn-GB", "en-GB-oxendict", "en-GB-x-private", "nb-NO", "iw-IL", "sh", "zh-TW", "zh-Hant-MY", "sr-Cyrl-ME", "pa-PK", "ur-Aran-PK", "uz-Cyrl-UZ", "pt-Latn-PT",
        "ar-EG", "ar-EG-u-nu-latn", "en-u-nu-thai", "en-u-nu", "en-US-u-hc-h23-nu-arab", "en-t-fr-u-nu-deva", "en-a-bbb-x-u-nu-thai", "ja-Latn-hepburn-heploc", "art-lojban", "xx", "und", "", "-",
        "en-", "en--US", "en-u-attr0-attr1-attr2-nu-beng", "x-private", "Latn", "root", "en-GB-u-" + string.Join('-', Enumerable.Range(0, 40).Select(i => $"attr{i}")),
    ];

    private static readonly string[] LocaleTokens = ["-", "_", "u", "x", "t", "nu", "ca", "hc", "h23", "latn", "arab", "thai", "en", "UK", "GB", "Latn", "Cyrl", "Hant", "419", "und", "iw", "nb", "gregory"];

    /// <summary>
    /// The input is a byte that picks the locale, three bytes of options (a style or the fields, the time zone), the ticks of an instant, then the
    /// minutes to the end of a range. The options are valid or rejected, the text of an instant is the text of the range from the instant to itself, and a range
    /// whose difference is not displayed is a single text.
    /// </summary>
    [FuzzTarget("date-format", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void Format(ReadOnlySpan<byte> data)
    {
        var locale = FuzzReader.Pick(Locales, FuzzReader.ReadByte(ref data));
        var styles = FuzzReader.ReadByte(ref data);
        var fields = FuzzReader.ReadByte(ref data);
        var widths = FuzzReader.ReadByte(ref data);
        long ticks = 0;
        for (var i = 0; i < 8; i++)
        {
            ticks = (ticks << 8) | FuzzReader.ReadByte(ref data);
        }

        var minutes = (FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data);

        var options = new DateTimeFormatOptions
        {
            DateStyle = (styles & 0x07) is var dateStyle and < 4 ? (DateTimeStyle)dateStyle : null,
            TimeStyle = ((styles >> 3) & 0x07) is var timeStyle and < 4 ? (DateTimeStyle)timeStyle : null,
            Weekday = (fields & 0x01) != 0 ? (DateTimeTextWidth)(widths % 3) : null,
            Era = (fields & 0x02) != 0 ? (DateTimeTextWidth)(widths / 3 % 3) : null,
            Year = (fields & 0x04) != 0 ? (DateTimeNumericDisplay)(widths & 1) : null,
            Month = (fields & 0x08) != 0 ? (MonthDisplay)(widths % 5) : null,
            Day = (fields & 0x10) != 0 ? (DateTimeNumericDisplay)((widths >> 1) & 1) : null,
            Hour = (fields & 0x20) != 0 ? (DateTimeNumericDisplay)((widths >> 2) & 1) : null,
            Minute = (fields & 0x40) != 0 ? DateTimeNumericDisplay.TwoDigit : null,
            Second = (fields & 0x80) != 0 ? (DateTimeNumericDisplay)((widths >> 3) & 1) : null,
            FractionalSecondDigits = (styles >> 6) is var digits and > 0 ? digits : null,
            TimeZoneName = (widths >> 5) is var timeZoneName and < 6 ? (TimeZoneNameDisplay)timeZoneName : null,
            HourCycle = (widths >> 4 & 1) != 0 ? (HourCycle)(styles % 4) : null,
            TimeZone = FuzzReader.Pick(TimeZones, (byte)(widths ^ fields)),
        };

        var hasFields = options.Weekday is not null || options.Era is not null || options.Year is not null || options.Month is not null || options.Day is not null
            || options.Hour is not null || options.Minute is not null || options.Second is not null || options.FractionalSecondDigits is not null || options.TimeZoneName is not null;
        DateTimeFormatter formatter;
        try
        {
            formatter = DateTimeFormatter.Get(locale, options);
        }
        catch (ArgumentException)
        {
            FuzzAssert.True(hasFields && (options.DateStyle is not null || options.TimeStyle is not null), "Valid options are rejected");
            return;
        }

        FuzzAssert.False(hasFields && (options.DateStyle is not null || options.TimeStyle is not null), "A style combined with fields is accepted");

        var value = new DateTimeOffset(new DateTime((long)((ulong)ticks % ((ulong)DateTime.MaxValue.Ticks + 1)), DateTimeKind.Utc));
        var text = formatter.Format(value);
        FuzzAssert.True(text.Length > 0, "The text is empty");
        FuzzAssert.Equal(text, formatter.FormatRange(value, value), "The range of an instant to itself is not the instant");
        FuzzAssert.Equal(text, formatter.Format(value.UtcDateTime), "The DateTime and the DateTimeOffset differ");
        CheckRange(formatter, options, locale, value, minutes);

        var date = DateOnly.FromDateTime(value.UtcDateTime);
        try
        {
            var dateText = formatter.Format(date);
            FuzzAssert.Equal(dateText, formatter.FormatRange(date, date), "The range of a date to itself is not the date");
        }
        catch (InvalidOperationException)
        {
            FuzzAssert.True(options.TimeStyle is not null || options.Hour is not null || options.Minute is not null || options.Second is not null || options.FractionalSecondDigits is not null, "A date is rejected by options with date fields");
        }

        try
        {
            FuzzAssert.True(formatter.Format(TimeOnly.FromDateTime(value.UtcDateTime)).Length > 0, "The text of the time is empty");
        }
        catch (InvalidOperationException)
        {
            FuzzAssert.True(options.DateStyle is not null || options.Weekday is not null || options.Era is not null || options.Year is not null || options.Month is not null || options.Day is not null, "A time is rejected by options with time fields");
        }
    }

    // Two times of the same day that have the same text: their difference is smaller than the displayed fields, so the range is this text.
    // It is not the case when a field of the time is displayed without the larger ones ("05:09 – 05:09", an hour later), as in ICU.
    private static void CheckRange(DateTimeFormatter formatter, DateTimeFormatOptions options, string locale, DateTimeOffset value, int minutes)
    {
        if (value > DateTimeOffset.MaxValue.AddMinutes(-minutes))
            return;

        var end = value.AddMinutes(minutes);
        var range = formatter.FormatRange(value, end);
        FuzzAssert.True(range.Length > 0, "The text of the range is empty");

        var hasSecond = options.Second is not null || options.FractionalSecondDigits is not null;
        if ((options.Hour is null && (options.Minute is not null || hasSecond)) || (options.Minute is null && hasSecond))
            return;

        var day = DateTimeFormatter.Get(locale, new DateTimeFormatOptions { DateStyle = DateTimeStyle.Full, TimeZone = options.TimeZone });
        var text = formatter.Format(value);
        if (day.Format(value) == day.Format(end) && text == formatter.Format(end))
        {
            FuzzAssert.Equal(text, range, "A difference that is not displayed changes the text of the range");
        }
    }

    /// <summary>The input is a time zone: an identifier of the database or an offset is accepted, another text is rejected with an ArgumentException.</summary>
    [FuzzTarget("date-time-zone", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetTimeZoneSeeds))]
    [FuzzDictionary(nameof(TimeZoneTokens))]
    internal static void TimeZone(string text)
    {
        DateTimeFormatter formatter;
        try
        {
            formatter = DateTimeFormatter.Get("en", new DateTimeFormatOptions { Hour = DateTimeNumericDisplay.Numeric, TimeZoneName = TimeZoneNameDisplay.LongOffset, TimeZone = text });
        }
        catch (ArgumentException)
        {
            return;
        }

        if (text[0] is '+' or '-')
        {
            FuzzAssert.True(text.Skip(1).All(c => char.IsAsciiDigit(c) || c is ':'), "An offset with another character than digits and a colon is accepted");
        }

        var instant = new DateTimeOffset(2026, 1, 3, 12, 0, 0, TimeSpan.Zero);
        FuzzAssert.True(formatter.Format(instant).Contains("GMT", StringComparison.Ordinal), "The offset is not displayed");
    }

    /// <summary>
    /// The input is the language tag of the locale. A tag is accepted when Locale accepts it, and the formatter does not depend on the spelling
    /// of the tag: its case, its separators, its canonical form and its private subtags change nothing.
    /// </summary>
    [FuzzTarget("date-locale", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetLocaleSeeds))]
    [FuzzDictionary(nameof(LocaleTokens))]
    internal static void LocaleTag(string text)
    {
        var options = new DateTimeFormatOptions { DateStyle = DateTimeStyle.Full, TimeStyle = DateTimeStyle.Full, TimeZone = "Asia/Kolkata" };
        DateTimeFormatter formatter;
        try
        {
            formatter = DateTimeFormatter.Get(text, options);
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(Locale.TryGet(text, out _), "A well-formed tag is rejected");
            return;
        }

        FuzzAssert.True(Locale.TryGet(text, out var locale), "A tag that is not well-formed is accepted");
        CheckSame(formatter, DateTimeFormatter.Get(locale.Name, options), "The canonical form");
        CheckSame(formatter, DateTimeFormatter.Get(locale, options), "The locale");
        CheckSame(formatter, DateTimeFormatter.Get(ToUpperAscii(text).Replace('-', '_'), options), "The case");
        CheckSame(formatter, DateTimeFormatter.Get(formatter.Locale, options), "The resolved locale");
        if (!text.Contains('x', StringComparison.OrdinalIgnoreCase))
            CheckSame(formatter, DateTimeFormatter.Get(text + "-x-private", options), "A private subtag");
    }

    private static void CheckSame(DateTimeFormatter expected, DateTimeFormatter actual, string change)
    {
        var instant = new DateTimeOffset(2026, 1, 3, 14, 5, 9, TimeSpan.Zero);
        FuzzAssert.Equal(expected.Locale, actual.Locale, change + " changes the locale");
        FuzzAssert.Equal(expected.Format(instant), actual.Format(instant), change + " changes the text");
        FuzzAssert.Equal(expected.FormatRange(instant, instant.AddDays(2)), actual.FormatRange(instant, instant.AddDays(2)), change + " changes the text of a range");
    }

    // The tags are ASCII: ToUpperInvariant would also change other letters
    private static string ToUpperAscii(string text) => string.Concat(text.Select(c => char.IsAsciiLetterLower(c) ? char.ToUpperInvariant(c) : c));

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        long[] ticks = [0, 638_712_000_000_000_000, 630_822_815_999_990_000, DateTime.MaxValue.Ticks, 621_355_968_000_000_000];
        byte[][] options =
        [
            [0xFF, 0x00, 0x00], [0x09, 0x00, 0x00], [0x3F, 0xFF, 0x00], [0xFF, 0x1C, 0x00], [0xFF, 0x60, 0x20], [0xFF, 0xE0, 0x10], [0xFF, 0xFF, 0xFF],
            [0x40, 0x00, 0x00], [0x02, 0x20, 0x00], [0xC7, 0x80, 0xA0],
            [0x3F, 0x1C, 0x20], [0x3F, 0x00, 0x20], [0x3F, 0x20, 0x20], [0x3F, 0x3C, 0xA0], [0x3F, 0x0C, 0x60],
        ];
        for (var i = 0; i < options.Length; i++)
        {
            var tick = ticks[i % ticks.Length];
            byte[] data = [(byte)i, .. options[i], .. BitConverter.GetBytes(tick).Reverse()];
            yield return ($"date-{i}", data);

            foreach (var minutes in new[] { 40, 120, 300, 2880 })
            {
                yield return ($"range-{i}-{minutes}", [.. data, (byte)(minutes >> 8), (byte)minutes]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTimeZoneSeeds()
    {
        for (var i = 0; i < TimeZoneInputs.Length; i++)
        {
            yield return FuzzSeed.FromText($"time-zone-{i}", TimeZoneInputs[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLocaleSeeds()
    {
        for (var i = 0; i < LocaleTags.Length; i++)
        {
            yield return FuzzSeed.FromText($"locale-{i}", LocaleTags[i]);
        }
    }
}
