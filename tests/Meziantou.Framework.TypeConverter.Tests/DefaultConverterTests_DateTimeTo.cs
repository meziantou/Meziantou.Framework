using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public class DefaultConverterTests_DateTimeTo
{
    [Fact]
    public void TryConvert_DateTimeToDateTimeOffset()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.GetCultureInfo("en-US");
        var converted = converter.TryChangeType("6/12/2018 12:00:00 AM -05:00", cultureInfo, out DateTimeOffset value);
        Assert.True(converted);
        Assert.Equal(new DateTimeOffset(2018, 06, 12, 0, 0, 0, TimeSpan.FromHours(-5)), value);
    }

    // A date in UTC does not depend on the time zone of the machine
    [Fact]
    public void TryConvert_UtcDateTimeToDateTimeOffset_IsTheSameInstant()
    {
        var converter = new DefaultConverter();
        var dateTime = new DateTime(2020, 7, 2, 3, 4, 5, 678, DateTimeKind.Utc).AddTicks(9);

        Assert.True(converter.TryChangeType(dateTime, CultureInfo.InvariantCulture, out DateTimeOffset value));
        Assert.Equal(dateTime.Ticks, value.Ticks);
        Assert.Equal(TimeSpan.Zero, value.Offset);

        Assert.True(converter.TryChangeType(dateTime, CultureInfo.InvariantCulture, out DateTimeOffset? nullableValue));
        Assert.Equal(value, nullableValue);
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void TryConvert_LocalDateTimeToDateTimeOffset_IsTheSameInstant(DateTimeKind kind)
    {
        CheckLocalDateTimeToDateTimeOffset(kind);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(-5)]
    public void TryConvert_DateTimeOffsetToDateTime_IsTheSameInstant(int offsetInHours)
    {
        CheckDateTimeOffsetToDateTime(offsetInHours);
    }

    // Sets the system time zone, so it must not run beside any other test. TZ is only read on Unix.
    [Theory(DisableParallelization = true), RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [InlineData("America/New_York")]
    [InlineData("Asia/Tokyo")]
    public void TryConvert_DateTimeAndDateTimeOffset_InEveryTimeZone(string timeZoneId)
    {
        RunInSystemTimeZone(timeZoneId, () =>
        {
            Assert.NotEqual(TimeSpan.Zero, TimeZoneInfo.Local.BaseUtcOffset);
            CheckLocalDateTimeToDateTimeOffset(DateTimeKind.Local);
            CheckLocalDateTimeToDateTimeOffset(DateTimeKind.Unspecified);
            CheckDateTimeOffsetToDateTime(offsetInHours: 0);
            CheckDateTimeOffsetToDateTime(offsetInHours: 9);
            CheckLimits();
        });
    }

    [Fact]
    public void TryConvert_LimitsOfDateTime_DoesNotThrow()
    {
        CheckLimits();
    }

    private static void CheckLocalDateTimeToDateTimeOffset(DateTimeKind kind)
    {
        var converter = new DefaultConverter();
        var dateTime = new DateTime(2020, 7, 2, 3, 4, 5, 678, kind).AddTicks(9);

        Assert.True(converter.TryChangeType(dateTime, CultureInfo.InvariantCulture, out DateTimeOffset value));
        Assert.Equal(dateTime.Ticks, value.Ticks);
        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(dateTime), value.Offset);
    }

    private static void CheckDateTimeOffsetToDateTime(int offsetInHours)
    {
        var converter = new DefaultConverter();
        var dateTimeOffset = new DateTimeOffset(2020, 7, 2, 3, 4, 5, 678, TimeSpan.FromHours(offsetInHours)).AddTicks(9);

        Assert.True(converter.TryChangeType(dateTimeOffset, CultureInfo.InvariantCulture, out DateTime value));
        Assert.Equal(DateTimeKind.Local, value.Kind);
        Assert.Equal(dateTimeOffset.LocalDateTime.Ticks, value.Ticks);
        Assert.Equal(dateTimeOffset.UtcTicks, value.ToUniversalTime().Ticks);
    }

    private static void CheckLimits()
    {
        var minValueOffset = TimeZoneInfo.Local.GetUtcOffset(DateTime.MinValue);
        var maxValueOffset = TimeZoneInfo.Local.GetUtcOffset(DateTime.MaxValue);

        // The instant is before the first one when the time zone is east of UTC, and after the last one when it is west of UTC
        Check(DateTime.MinValue, "0001-01-01", isInRange: minValueOffset <= TimeSpan.Zero);
        Check(DateTime.MaxValue, "9999-12-31T23:59:59", isInRange: maxValueOffset >= TimeSpan.Zero);

        // DateTimeOffset.LocalDateTime returns the limit when the local time is out of range
        var converter = new DefaultConverter();
        foreach (var limit in new[] { DateTimeOffset.MinValue, DateTimeOffset.MaxValue })
        {
            Assert.True(converter.TryChangeType(limit, CultureInfo.InvariantCulture, out DateTime value));
            Assert.Equal(limit.LocalDateTime, value);
        }

        static void Check(DateTime limit, string text, bool isInRange)
        {
            var converter = new DefaultConverter();
            var defaultValue = new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero);
            foreach (var input in new object[] { limit, text })
            {
                Assert.Equal(isInRange, converter.TryChangeType(input, CultureInfo.InvariantCulture, out DateTimeOffset value));
                Assert.Equal(isInRange ? value : defaultValue, converter.ChangeType(input, defaultValue, CultureInfo.InvariantCulture));
            }

            // A date in UTC is always in range
            Assert.True(converter.TryChangeType(DateTime.SpecifyKind(limit, DateTimeKind.Utc), CultureInfo.InvariantCulture, out DateTimeOffset utcValue));
            Assert.Equal(limit.Ticks, utcValue.UtcTicks);
        }
    }

    private static void RunInSystemTimeZone(string timeZoneId, Action action)
    {
        var previous = Environment.GetEnvironmentVariable("TZ");
        try
        {
            Environment.SetEnvironmentVariable("TZ", timeZoneId);
            TimeZoneInfo.ClearCachedData();
            action();
        }
        finally
        {
            Environment.SetEnvironmentVariable("TZ", previous);
            TimeZoneInfo.ClearCachedData();
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("en-US")]
    [InlineData("fr-FR")]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void TryConvert_DateToString_KeepsTheSeconds(string cultureName)
    {
        var converter = new DefaultConverter();
        var culture = CultureInfo.GetCultureInfo(cultureName);

        var dateTime = new DateTime(2020, 7, 2, 15, 4, 5);
        Assert.True(converter.TryChangeType(dateTime, culture, out string? text));
        Assert.Equal(dateTime.ToString(culture), text);
        Assert.True(converter.TryChangeType(text, culture, out DateTime dateTimeRoundTrip));
        Assert.Equal(dateTime, dateTimeRoundTrip);

        var dateTimeOffset = new DateTimeOffset(dateTime, TimeSpan.FromHours(9));
        Assert.True(converter.TryChangeType(dateTimeOffset, culture, out text));
        Assert.Equal(dateTimeOffset.ToString(culture), text);
        Assert.True(converter.TryChangeType(text, culture, out DateTimeOffset dateTimeOffsetRoundTrip));
        Assert.Equal(dateTimeOffset, dateTimeOffsetRoundTrip);
        Assert.Equal(dateTimeOffset.Offset, dateTimeOffsetRoundTrip.Offset);

        foreach (var time in new[] { new TimeOnly(15, 4, 5), new TimeOnly(15, 4), TimeOnly.MinValue })
        {
            Assert.True(converter.TryChangeType(time, culture, out text));
            Assert.Equal(time.ToString("T", culture), text);
            Assert.True(converter.TryChangeType(text, culture, out TimeOnly timeRoundTrip));
            Assert.Equal(time, timeRoundTrip);
        }
    }

    [Fact]
    public void TryConvert_DateToString_InvariantCulture()
    {
        var converter = new DefaultConverter();
        var culture = CultureInfo.InvariantCulture;
        Assert.Equal("07/02/2020 03:04:05", converter.ChangeType<string?>(new DateTime(2020, 7, 2, 3, 4, 5), defaultValue: null, culture));
        Assert.Equal("2020-07-02", converter.ChangeType<string?>(new DateTime(2020, 7, 2), defaultValue: null, culture));
        Assert.Equal("07/02/2020 03:04:05 +09:00", converter.ChangeType<string?>(new DateTimeOffset(2020, 7, 2, 3, 4, 5, TimeSpan.FromHours(9)), defaultValue: null, culture));
        Assert.Equal("2020-07-02 +09:00", converter.ChangeType<string?>(new DateTimeOffset(2020, 7, 2, 0, 0, 0, TimeSpan.FromHours(9)), defaultValue: null, culture));
        Assert.Equal("01:02:03", converter.ChangeType<string?>(new TimeOnly(1, 2, 3), defaultValue: null, culture));
        Assert.Equal("00:00:00", converter.ChangeType<string?>(TimeOnly.MinValue, defaultValue: null, culture));
    }

    [Theory]
    [InlineData("")]
    [InlineData("en-US")]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void TryConvert_TimeOnlyToTimeSpan(string cultureName)
    {
        var converter = new DefaultConverter();
        var time = new TimeOnly(15, 4, 5, 678);
        Assert.True(converter.TryChangeType(time, CultureInfo.GetCultureInfo(cultureName), out TimeSpan value));
        Assert.Equal(time.ToTimeSpan(), value);
    }
}
