namespace Meziantou.Framework.Temporal.Tests;

public sealed class ZonedDateTimeTests
{
    [Fact]
    public void GettingStarted()
    {
        #region Temporal_GettingStarted
        // An exact time, with nanosecond precision
        var instant = Instant.Parse("2026-01-03T12:00:00Z");

        // The same instant on the clocks of Paris
        var paris = instant.ToZonedDateTime(TemporalTimeZone.FromId("Europe/Paris"));
        Assert.Equal("2026-01-03T13:00:00+01:00[Europe/Paris]", paris.ToString());
        Assert.Equal(13, paris.Hour);

        // A date and a time with no time zone
        var meeting = new PlainDateTime(2026, 3, 29, 9, 30);
        var meetingInParis = meeting.ToZonedDateTime(TemporalTimeZone.FromId("Europe/Paris"));
        Assert.Equal("2026-03-29T09:30:00+02:00[Europe/Paris]", meetingInParis.ToString());
        Assert.Equal("2026-03-29T07:30:00Z", meetingInParis.ToInstant().ToString());
        #endregion
    }

    [Fact]
    public void DaylightSavingTime()
    {
        #region ZonedDateTime_DaylightSavingTime
        var newYork = TemporalTimeZone.FromId("America/New_York");
        var beforeChange = ZonedDateTime.Parse("2024-03-09T12:00:00-05:00[America/New_York]");

        // Adding a day keeps the wall-clock time: the day of the change has 23 hours
        var nextDay = beforeChange.Add(Duration.Parse("P1D"));
        Assert.Equal("2024-03-10T12:00:00-04:00[America/New_York]", nextDay.ToString());
        Assert.Equal(23, nextDay.HoursInDay);

        // Adding 24 hours adds exact time
        Assert.Equal("2024-03-10T13:00:00-04:00[America/New_York]", beforeChange.Add(Duration.Parse("PT24H")).ToString());

        // 02:30 does not exist on 2024-03-10: the disambiguation chooses the instant
        var skipped = new PlainDateTime(2024, 3, 10, 2, 30);
        Assert.Equal("2024-03-10T03:30:00-04:00[America/New_York]", skipped.ToZonedDateTime(newYork).ToString());
        Assert.Equal("2024-03-10T01:30:00-05:00[America/New_York]", skipped.ToZonedDateTime(newYork, TemporalDisambiguation.Earlier).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => skipped.ToZonedDateTime(newYork, TemporalDisambiguation.Reject));
        #endregion
    }

    [Fact]
    public void RepeatedTime()
    {
        var newYork = TemporalTimeZone.FromId("America/New_York");
        var repeated = new PlainDateTime(2024, 11, 3, 1, 30);
        Assert.HasCount(2, newYork.GetPossibleInstants(repeated));
        Assert.Equal("2024-11-03T01:30:00-04:00[America/New_York]", repeated.ToZonedDateTime(newYork).ToString());
        Assert.Equal("2024-11-03T01:30:00-05:00[America/New_York]", repeated.ToZonedDateTime(newYork, TemporalDisambiguation.Later).ToString());
        Assert.Empty(newYork.GetPossibleInstants(new PlainDateTime(2024, 3, 10, 2, 30)));
    }

    [Fact]
    public void Parse_OffsetOptions()
    {
        // The rules of the zone changed after the string was written: the offset no longer matches
        const string Value = "2024-11-03T01:30:00-06:00[America/New_York]";
        Assert.Throws<FormatException>(() => ZonedDateTime.Parse(Value));
        Assert.Equal("2024-11-03T02:30:00-05:00[America/New_York]", ZonedDateTime.Parse(Value, new TemporalParseOptions { Offset = TemporalOffsetOption.Use }).ToString());
        Assert.Equal("2024-11-03T01:30:00-04:00[America/New_York]", ZonedDateTime.Parse(Value, new TemporalParseOptions { Offset = TemporalOffsetOption.Ignore }).ToString());
        Assert.Equal("2024-11-03T01:30:00-04:00[America/New_York]", ZonedDateTime.Parse(Value, new TemporalParseOptions { Offset = TemporalOffsetOption.Prefer }).ToString());
        Assert.False(ZonedDateTime.TryParse(Value, out _));
        Assert.True(ZonedDateTime.TryParse(Value, new TemporalParseOptions { Offset = TemporalOffsetOption.Use }, out _));
        Assert.Throws<FormatException>(() => ZonedDateTime.Parse("2024-01-01T00:00:00+01:00"));
        Assert.Throws<FormatException>(() => ZonedDateTime.Parse("2024-01-01T00:00:00+01:00[Mars/Olympus]"));
    }

    [Fact]
    public void Default_IsEpochInUtc()
    {
        Assert.Equal("1970-01-01T00:00:00+00:00[UTC]", default(ZonedDateTime).ToString());
        Assert.Equal(TemporalTimeZone.Utc, default(ZonedDateTime).TimeZone);
    }

    [Fact]
    public void UntilSince()
    {
        var start = ZonedDateTime.Parse("2024-03-09T12:00:00-05:00[America/New_York]");
        var end = ZonedDateTime.Parse("2024-03-10T12:00:00-04:00[America/New_York]");
        Assert.Equal("PT23H", start.Until(end).ToString());
        Assert.Equal("P1D", start.Until(end, new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Day }).ToString());
        Assert.Equal("-P1D", start.Since(end, new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Day }).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => start.Until(end.WithTimeZone(TemporalTimeZone.Utc), new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Day }));
        Assert.Equal("PT23H", start.Until(end.WithTimeZone(TemporalTimeZone.Utc)).ToString());
    }

    [Fact]
    public void CompareAndEquals()
    {
        var paris = ZonedDateTime.Parse("2024-01-01T01:00:00+01:00[Europe/Paris]");
        var utc = paris.WithTimeZone(TemporalTimeZone.Utc);
        Assert.Equal(0, ZonedDateTime.Compare(paris, utc));
        Assert.NotEqual(paris, utc);
        Assert.Equal(paris, ZonedDateTime.Parse("2024-01-01T00:00:00Z[Europe/Paris]"));
        Assert.Equal(paris, paris.WithTimeZone(TemporalTimeZone.FromId("Europe/Paris")));
    }

    [Fact]
    public void Transitions()
    {
        var value = ZonedDateTime.Parse("2024-06-01T00:00:00+02:00[Europe/Paris]");
        Assert.Equal("2024-10-27T02:00:00+01:00[Europe/Paris]", value.GetTimeZoneTransition(TemporalTransitionDirection.Next)?.ToString());
        Assert.Equal("2024-03-31T03:00:00+02:00[Europe/Paris]", value.GetTimeZoneTransition(TemporalTransitionDirection.Previous)?.ToString());
        Assert.Null(value.WithTimeZone(TemporalTimeZone.FromOffset(TimeSpan.FromHours(2))).GetTimeZoneTransition(TemporalTransitionDirection.Next));
    }

    [Fact]
    public void WithAndRound()
    {
        var value = ZonedDateTime.Parse("2024-11-03T01:30:00-04:00[America/New_York]");
        Assert.Equal("2024-11-03T01:30:00-05:00[America/New_York]", value.With(offset: TimeSpan.FromHours(-5)).ToString());
        Assert.Equal("2024-11-03T01:45:00-04:00[America/New_York]", value.With(minute: 45).ToString());
        Assert.Equal("2024-11-03T00:00:00-04:00[America/New_York]", value.StartOfDay().ToString());
        Assert.Equal("2024-11-03T00:00:00-04:00[America/New_York]", value.WithPlainTime().ToString());
        Assert.Equal(25, value.HoursInDay);
        Assert.Equal("2024-11-03T00:00:00-04:00[America/New_York]", value.Round(TemporalUnit.Day).ToString());
        Assert.Equal("2024-11-03T02:00:00-05:00[America/New_York]", value.Add(Duration.Parse("PT1H30M")).Round(TemporalUnit.Hour).ToString());
    }

    [Fact]
    public void With_OffsetOutOfRange_Throws()
    {
        var value = ZonedDateTime.Parse("2024-11-03T01:30:00-04:00[America/New_York]");
        Assert.Throws<ArgumentOutOfRangeException>("offset", () => value.With(offset: TimeSpan.FromTicks(1L << 62), offsetOption: TemporalOffsetOption.Use));
        Assert.Throws<ArgumentOutOfRangeException>("offset", () => value.With(offset: TimeSpan.FromHours(24)));
        Assert.Equal("2024-11-03T02:30:00-05:00[America/New_York]", value.With(offset: TimeSpan.FromHours(-6), offsetOption: TemporalOffsetOption.Use).ToString());
    }

    [Fact]
    public void ToString_Options()
    {
        var value = ZonedDateTime.Parse("2024-01-03T13:05:30.123+01:00[Europe/Paris][u-ca=japanese]");
        Assert.Equal("2024-01-03T13:05:30.123+01:00[Europe/Paris][u-ca=japanese]", value.ToString());
        Assert.Equal("2024-01-03T13:05:30.123[Europe/Paris][u-ca=japanese]", value.ToString(new TemporalFormatOptions { Offset = OffsetDisplay.Never }));
        Assert.Equal("2024-01-03T13:05+01:00", value.ToString(new TemporalFormatOptions { SmallestUnit = TemporalUnit.Minute, TimeZoneName = TimeZoneNameDisplay.Never, CalendarName = CalendarNameDisplay.Never }));
        Assert.Equal("2024-01-03T13:05:30.123+01:00[!Europe/Paris][u-ca=japanese]", value.ToString(new TemporalFormatOptions { TimeZoneName = TimeZoneNameDisplay.Critical }));
    }

    [Fact]
    public void DateTimeOffset_Interop()
    {
        #region Temporal_BclInterop
        var dateTimeOffset = new DateTimeOffset(2024, 1, 3, 13, 5, 0, TimeSpan.FromHours(1));

        // A DateTimeOffset has an offset, not a time zone: it becomes a fixed-offset time zone
        var zoned = ZonedDateTime.FromDateTimeOffset(dateTimeOffset);
        Assert.Equal("2024-01-03T13:05:00+01:00[+01:00]", zoned.ToString());

        // Or the same instant in a named time zone, so that arithmetic follows its rules
        var paris = ZonedDateTime.FromDateTimeOffset(dateTimeOffset, TemporalTimeZone.FromId("Europe/Paris"));
        Assert.Equal(dateTimeOffset, paris.ToDateTimeOffset());

        Assert.Equal(new DateOnly(2024, 1, 3), paris.ToPlainDate().ToDateOnly());
        Assert.Equal(new TimeOnly(13, 5), paris.ToPlainTime().ToTimeOnly());
        Assert.Equal(TimeSpan.FromMinutes(90), Duration.Parse("PT1H30M").ToTimeSpan());
        #endregion

        var lmt = ZonedDateTime.Parse("1800-01-01T00:00:00+00:09:21[Europe/Paris]");
        Assert.Throws<InvalidOperationException>(() => lmt.ToDateTimeOffset());
        Assert.Equal(TimeSpan.FromSeconds(561), lmt.Offset);
    }
}
