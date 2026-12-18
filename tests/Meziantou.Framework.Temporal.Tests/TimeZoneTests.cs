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
        Assert.False(calcutta.IsOffset);
        Assert.Contains("Europe/Paris", TemporalTimeZone.AvailableIds);
        Assert.Matches("^[0-9]{4}[a-z]$", TemporalTimeZone.DatabaseVersion);
        Assert.Throws<ArgumentOutOfRangeException>(() => TemporalTimeZone.FromId("Mars/Olympus"));
        Assert.False(TemporalTimeZone.TryFromId("Mars/Olympus", out _));
        Assert.Equal("UTC", TemporalTimeZone.Utc.Id);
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
    public void ToTimeZoneInfo_SystemZone()
    {
        global::Xunit.Assert.SkipUnless(TimeZoneInfo.TryFindSystemTimeZoneById("Europe/Paris", out var expected), "The system has no IANA time zones");
        var timeZone = TemporalTimeZone.FromId("Europe/Paris").ToTimeZoneInfo();
        Assert.Equal(expected.BaseUtcOffset, timeZone.BaseUtcOffset);
        Assert.Equal(TemporalTimeZone.FromId("Europe/Paris"), TemporalTimeZone.FromTimeZoneInfo(expected));
    }
}
