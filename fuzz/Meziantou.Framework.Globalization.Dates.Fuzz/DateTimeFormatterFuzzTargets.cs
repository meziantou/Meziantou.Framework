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
        "−03:00", "Z", "GMT", "America/Argentina/Buenos_Aires", "Antarctica/Troll",
    ];

    private static readonly string[] TimeZoneTokens = ["/", "+", "-", ":", "Europe", "America", "Etc", "GMT", "UTC", "00", "30"];

    /// <summary>
    /// The input is a byte that picks the locale, three bytes of options (a style or the fields, the time zone), then the ticks of an instant.
    /// The options are valid or rejected, and the text of an instant is the text of the range from the instant to itself.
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

        var instant = new DateTimeOffset(2026, 1, 3, 12, 0, 0, TimeSpan.Zero);
        FuzzAssert.True(formatter.Format(instant).Contains("GMT", StringComparison.Ordinal), "The offset is not displayed");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        long[] ticks = [0, 638_712_000_000_000_000, 630_822_815_999_990_000, DateTime.MaxValue.Ticks, 621_355_968_000_000_000];
        byte[][] options =
        [
            [0xFF, 0x00, 0x00], [0x09, 0x00, 0x00], [0x3F, 0xFF, 0x00], [0xFF, 0x1C, 0x00], [0xFF, 0x60, 0x20], [0xFF, 0xE0, 0x10], [0xFF, 0xFF, 0xFF],
            [0x40, 0x00, 0x00], [0x02, 0x20, 0x00], [0xC7, 0x80, 0xA0],
        ];
        for (var i = 0; i < options.Length; i++)
        {
            var tick = ticks[i % ticks.Length];
            byte[] data = [(byte)i, .. options[i], .. BitConverter.GetBytes(tick).Reverse()];
            yield return ($"date-{i}", data);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTimeZoneSeeds()
    {
        for (var i = 0; i < TimeZoneInputs.Length; i++)
        {
            yield return FuzzSeed.FromText($"time-zone-{i}", TimeZoneInputs[i]);
        }
    }
}
