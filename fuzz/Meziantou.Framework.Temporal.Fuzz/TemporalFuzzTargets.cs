using System.Buffers.Binary;
using System.Text;
using System.Text.Unicode;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Temporal.Fuzz;

/// <summary>The RFC 9557 strings of the types, and the invariants of their arithmetic, rounding and time zones.</summary>
public static class TemporalFuzzTargets
{
    private static readonly string[] TimeZones = ["UTC", "Europe/Paris", "America/New_York", "America/Santiago", "Asia/Kolkata", "Australia/Lord_Howe", "Pacific/Apia", "Africa/Casablanca", "Antarctica/Troll", "Europe/Dublin", "+05:45", "-12:00"];

    private static readonly string[] Calendars = ["iso8601", "gregory", "japanese", "buddhist", "roc", "hebrew", "islamic-civil", "islamic-tbla", "islamic-umalqura", "chinese", "dangi", "persian", "indian", "coptic", "ethiopic", "ethioaa"];

    /// <summary>The number of bytes that describe the rules of a custom time zone.</summary>
    private const int CustomTimeZoneLength = 9;

    private static readonly string[] CustomTimeZoneIds = ["Custom/Zone", "+01:00", "Zone é"];

    private static readonly string[] Tokens =
    [
        "T", "Z", "z", "t", " ", "-", "+", ":", ".", ",", "−", "--", "[", "]", "[!", "=", "u-ca=", "[u-ca=", "[!u-ca=", "[_foo=bar]",
        "P", "PT", "Y", "M", "W", "D", "H", "S", "-P", "+P",
        "iso8601", "gregory", "hebrew", "japanese", "chinese", "islamic-umalqura",
        "UTC", "Etc/GMT+5", "Europe/Paris", "America/New_York", "Asia/Calcutta", "+05:30", "-00:00",
        "2024", "+275760", "-271821", "000000", "1972", "02", "29", "12", "23", "59", "60", "24", "00", "999999999", "M05L", "W53",
    ];

    private static readonly string[] Texts =
    [
        "2024-01-03", "2024-02-29", "+275760-09-13", "-271821-04-19", "2024-01-03T13:05:30.123456789", "2024-01-03T13:05:30,5Z", "20240103T130530",
        "2024-01-03[u-ca=hebrew]", "2024-01-03T10:00[!u-ca=japanese]", "2024-01", "2024-02-15[u-ca=hebrew]", "02-29", "--12-25", "1972-01-01[u-ca=chinese]",
        "12:30", "T12", "23:59:59.999999999", "1970-01-01T08:00", "2024-01-31T12:30:45.123456789Z", "1969-12-31T23:59:59.999999999Z", "2024-01-31T12:30:45+05:45",
        "2024-03-09T02:30:00-05:00[America/New_York]", "2024-11-03T01:30:00-04:00[America/New_York]", "2024-11-03T01:30:00-06:00[America/New_York]",
        "2024-06-01T00:00:00+05:45[+05:45]", "2024-03-10T08:00:00-04:00[America/New_York][u-ca=hebrew]", "1800-01-01T00:00:00+00:09:21[Europe/Paris]",
        "2024-01-01T00:00:00Z[Europe/Paris]", "2024-01-03T13:05:30.123+01:00[!Europe/Paris][u-ca=japanese]",
        "P1Y2M3W4DT5H6M7.008009010S", "-P2DT12H", "PT1.5H", "pt1h30m", "PT0S", "P400Y", "-PT0.000000001S",
    ];

    /// <summary>
    /// The first byte picks the type, the second the options of the ZonedDateTime strings. A text a type accepts formats to a
    /// text that parses to the same value and formats the same, and the UTF-16, UTF-8 and Try methods agree.
    /// </summary>
    [FuzzTarget("temporal-parse", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetParseSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(byte type, byte options, string text)
    {
        switch (type % 8)
        {
            case 0: CheckParse<Instant>(text); break;
            case 1: CheckParse<PlainDate>(text); break;
            case 2: CheckParse<PlainTime>(text); break;
            case 3: CheckParse<PlainDateTime>(text); break;
            case 4: CheckParse<PlainYearMonth>(text); break;
            case 5: CheckParse<PlainMonthDay>(text); break;
            case 6: CheckParse<Duration>(text); break;
            default: CheckZonedParse(text, options); break;
        }
    }

    /// <summary>
    /// Two ISO dates and a calendar, read from the input: the difference of two dates added to the first is the second, and
    /// a difference in days does not depend on the direction.
    /// </summary>
    [FuzzTarget("temporal-date-difference", MaxLength = 16)]
    [FuzzSeedSource(nameof(GetDifferenceSeeds))]
    internal static void DateDifference(ReadOnlySpan<byte> data)
    {
        var calendar = TemporalCalendar.FromId(FuzzReader.Pick(Calendars, FuzzReader.ReadByte(ref data)));
        var options = FuzzReader.ReadByte(ref data);
        var start = ReadDate(ref data).WithCalendar(calendar);
        var end = ReadDate(ref data).WithCalendar(calendar);
        var largestUnit = (TemporalUnit)(options % 4);

        Duration difference;
        try
        {
            difference = start.Until(end, new TemporalDifferenceOptions { LargestUnit = largestUnit });
        }
        catch (ArgumentException)
        {
            return;
        }

        FuzzAssert.True(PlainDate.Compare(start, end) == -difference.Sign || difference.IsZero, $"The sign of {difference} does not match {start} until {end}");
        var days = start.Until(end, new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Day });
        FuzzAssert.Equal(days.Negate(), end.Until(start, new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Day }), "The difference in days depends on the direction");
        FuzzAssert.Equal(days, end.Since(start, new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Day }), "Since is not the opposite of Until");

        // In the ISO calendar, the difference is the duration that goes from one date to the other
        if (calendar == TemporalCalendar.Iso8601 || calendar == TemporalCalendar.Gregorian)
        {
            FuzzAssert.True(start.Add(difference).Equals(end), $"{start} + ({start} until {end} = {difference}) is {start.Add(difference)}");
        }
    }

    /// <summary>
    /// A date-time, a unit, an increment and a rounding mode, read from the input: the rounded value is less than one increment
    /// away, and in the direction of the mode.
    /// </summary>
    [FuzzTarget("temporal-round", MaxLength = 24)]
    [FuzzSeedSource(nameof(GetRoundSeeds))]
    internal static void Round(ReadOnlySpan<byte> data)
    {
        var unit = (TemporalUnit)(3 + (FuzzReader.ReadByte(ref data) % 7));
        var mode = (TemporalRoundingMode)(FuzzReader.ReadByte(ref data) % 9);
        var increment = 1 + FuzzReader.ReadByte(ref data);
        var date = ReadDate(ref data);
        var nanoseconds = (long)(ReadUInt64(ref data) % 86_400_000_000_000);
        var time = new PlainTime(
            hour: (int)(nanoseconds / 3_600_000_000_000),
            minute: (int)(nanoseconds / 60_000_000_000 % 60),
            second: (int)(nanoseconds / 1_000_000_000 % 60),
            millisecond: (int)(nanoseconds / 1_000_000 % 1000),
            microsecond: (int)(nanoseconds / 1000 % 1000),
            nanosecond: (int)(nanoseconds % 1000));
        PlainDateTime value;
        try
        {
            value = date.ToPlainDateTime(time);
        }
        catch (ArgumentException)
        {
            return; // Midnight of the first day is out of range
        }

        PlainDateTime rounded;
        try
        {
            rounded = value.Round(new TemporalRoundingOptions { SmallestUnit = unit, RoundingIncrement = increment, RoundingMode = mode });
        }
        catch (ArgumentException)
        {
            return; // An increment that does not divide the next unit, or a result out of range
        }

        var distance = value.Until(rounded, new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Hour }).Total(TemporalUnit.Nanosecond);
        var incrementNanoseconds = (double)increment * GetNanoseconds(unit);
        FuzzAssert.True(Math.Abs(distance) <= incrementNanoseconds, $"{value} rounded to {increment} {unit} ({mode}) is {rounded}");
        if (mode is TemporalRoundingMode.Floor or TemporalRoundingMode.Trunc)
        {
            FuzzAssert.True(distance <= 0, $"{value} rounded down to {increment} {unit} is {rounded}");
        }
        else if (mode is TemporalRoundingMode.Ceil or TemporalRoundingMode.Expand)
        {
            FuzzAssert.True(distance >= 0, $"{value} rounded up to {increment} {unit} is {rounded}");
        }

        FuzzAssert.Equal(rounded, rounded.Round(new TemporalRoundingOptions { SmallestUnit = unit, RoundingIncrement = increment, RoundingMode = mode }), "Rounding is not idempotent");
    }

    /// <summary>
    /// An instant and a time zone, read from the input: the offset of the ZonedDateTime is the offset of the zone, its wall-clock
    /// time maps back to the instant, and the transitions change the offset.
    /// </summary>
    [FuzzTarget("temporal-time-zone", MaxLength = 17)]
    [FuzzSeedSource(nameof(GetTimeZoneSeeds))]
    internal static void TimeZone(ReadOnlySpan<byte> data)
    {
        var timeZone = TemporalTimeZone.FromId(FuzzReader.Pick(TimeZones, FuzzReader.ReadByte(ref data)));
        var range = Instant.MaxValue.EpochNanoseconds - Instant.MinValue.EpochNanoseconds + 1;
        var raw = ((Int128)ReadUInt64(ref data) << 64) | ReadUInt64(ref data);
        var instant = Instant.FromEpochNanoseconds(Instant.MinValue.EpochNanoseconds + (Int128)((UInt128)raw % (UInt128)range));

        ZonedDateTime zoned;
        try
        {
            zoned = instant.ToZonedDateTime(timeZone);
        }
        catch (ArgumentException)
        {
            FuzzAssert.Fail($"{instant} has no wall-clock time in {timeZone}");
            return;
        }

        FuzzAssert.Equal(timeZone.GetOffset(instant), zoned.Offset, "The offset of the ZonedDateTime is not the offset of the zone");
        PlainDateTime dateTime;
        try
        {
            dateTime = zoned.ToPlainDateTime();
        }
        catch (ArgumentException)
        {
            return; // The wall-clock time of an instant near the limits can be out of the range of PlainDateTime
        }

        IReadOnlyList<Instant> possible;
        try
        {
            possible = timeZone.GetPossibleInstants(dateTime);
        }
        catch (ArgumentException)
        {
            return;
        }

        FuzzAssert.True(possible.Contains(instant), $"The possible instants of {dateTime} in {timeZone} do not contain {instant}");
        FuzzAssert.True(possible.Count <= 2, $"{dateTime} has {possible.Count} instants in {timeZone}");

        var next = timeZone.GetNextTransition(instant);
        if (next is { } transition)
        {
            FuzzAssert.True(transition > instant, $"The next transition {transition} is not after {instant}");
            var before = Instant.FromEpochNanoseconds(transition.EpochNanoseconds - 1);
            FuzzAssert.True(timeZone.GetOffset(before) != timeZone.GetOffset(transition), $"The offset does not change at the transition {transition} of {timeZone}");
        }

        var previous = timeZone.GetPreviousTransition(instant);
        if (previous is { } previousTransition)
        {
            FuzzAssert.True(previousTransition < instant, $"The previous transition {previousTransition} is not before {instant}");
        }
    }

    /// <summary>
    /// Two custom time zones with the same identifier, and an instant, read from the input: a zone is equal to another instance
    /// with the same rules, two equal zones have the same hash code, offsets and transitions, and the offsets are the ones of the
    /// <see cref="TimeZoneInfo"/>.
    /// </summary>
    [FuzzTarget("temporal-custom-time-zone", MaxLength = 23)]
    [FuzzSeedSource(nameof(GetCustomTimeZoneSeeds))]
    internal static void CustomTimeZone(ReadOnlySpan<byte> data)
    {
        var id = FuzzReader.Pick(CustomTimeZoneIds, FuzzReader.ReadByte(ref data));
        var leftData = ReadBytes(ref data, CustomTimeZoneLength);
        var rightData = ReadBytes(ref data, CustomTimeZoneLength);
        if (CreateCustomTimeZone(id, leftData) is not { } leftInfo || CreateCustomTimeZone(id, rightData) is not { } rightInfo)
            return;

        TemporalTimeZone left = leftInfo;
        TemporalTimeZone right = rightInfo;
        TemporalTimeZone copy = CreateCustomTimeZone(id, leftData)!;
        FuzzAssert.True(left.Equals(copy) && copy.Equals(left), $"{left} is not equal to a time zone with the same rules");
        FuzzAssert.Equal(left.GetHashCode(), copy.GetHashCode(), "The hash codes of two equal time zones differ");

        CheckOffsets(leftInfo, left);

        var areEqual = left.Equals(right);
        FuzzAssert.Equal(areEqual, right.Equals(left), "The equality of the time zones is not symmetric");

        // An instant from 1970 to 2106, where the rules apply
        var seconds = ((uint)FuzzReader.ReadByte(ref data) << 24) | ((uint)FuzzReader.ReadByte(ref data) << 16) | ((uint)FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data);
        var instant = Instant.FromEpochNanoseconds((Int128)seconds * 1_000_000_000);
        var leftValue = instant.ToZonedDateTime(left);
        var rightValue = instant.ToZonedDateTime(right);
        FuzzAssert.Equal(areEqual, leftValue.Equals(rightValue), "The equality of the values is not the one of their time zones");
        if (areEqual)
        {
            FuzzAssert.Equal(left.GetHashCode(), right.GetHashCode(), "The hash codes of two equal time zones differ");
            FuzzAssert.Equal(leftValue.GetHashCode(), rightValue.GetHashCode(), "The hash codes of two equal values differ");
            FuzzAssert.Equal(leftValue.Offset, rightValue.Offset, $"Two equal time zones have different offsets at {instant}");
            FuzzAssert.Equal(left.GetNextTransition(instant), right.GetNextTransition(instant), $"Two equal time zones have different transitions after {instant}");
            FuzzAssert.Equal(left.GetPreviousTransition(instant), right.GetPreviousTransition(instant), $"Two equal time zones have different transitions before {instant}");
        }

        // The identifier of the text is not always in ASCII
        var text = leftValue.ToString();
        Span<byte> bytes = stackalloc byte[Encoding.UTF8.GetByteCount(text)];
        FuzzAssert.True(leftValue.TryFormat(bytes, out var bytesWritten) && bytesWritten == bytes.Length && Encoding.UTF8.GetString(bytes) == text, "The UTF-8 TryFormat differs from ToString");
        FuzzAssert.True(!leftValue.TryFormat(bytes[..^1], out bytesWritten) && bytesWritten == 0, "The UTF-8 TryFormat writes in a buffer too small");
    }

    /// <summary>Checks the offsets around the transitions of the rule of a custom time zone, from the year before the rule.</summary>
    private static void CheckOffsets(TimeZoneInfo info, TemporalTimeZone timeZone)
    {
        // A zone without daylight saving time has no rule
        if (info.GetAdjustmentRules() is not [var rule])
            return;

        // The TimeZoneInfo reads the floating dates of January at 00:00 as the start of the year
        if (IsStartOfYear(rule.DaylightTransitionStart) || IsStartOfYear(rule.DaylightTransitionEnd))
            return;

        var firstYear = rule.DateStart.Year - 1;

        // The library repeats the rule that never ends from its second year, after comparing two years of it with the TimeZoneInfo
        var isOpenEnded = rule.DateEnd.Year == DateTime.MaxValue.Year;
        var lastYear = Math.Min(DateTime.MaxValue.Year, isOpenEnded ? rule.DateStart.Year + 2 : rule.DateEnd.Year + 1);
        var last = isOpenEnded ? new DateTimeOffset(lastYear, 12, 30, 0, 0, 0, TimeSpan.Zero) : new DateTimeOffset(lastYear, 12, 31, 23, 59, 59, TimeSpan.Zero);

        // When the order of the transitions is not the same every year, the TimeZoneInfo changes the offset at the start of some
        // local years, where the rule has no transition: the library does not import these changes
        var order = GetOrder(firstYear);
        for (var year = firstYear; year <= Math.Min(DateTime.MaxValue.Year, lastYear + 1); year++)
        {
            if (order == 0 || GetOrder(year) != order)
                return;
        }

#if !NET11_0_OR_GREATER
        var hasTransitionAtNewYear = IsNewYear(rule.DaylightTransitionStart) || IsNewYear(rule.DaylightTransitionEnd);
        static bool IsNewYear(TimeZoneInfo.TransitionTime transition) => GetLocalTime(1970, transition) is { Month: 1, Day: 1 } or { Month: 12, Day: 31 };
#endif

        Span<DateTime> days = stackalloc DateTime[3];
        for (var year = firstYear; year <= lastYear; year++)
        {
            days[0] = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            days[1] = GetLocalTime(year, rule.DaylightTransitionStart).Date;
            days[2] = GetLocalTime(year, rule.DaylightTransitionEnd).Date;
            foreach (var day in days)
            {
                // The transitions are at a full hour and the offsets are multiples of 15 minutes, up to 14 hours
                for (var quarter = -96; quarter <= 192; quarter++)
                {
                    var ticks = day.Ticks + (quarter * 15 * TimeSpan.TicksPerMinute);
                    CheckOffset(ticks);
                    CheckOffset(ticks - TimeSpan.TicksPerSecond);
                }
            }
        }

        void CheckOffset(long ticks)
        {
            if (ticks > last.Ticks || ticks < 0)
                return;

            var instant = new DateTimeOffset(ticks, TimeSpan.Zero);
#if !NET11_0_OR_GREATER
            // .NET 10 ends a daylight saving time from the first or last day of the year to March 1 one day too early, for some
            // hours, in the leap years. .NET 11 and the library give the right offset.
            if (hasTransitionAtNewYear && DateTime.IsLeapYear(instant.Year) && instant is { Month: 2, Day: >= 28 } or { Month: 3, Day: 1 })
                return;
#endif

            TimeSpan expected;
            try
            {
                expected = info.GetUtcOffset(instant);
            }
            catch (ArgumentOutOfRangeException) when (instant.Year == DateTime.MaxValue.Year)
            {
                return; // .NET 10, when a transition of the year 9999 is after the range
            }

            var actual = timeZone.GetOffset(Instant.FromDateTimeOffset(instant));
            FuzzAssert.True(expected == actual, $"The offset at {instant:u} is {actual} instead of {expected} (base offset {info.BaseUtcOffset}, daylight delta {rule.DaylightDelta} from {GetLocalTime(instant.Year, rule.DaylightTransitionStart):s} to {GetLocalTime(instant.Year, rule.DaylightTransitionEnd):s}, years {rule.DateStart.Year} to {rule.DateEnd.Year})");
        }

        // The order is 0 when the local times are so close that it depends on the offset of each one
        int GetOrder(int year)
        {
            var difference = GetLocalTime(year, rule.DaylightTransitionStart) - GetLocalTime(year, rule.DaylightTransitionEnd);
            return difference.Duration() > rule.DaylightDelta.Duration() ? Math.Sign(difference.Ticks) : 0;
        }

        static bool IsStartOfYear(TimeZoneInfo.TransitionTime transition) => transition is { IsFixedDateRule: false, Month: 1, TimeOfDay.Hour: 0 };

        static DateTime GetLocalTime(int year, TimeZoneInfo.TransitionTime transition)
        {
            var daysInMonth = DateTime.DaysInMonth(year, transition.Month);
            var day = transition.Day;
            if (!transition.IsFixedDateRule)
            {
                // The fifth week is the last one of the month
                var firstDay = new DateTime(year, transition.Month, 1, 0, 0, 0, DateTimeKind.Unspecified).DayOfWeek;
                day = 1 + (((int)transition.DayOfWeek - (int)firstDay + 7) % 7) + ((transition.Week - 1) * 7);
                if (day > daysInMonth)
                {
                    day -= 7;
                }
            }

            return new DateTime(year, transition.Month, Math.Min(day, daysInMonth), 0, 0, 0, DateTimeKind.Unspecified) + transition.TimeOfDay.TimeOfDay;
        }
    }

    /// <summary>
    /// Creates a time zone from its base offset, the size, the start and the end of its daylight saving time, the first and the
    /// last year of its rule (from 1970, or the last years of the range), and how to read the transitions.
    /// </summary>
    private static TimeZoneInfo? CreateCustomTimeZone(string id, ReadOnlySpan<byte> data)
    {
        var baseOffset = TimeSpan.FromMinutes(15 * (data[0] % 97 - 48));
        var delta = TimeSpan.FromMinutes(30 * (data[1] % 5 - 2));
        var fromEndOfMonth = (data[8] & 1) != 0;
        var isSameDay = (data[8] & 2) != 0;
        var start = ReadTransition(data[2], data[3] / 24, data[3] % 24, fromEndOfMonth);
        var end = isSameDay
            ? ReadTransition(data[2], data[3] / 24, data[5] % 24, fromEndOfMonth)
            : ReadTransition(data[4], data[5] / 24, data[5] % 24, fromEndOfMonth);
        var firstYear = data[6] < 128 ? 1970 + (data[6] % 64) : 9990 + (data[6] % 10);
        var lastYear = data[7] == 0 ? DateTime.MaxValue.Year : Math.Min(DateTime.MaxValue.Year, firstYear + (data[7] % 8));
        try
        {
            var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                new DateTime(firstYear, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
                new DateTime(lastYear, 12, 31, 0, 0, 0, DateTimeKind.Unspecified),
                delta,
                start,
                end);
            return TimeZoneInfo.CreateCustomTimeZone(id, baseOffset, id, id, id, [rule]);
        }
        catch (ArgumentException)
        {
            return null; // The start is the end, or the offset is more than 14 hours
        }

        static TimeZoneInfo.TransitionTime ReadTransition(byte date, int day, int hour, bool fromEndOfMonth)
        {
            var timeOfDay = new DateTime(1, 1, 1, hour, 0, 0, DateTimeKind.Unspecified);
            var month = 1 + ((date & 0x7F) % 12);
            return (date & 0x80) == 0
                ? TimeZoneInfo.TransitionTime.CreateFixedDateRule(timeOfDay, month, fromEndOfMonth ? 31 - day : 1 + day)
                : TimeZoneInfo.TransitionTime.CreateFloatingDateRule(timeOfDay, month, 1 + (day % 5), (DayOfWeek)(((date >> 4) & 7) % 7));
        }
    }

    private static byte[] ReadBytes(ref ReadOnlySpan<byte> data, int count)
    {
        var result = new byte[count];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = FuzzReader.ReadByte(ref data);
        }

        return result;
    }

    private static void CheckParse<T>(string text)
        where T : struct, ISpanParsable<T>, IUtf8SpanParsable<T>, ISpanFormattable, IUtf8SpanFormattable, IEquatable<T>
    {
        T value;
        try
        {
            value = T.Parse(text, provider: null);
        }
        catch (FormatException)
        {
            FuzzAssert.False(T.TryParse(text, provider: null, out _), "TryParse accepts a text Parse rejects");
            CheckUtf8(text, accepted: false, default(T));
            return;
        }

        FuzzAssert.True(T.TryParse(text, provider: null, out var tryValue) && tryValue.Equals(value), "TryParse and Parse differ");
        CheckUtf8(text, accepted: true, value);
        CheckFormat(value);
    }

    private static void CheckZonedParse(string text, byte options)
    {
        var parseOptions = new TemporalParseOptions
        {
            Disambiguation = (TemporalDisambiguation)(options & 3),
            Offset = (TemporalOffsetOption)((options >> 2) & 3),
        };

        ZonedDateTime value;
        try
        {
            value = ZonedDateTime.Parse(text, parseOptions);
        }
        catch (FormatException)
        {
            FuzzAssert.False(ZonedDateTime.TryParse(text, parseOptions, out _), "TryParse accepts a text Parse rejects");
            return;
        }

        FuzzAssert.True(ZonedDateTime.TryParse(text, parseOptions, out var tryValue) && tryValue.Equals(value), "TryParse and Parse differ");
        CheckFormat(value);
        FuzzAssert.Equal(value.TimeZone.GetOffset(value.ToInstant()), value.Offset, "The offset of the ZonedDateTime is not the offset of its zone");
    }

    private static void CheckUtf8<T>(string text, bool accepted, T value)
        where T : struct, IUtf8SpanParsable<T>, IEquatable<T>
    {
        var buffer = new byte[Encoding.UTF8.GetMaxByteCount(text.Length)];
        if (Utf8.FromUtf16(text, buffer, out _, out var written, replaceInvalidSequences: false) != System.Buffers.OperationStatus.Done)
            return; // An unpaired surrogate has no UTF-8 form

        var utf8 = buffer.AsSpan(0, written);
        var utf8Accepted = T.TryParse(utf8, provider: null, out var utf8Value);
        FuzzAssert.Equal(accepted, utf8Accepted, "The UTF-8 and UTF-16 parsers differ");
        if (accepted)
        {
            FuzzAssert.True(utf8Value.Equals(value), $"The UTF-8 parser returns {utf8Value}, the UTF-16 parser {value}");
        }
    }

    private static void CheckFormat<T>(T value)
        where T : struct, ISpanParsable<T>, ISpanFormattable, IUtf8SpanFormattable, IEquatable<T>
    {
        var text = value.ToString(format: null, formatProvider: null);
        T reparsed;
        try
        {
            reparsed = T.Parse(text, provider: null);
        }
        catch (FormatException)
        {
            FuzzAssert.Fail($"The text {FuzzText.Escape(text)} of a value does not parse");
            return;
        }

        FuzzAssert.True(reparsed.Equals(value), $"{FuzzText.Escape(text)} parses to {reparsed}");
        FuzzAssert.Equal(text, reparsed.ToString(format: null, formatProvider: null), "The text changes after a round trip");

        Span<char> chars = stackalloc char[text.Length];
        FuzzAssert.True(value.TryFormat(chars, out var charsWritten, format: default, provider: null) && charsWritten == text.Length && chars.SequenceEqual(text), "TryFormat differs from ToString");
        if (text.Length > 0)
        {
            FuzzAssert.True(!value.TryFormat(chars[..^1], out charsWritten, format: default, provider: null) && charsWritten == 0, "TryFormat writes in a buffer too small");
        }

        Span<byte> bytes = stackalloc byte[text.Length];
        FuzzAssert.True(value.TryFormat(bytes, out var bytesWritten, format: default, provider: null) && bytesWritten == text.Length && Encoding.ASCII.GetString(bytes) == text, "The UTF-8 TryFormat differs from ToString");
        if (text.Length > 0)
        {
            FuzzAssert.True(!value.TryFormat(bytes[..^1], out bytesWritten, format: default, provider: null) && bytesWritten == 0, "The UTF-8 TryFormat writes in a buffer too small");
        }
    }

    private static PlainDate ReadDate(ref ReadOnlySpan<byte> data)
    {
        // The days from -271821-04-19 to +275760-09-13
        const long Range = 200_000_001;
        var days = (long)(((uint)FuzzReader.ReadByte(ref data) << 24 | (uint)FuzzReader.ReadByte(ref data) << 16 | (uint)FuzzReader.ReadByte(ref data) << 8 | FuzzReader.ReadByte(ref data)) % Range) - 100_000_000;
        return new PlainDate(1970, 1, 1).Add(new Duration(days: days));
    }

    private static ulong ReadUInt64(ref ReadOnlySpan<byte> data)
    {
        Span<byte> bytes = stackalloc byte[8];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = FuzzReader.ReadByte(ref data);
        }

        return BinaryPrimitives.ReadUInt64BigEndian(bytes);
    }

    private static long GetNanoseconds(TemporalUnit unit) => unit switch
    {
        TemporalUnit.Day => 86_400_000_000_000,
        TemporalUnit.Hour => 3_600_000_000_000,
        TemporalUnit.Minute => 60_000_000_000,
        TemporalUnit.Second => 1_000_000_000,
        TemporalUnit.Millisecond => 1_000_000,
        TemporalUnit.Microsecond => 1_000,
        _ => 1,
    };

    private static IEnumerable<(string Name, byte[] Data)> GetParseSeeds()
    {
        foreach (var text in Texts)
        {
            for (byte type = 0; type < 8; type++)
            {
                yield return FuzzSeed.FromText(type + "-" + text, [type, 0], text);
            }
        }

        yield return FuzzSeed.FromText("zoned-use-offset", [7, 1 << 2], "2024-11-03T01:30:00-06:00[America/New_York]");
        yield return FuzzSeed.FromText("zoned-later-ignore", [7, 2 | (2 << 2)], "2024-11-03T01:30:00[America/New_York]");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDifferenceSeeds()
    {
        // 2024-01-31 is day 19753 from the epoch, 2024-02-29 is 19782, 2025-03-15 is 20162
        byte[][] dates = [ToBytes(19_753), ToBytes(19_782), ToBytes(20_162), ToBytes(-1), ToBytes(-100_000_000), ToBytes(100_000_000)];
        for (byte calendar = 0; calendar < Calendars.Length; calendar++)
        {
            for (byte unit = 0; unit < 4; unit++)
            {
                yield return ($"{Calendars[calendar]}-{unit}", [calendar, unit, .. dates[unit], .. dates[(unit + calendar + 1) % dates.Length]]);
            }
        }

        static byte[] ToBytes(long days)
        {
            var value = (uint)(days + 100_000_000);
            return [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRoundSeeds()
    {
        for (byte unit = 0; unit < 7; unit++)
        {
            for (byte mode = 0; mode < 9; mode++)
            {
                yield return ($"{unit}-{mode}", [unit, mode, (byte)(mode * 7), 0x05, 0xF5, 0xE1, 0x00, 0x00, 0x2E, 0x5A, 0x7B, 0x12, 0x34, 0x56, 0x78]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCustomTimeZoneSeeds()
    {
        // Base offset +01:00 (52), daylight saving time of 1 hour (4) from March 1 to October 1 at 02:00, from 2000 (30), never ends (0)
        byte[] rules = [52, 4, 2, 2, 9, 2, 30, 0, 0];
        byte[] instant = [0x66, 0x5A, 0x64, 0x80]; // 2024-06-01
        for (byte id = 0; id < CustomTimeZoneIds.Length; id++)
        {
            yield return ($"{id}-same", [id, .. rules, .. rules, .. instant]);
            yield return ($"{id}-base-offset", [id, .. rules, 68, 4, 2, 2, 9, 2, 30, 0, 0, .. instant]);
            yield return ($"{id}-delta", [id, .. rules, 52, 3, 2, 2, 9, 2, 30, 0, 0, .. instant]);
            yield return ($"{id}-no-delta", [id, .. rules, 52, 2, 2, 2, 9, 2, 30, 0, 0, .. instant]);
            yield return ($"{id}-start", [id, .. rules, 52, 4, 3, 2, 9, 2, 30, 0, 0, .. instant]);
            yield return ($"{id}-floating", [id, .. rules, 52, 4, 0x82, 98, 0x89, 99, 30, 0, 0, .. instant]);
            yield return ($"{id}-first-year", [id, .. rules, 52, 4, 2, 2, 9, 2, 31, 0, 0, .. instant]);
            yield return ($"{id}-bounded", [id, .. rules, 52, 4, 2, 2, 9, 2, 30, 3, 0, .. instant]);
        }

        // The offsets of the left zone are compared with the ones of the TimeZoneInfo: base offsets of -12:00, -05:00, 00:00, +05:00 and +12:00
        foreach (var baseOffset in new byte[] { 0, 28, 48, 68, 96 })
        {
            // 9997 (135), 9998 (136) and 9999 (137), to the end of the range (0) or of the first year (8)
            foreach (var firstYear in new byte[] { 135, 136, 137 })
            {
                yield return ($"end-of-range-december-{baseOffset}-{firstYear}", [0, baseOffset, 4, 2, 2, 11, 22, firstYear, 0, 1, .. rules, .. instant]);
                foreach (var lastYear in new byte[] { 0, 8 })
                {
                    yield return ($"end-of-range-{baseOffset}-{firstYear}-{lastYear}", [0, baseOffset, 4, 2, 2, 9, 2, firstYear, lastYear, 0, .. rules, .. instant]);
                    yield return ($"end-of-range-south-{baseOffset}-{firstYear}-{lastYear}", [0, baseOffset, 4, 9, 2, 2, 2, firstYear, lastYear, 0, .. rules, .. instant]);
                }
            }

            // Both transitions on the same day (2), at 02:00 and 08:00, or 18:00 and 23:00: March 1, December 31 (3) and the last Sunday of March
            foreach (var lastYear in new byte[] { 0, 8, 9 })
            {
                yield return ($"same-day-{baseOffset}-{lastYear}", [0, baseOffset, 4, 2, 2, 0, 8, 54, lastYear, 2, .. rules, .. instant]);
                yield return ($"same-day-december-{baseOffset}-{lastYear}", [0, baseOffset, 4, 11, 18, 0, 23, 54, lastYear, 3, .. rules, .. instant]);
                yield return ($"same-day-floating-{baseOffset}-{lastYear}", [0, baseOffset, 4, 0x82, 98, 0, 8, 54, lastYear, 2, .. rules, .. instant]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTimeZoneSeeds()
    {
        long[] milliseconds = [0, 1_710_054_000_000, 1_730_611_800_000, -2_208_988_800_000, 4_102_444_800_000, 1_700_000_000_000];
        for (byte zone = 0; zone < TimeZones.Length; zone++)
        {
            foreach (var value in milliseconds)
            {
                var ns = (UInt128)((Int128)value * 1_000_000 - Instant.MinValue.EpochNanoseconds);
                var bytes = new byte[17];
                bytes[0] = zone;
                BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(1), (ulong)(ns >> 64));
                BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(9), (ulong)ns);
                yield return ($"{TimeZones[zone]}-{value}", bytes);
            }
        }
    }
}
