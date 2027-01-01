namespace Meziantou.Framework.Temporal.Tests;

public sealed class TimeZoneTests
{
    [Fact]
    public void Identifiers()
    {
        var calcutta = TemporalTimeZone.FromId("asia/calcutta");
        Assert.Equal("Asia/Calcutta", calcutta.Id);
        Assert.Equal("Asia/Kolkata", calcutta.PrimaryId);
        Assert.Equal(TemporalTimeZone.FromId("Asia/Kolkata"), calcutta);
        Assert.Equal(TemporalTimeZone.Utc, TemporalTimeZone.FromId("Etc/GMT"));
        Assert.Equal(TemporalTimeZone.FromId("Etc/UTC"), TemporalTimeZone.FromId("Etc/GMT"));
        Assert.NotEqual(TemporalTimeZone.Utc, TemporalTimeZone.FromId("+00:00"));
        Assert.False(calcutta.IsOffset);
        Assert.Contains("Europe/Paris", TemporalTimeZone.AvailableIds);
        Assert.Matches("^[0-9]{4}[a-z]$", TemporalTimeZone.DatabaseVersion);
        Assert.Throws<ArgumentOutOfRangeException>(() => TemporalTimeZone.FromId("Mars/Olympus"));
        Assert.False(TemporalTimeZone.TryFromId("Mars/Olympus", out _));
        Assert.Equal("UTC", TemporalTimeZone.Utc.Id);
    }

    [Fact]
    public void Equality_LinksOfTheDatabase()
    {
        foreach (var id in TemporalTimeZone.AvailableIds)
        {
            var timeZone = TemporalTimeZone.FromId(id);
            var primary = TemporalTimeZone.FromId(timeZone.PrimaryId);
            Assert.Equal(primary, timeZone);
            Assert.Equal(primary.GetHashCode(), timeZone.GetHashCode());
        }
    }

    [Fact]
    public void Offsets()
    {
        var offset = TemporalTimeZone.FromId("+05:30");
        Assert.True(offset.IsOffset);
        Assert.Equal(offset, TemporalTimeZone.FromOffset(new TimeSpan(5, 30, 0)));
        Assert.Equal("-08:00", TemporalTimeZone.FromOffset(TimeSpan.FromHours(-8)).Id);
        Assert.Throws<ArgumentOutOfRangeException>(() => TemporalTimeZone.FromOffset(TimeSpan.FromSeconds(30)));
        Assert.Throws<ArgumentOutOfRangeException>(() => TemporalTimeZone.FromOffset(TimeSpan.FromHours(24)));
    }

    [Fact]
    public void GetOffsetAndTransitions()
    {
        #region TemporalTimeZone_Transitions
        var paris = TemporalTimeZone.FromId("Europe/Paris");
        var instant = Instant.Parse("2024-06-01T00:00:00Z");
        Assert.Equal(TimeSpan.FromHours(2), paris.GetOffset(instant));

        // The next change of offset: the end of summer time
        Assert.Equal(Instant.Parse("2024-10-27T01:00:00Z"), paris.GetNextTransition(instant));
        Assert.Equal(Instant.Parse("2024-03-31T01:00:00Z"), paris.GetPreviousTransition(instant));
        #endregion

        Assert.Null(TemporalTimeZone.Utc.GetNextTransition(instant));
    }

    [Fact]
    public void TimeZoneInfo_Interop()
    {
        #region TemporalTimeZone_TimeZoneInfo
        // A TimeZoneInfo converts implicitly, using its IANA identifier
        TemporalTimeZone utc = TimeZoneInfo.Utc;
        Assert.Equal(TemporalTimeZone.Utc, utc);

        var zoned = Instant.Parse("2024-06-01T00:00:00Z").ToZonedDateTime(TimeZoneInfo.Utc);
        Assert.Equal("2024-06-01T00:00:00+00:00[UTC]", zoned.ToString());
        #endregion

        var custom = TimeZoneInfo.CreateCustomTimeZone("Custom", TimeSpan.FromHours(3), "Custom", "Custom");
        var converted = TemporalTimeZone.FromTimeZoneInfo(custom);
        Assert.Equal(TimeSpan.FromHours(3), converted.GetOffset(Instant.UnixEpoch));
        Assert.Same(custom, converted.ToTimeZoneInfo());
        Assert.Equal(TimeSpan.FromHours(5), TemporalTimeZone.FromOffset(TimeSpan.FromHours(5)).ToTimeZoneInfo().BaseUtcOffset);
        Assert.Equal(TimeZoneInfo.Utc, TemporalTimeZone.Utc.ToTimeZoneInfo());
        Assert.NotNull(TemporalTimeZone.Local);
    }

    [Fact]
    public void CustomTimeZone_WithRules()
    {
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date,
            DateTime.MaxValue.Date,
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0, DateTimeKind.Unspecified), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0, DateTimeKind.Unspecified), 10, 5, DayOfWeek.Sunday));
        var custom = TimeZoneInfo.CreateCustomTimeZone("MyCustomZone", TimeSpan.FromHours(1), "MyCustomZone", "MyCustomZone", "MyCustomZone DST", [rule]);
        var zoned = Instant.Parse("2024-06-01T00:00:00Z").ToZonedDateTime(custom);
        Assert.Equal(TimeSpan.FromHours(2), zoned.Offset);
        Assert.Equal("2024-06-01T02:00:00+02:00[MyCustomZone]", zoned.ToString());
        Assert.Throws<FormatException>(() => ZonedDateTime.Parse(zoned.ToString()));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Serialize(zoned));

        // The value in a time zone of the database can be serialized
        var paris = zoned.WithTimeZone(TemporalTimeZone.FromId("Europe/Paris"));
        Assert.Equal(paris, System.Text.Json.JsonSerializer.Deserialize<ZonedDateTime>(System.Text.Json.JsonSerializer.Serialize(paris)));
    }

    [Theory]
    [InlineData(9998, 9999)] // Open-ended: the rule ends with the range of DateTime
    [InlineData(9999, 9999)]
    [InlineData(9997, 9999)] // The last year has daylight saving time too
    [InlineData(9997, 9998)] // Bounded
    [InlineData(9998, 9998)]
    public void CustomTimeZone_RuleAtTheEndOfTheRange(int firstYear, int lastYear)
    {
        foreach (var baseOffset in new[] { -12, -5, 0, 5, 12 })
        {
            // Daylight saving time from March 1 to November 1, at 02:00
            var zone = CreateZone(baseOffset, firstYear, lastYear, CreateTransition(3, 1, 2), CreateTransition(11, 1, 2));
            TemporalTimeZone timeZone = zone;
            Assert.Equal(TimeSpan.FromHours(baseOffset + 1), timeZone.GetOffset(Instant.Parse($"{firstYear}-06-01T00:00:00Z")));
            Assert.Equal(TimeSpan.FromHours(baseOffset), timeZone.GetOffset(Instant.Parse($"{firstYear}-12-01T00:00:00Z")));
            AssertSameOffsets(zone, firstYear - 1, 9999);
        }
    }

    [Fact]
    public void CustomTimeZone_RuleAtTheEndOfTheRange_LastDay()
    {
        // The daylight saving time starts on the last day of the range
        var zone = CreateZone(baseOffset: 0, 9999, 9999, CreateTransition(12, 31, 12), CreateTransition(6, 1, 2));
        TemporalTimeZone timeZone = zone;
        Assert.Equal(Instant.Parse("9999-12-31T12:00:00Z"), timeZone.GetNextTransition(Instant.Parse("9999-12-01T00:00:00Z")));

        // The last rule ends with the year 9998, in the year 9999 of UTC
        timeZone = CreateZone(baseOffset: -5, 9990, 9998, CreateTransition(10, 1, 2), CreateTransition(3, 1, 2));
        Assert.Equal(TimeSpan.FromHours(-4), timeZone.GetOffset(Instant.Parse("9998-12-31T00:00:00Z")));
        Assert.Equal(TimeSpan.FromHours(-5), timeZone.GetOffset(Instant.Parse("9999-01-02T00:00:00Z")));
    }

    [Theory]
    [InlineData(9997)]
    [InlineData(9998)]
    [InlineData(9999)]
    public void CustomTimeZone_TransitionAfterTheEndOfTheRange(int firstYear)
    {
        // The last transition is in the year 10000 of UTC: TimeZoneInfo.GetUtcOffset throws in the year 9999 on .NET 10
        TemporalTimeZone timeZone = CreateZone(baseOffset: -5, firstYear, 9999, CreateTransition(3, 1, 2), CreateTransition(12, 31, 22));
        Assert.Equal(TimeSpan.FromHours(-5), timeZone.GetOffset(Instant.Parse("9996-06-01T00:00:00Z")));
        Assert.Equal(TimeSpan.FromHours(firstYear is 9997 ? -4 : -5), timeZone.GetOffset(Instant.Parse("9997-06-01T00:00:00Z")));
        Assert.Equal(TimeSpan.FromHours(firstYear is 9999 ? -5 : -4), timeZone.GetOffset(Instant.Parse("9998-06-01T00:00:00Z")));
        Assert.Equal(TimeSpan.FromHours(-5), timeZone.GetOffset(Instant.Parse("9999-01-02T00:00:00Z")));
    }

    [Theory]
    [InlineData(3, 1, 2, 8)]
    [InlineData(3, 1, 2, 4)] // One hour of daylight saving time
    [InlineData(6, 15, 0, 23)]
    [InlineData(2, 29, 2, 8)] // The last day of February in the other years
    [InlineData(12, 31, 18, 23)] // In the next year of UTC when the base offset is negative
    public void CustomTimeZone_TransitionsOnTheSameDay(int month, int day, int startHour, int endHour)
    {
        foreach (var lastYear in new[] { 2025, 2026, 9999 })
        {
            foreach (var baseOffset in new[] { -12, -5, 0, 5, 12 })
            {
                var zone = CreateZone(baseOffset, 2024, lastYear, CreateTransition(month, day, startHour), CreateTransition(month, day, endHour));
                TemporalTimeZone timeZone = zone;
                var start = Instant.FromDateTimeOffset(new DateTimeOffset(2024, month, day, startHour, 0, 0, TimeSpan.FromHours(baseOffset)));
                var end = Instant.FromDateTimeOffset(new DateTimeOffset(2024, month, day, endHour, 0, 0, TimeSpan.FromHours(baseOffset + 1)));
                Assert.Equal(start, timeZone.GetNextTransition(Instant.Parse("2023-06-01T00:00:00Z")));
                Assert.Equal(end, timeZone.GetNextTransition(start));
                Assert.Equal(TimeSpan.FromHours(baseOffset + 1), timeZone.GetOffset(start));
                Assert.Equal(TimeSpan.FromHours(baseOffset), timeZone.GetOffset(end));
                AssertSameOffsets(zone, 2023, 2029);
            }
        }
    }

    [Fact]
    public void CustomTimeZone_TransitionsOnTheSameDay_SeveralRules()
    {
        // A day of daylight saving time in 2024, a longer period in 2025, and two hours every year from 2026
        TimeZoneInfo.AdjustmentRule[] rules =
        [
            CreateRule(2024, 2024, CreateTransition(3, 1, 2), CreateTransition(3, 1, 8)),
            CreateRule(2025, 2025, CreateTransition(3, 1, 2), CreateTransition(10, 1, 2)),
            CreateRule(2026, 9999, CreateTransition(5, 2, 10), CreateTransition(5, 2, 13)),
        ];
        foreach (var baseOffset in new[] { -12, -5, 0, 5, 12 })
        {
            AssertSameOffsets(TimeZoneInfo.CreateCustomTimeZone("Custom", TimeSpan.FromHours(baseOffset), "Custom", "Custom", "Custom DST", rules), 2023, 2029);
        }
    }

    private static TimeZoneInfo.TransitionTime CreateTransition(int month, int day, int hour)
    {
        return TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, hour, 0, 0, DateTimeKind.Unspecified), month, day);
    }

    private static TimeZoneInfo.AdjustmentRule CreateRule(int firstYear, int lastYear, TimeZoneInfo.TransitionTime start, TimeZoneInfo.TransitionTime end)
    {
        return TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(firstYear, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
            new DateTime(lastYear, 12, 31, 0, 0, 0, DateTimeKind.Unspecified),
            TimeSpan.FromHours(1),
            start,
            end);
    }

    private static TimeZoneInfo CreateZone(int baseOffset, int firstYear, int lastYear, TimeZoneInfo.TransitionTime start, TimeZoneInfo.TransitionTime end)
    {
        return TimeZoneInfo.CreateCustomTimeZone("Custom", TimeSpan.FromHours(baseOffset), "Custom", "Custom", "Custom DST", [CreateRule(firstYear, lastYear, start, end)]);
    }

    /// <summary>Compares the offsets of a zone with the ones of its <see cref="TimeZoneInfo"/>, every 30 minutes.</summary>
    private static void AssertSameOffsets(TimeZoneInfo zone, int firstYear, int lastYear)
    {
        TemporalTimeZone timeZone = zone;
        var last = new DateTimeOffset(lastYear, 12, 31, 23, 30, 0, TimeSpan.Zero);
        for (var instant = new DateTimeOffset(firstYear, 1, 1, 0, 0, 0, TimeSpan.Zero); ; instant += TimeSpan.FromMinutes(30))
        {
            var expected = zone.GetUtcOffset(instant);
            var actual = timeZone.GetOffset(Instant.FromDateTimeOffset(instant));
            if (expected != actual)
                Assert.Fail($"The offset at {instant:u} is {actual} instead of {expected} (base offset: {zone.BaseUtcOffset})");

            if (instant == last)
                break;
        }
    }

    [Fact]
    public void CustomTimeZone_Equality()
    {
        #region TemporalTimeZone_CustomTimeZone
        // Daylight saving time from March 1 to October 1, at 02:00
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date,
            DateTime.MaxValue.Date,
            daylightDelta: TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0, DateTimeKind.Unspecified), month: 3, day: 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0, DateTimeKind.Unspecified), month: 10, day: 1));
        var office = TimeZoneInfo.CreateCustomTimeZone("Custom/Office", TimeSpan.FromHours(1), "Office", "Office", "Office DST", [rule]);
        var otherOffice = TimeZoneInfo.CreateCustomTimeZone("Custom/Office", TimeSpan.FromHours(5), "Office", "Office", "Office DST", [rule]);

        var instant = Instant.Parse("2026-01-01T00:00:00Z");
        var zoned = instant.ToZonedDateTime(office);
        var otherZoned = instant.ToZonedDateTime(otherOffice);
        Assert.Equal("2026-01-01T01:00:00+01:00[Custom/Office]", zoned.ToString());
        Assert.Equal("2026-01-01T05:00:00+05:00[Custom/Office]", otherZoned.ToString());

        // The identifiers are the same, but not the rules
        Assert.NotEqual(zoned, otherZoned);
        #endregion

        Assert.NotEqual(zoned.TimeZone, otherZoned.TimeZone);
        Assert.False(zoned.TimeZone == otherZoned.TimeZone);

        // The difference in days depends on the time zone
        var days = new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Day };
        Assert.Throws<ArgumentOutOfRangeException>(() => zoned.Until(otherZoned, days));

        // Another instance with the same rules is equal, and so are its values
        var sameOffice = TimeZoneInfo.CreateCustomTimeZone("Custom/Office", TimeSpan.FromHours(1), "Office", "Office", "Office DST", [rule]);
        var sameZoned = instant.ToZonedDateTime(sameOffice);
        Assert.Equal(zoned, sameZoned);
        Assert.Equal(zoned.GetHashCode(), sameZoned.GetHashCode());
        Assert.Equal(zoned.TimeZone.GetHashCode(), sameZoned.TimeZone.GetHashCode());
        Assert.True(zoned.Until(sameZoned, days).IsZero);

        // The same rules with another identifier
        Assert.NotEqual(zoned.TimeZone, TimeZoneInfo.CreateCustomTimeZone("Custom/Home", TimeSpan.FromHours(1), "Home", "Home", "Home DST", [rule]));
    }

    [Theory]
    [InlineData(4, 1, 60)] // The start of the daylight saving time
    [InlineData(3, 2, 60)]
    [InlineData(3, 1, 30)] // The offset of the daylight saving time
    public void CustomTimeZone_Equality_DifferentRules(int startMonth, int startDay, int deltaMinutes)
    {
        TemporalTimeZone reference = CreateZone("Custom", 2000, 3, 1, 60);
        Assert.Equal(reference, CreateZone("Custom", 2000, 3, 1, 60));
        Assert.NotEqual(reference, CreateZone("Custom", 2000, startMonth, startDay, deltaMinutes));

        // The first year of the rule
        Assert.NotEqual(reference, CreateZone("Custom", 2001, 3, 1, 60));
    }

    [Fact]
    public void CustomTimeZone_WithRules_OffsetIdentifier()
    {
        // The identifier is an offset, but the zone has daylight saving time: it is not an offset time zone
        TemporalTimeZone timeZone = CreateZone("+01:00", 2000, 3, 1, 60);
        Assert.False(timeZone.IsOffset);
        Assert.Equal(TimeSpan.FromHours(1), timeZone.GetOffset(Instant.Parse("2024-01-01T00:00:00Z")));
        Assert.Equal(TimeSpan.FromHours(2), timeZone.GetOffset(Instant.Parse("2024-06-01T00:00:00Z")));
        Assert.NotEqual(TemporalTimeZone.FromId("+01:00"), timeZone);
        Assert.NotEqual(timeZone, TemporalTimeZone.FromId("+01:00"));
        Assert.NotEqual(timeZone, CreateZone("+01:00", 2000, 4, 1, 60));

        // The string does not have the rules: it is read as an offset time zone, when the offset is the one of the identifier
        var winter = Instant.Parse("2024-01-01T00:00:00Z").ToZonedDateTime(timeZone);
        Assert.Equal("2024-01-01T01:00:00+01:00[+01:00]", winter.ToString());
        Assert.Equal(TemporalTimeZone.FromId("+01:00"), ZonedDateTime.Parse(winter.ToString()).TimeZone);
        Assert.Throws<FormatException>(() => ZonedDateTime.Parse("2024-06-01T02:00:00+02:00[+01:00]"));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Serialize(winter));
    }

    [Theory]
    [InlineData("Europe/Paris")]
    [InlineData("Romance Standard Time")]
    public void CustomTimeZone_IdentifierOfTheDatabase(string id)
    {
        // The rules are the ones of the database, whatever the rules of the TimeZoneInfo
        var custom = TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromHours(5), "Custom", "Custom");
        var timeZone = TemporalTimeZone.FromTimeZoneInfo(custom);
        Assert.Equal(TemporalTimeZone.FromId("Europe/Paris"), timeZone);
        Assert.Equal("2026-01-01T01:00:00+01:00[Europe/Paris]", Instant.Parse("2026-01-01T00:00:00Z").ToZonedDateTime(timeZone).ToString());
        Assert.Same(custom, timeZone.ToTimeZoneInfo());
    }

    [Theory]
    [InlineData("UTC")]
    [InlineData("utc")]
    [InlineData("Etc/UTC")]
    public void CustomTimeZone_IdentifierOfUtc(string id)
    {
        var custom = TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromHours(5), "Custom", "Custom");
        var timeZone = TemporalTimeZone.FromTimeZoneInfo(custom);
        Assert.Equal(TemporalTimeZone.Utc, timeZone);
        Assert.Equal(TimeSpan.Zero, timeZone.GetOffset(Instant.UnixEpoch));
        Assert.Same(custom, timeZone.ToTimeZoneInfo());
        Assert.Same(TemporalTimeZone.Utc, TemporalTimeZone.FromTimeZoneInfo(TimeZoneInfo.Utc));
    }

    private static TimeZoneInfo CreateZone(string id, int firstYear, int startMonth, int startDay, int deltaMinutes)
    {
        var time = new DateTime(1, 1, 1, 2, 0, 0, DateTimeKind.Unspecified);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(firstYear, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
            DateTime.MaxValue.Date,
            TimeSpan.FromMinutes(deltaMinutes),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(time, startMonth, startDay),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(time, 10, 1));
        return TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromHours(1), "Custom", "Custom", "Custom DST", [rule]);
    }

    [Fact]
    public void ToTimeZoneInfo_SystemZone()
    {
        global::Xunit.Assert.SkipUnless(TimeZoneInfo.TryFindSystemTimeZoneById("Europe/Paris", out var expected), "The system has no IANA time zones");
        var timeZone = TemporalTimeZone.FromId("Europe/Paris").ToTimeZoneInfo();
        Assert.Equal(expected.BaseUtcOffset, timeZone.BaseUtcOffset);
        Assert.Equal(TemporalTimeZone.FromId("Europe/Paris"), TemporalTimeZone.FromTimeZoneInfo(expected));
    }
}
