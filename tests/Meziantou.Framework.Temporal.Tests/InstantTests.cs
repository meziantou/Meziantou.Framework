using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.Temporal.Tests;

public sealed class InstantTests
{
    [Fact]
    public void EpochValues()
    {
        var instant = Instant.FromEpochMilliseconds(-1);
        Assert.Equal("1969-12-31T23:59:59.999Z", instant.ToString());
        Assert.Equal(-1_000_000, instant.EpochNanoseconds);
        Assert.Equal(-1, Instant.FromEpochNanoseconds(-1).EpochMilliseconds);
        Assert.Equal(Instant.UnixEpoch, default);
        Assert.Equal("-271821-04-20T00:00:00Z", Instant.MinValue.ToString());
        Assert.Equal("+275760-09-13T00:00:00Z", Instant.MaxValue.ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => Instant.FromEpochNanoseconds(Instant.MaxValue.EpochNanoseconds + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Instant.FromEpochMilliseconds(long.MaxValue));
    }

    [Fact]
    public void Arithmetic()
    {
        var instant = Instant.Parse("2024-01-03T13:05:00+01:00");
        Assert.Equal("2024-01-03T12:05:00Z", instant.ToString());
        Assert.Equal("2024-01-04T12:05:00Z", instant.Add(Duration.Parse("P1D")).ToString());
        Assert.Equal("2024-01-02T12:05:00Z", instant.Subtract(Duration.Parse("P1D")).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => instant.Add(Duration.Parse("P1M")));
        Assert.Equal("PT90000S", instant.Until(instant + Duration.Parse("PT25H")).ToString());
        Assert.Equal("PT25H", instant.Until(instant + Duration.Parse("PT25H"), new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Hour }).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => instant.Until(instant, new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Day }));
        Assert.Equal("2024-01-03T12:00:00Z", instant.Round(new TemporalRoundingOptions { SmallestUnit = TemporalUnit.Hour, RoundingMode = TemporalRoundingMode.Floor }).ToString());
    }

    [Fact]
    public void ToString_TimeZone()
    {
        var instant = Instant.Parse("2024-01-03T12:05:00.5Z");
        Assert.Equal("2024-01-03T17:50:00.5+05:45", instant.ToString(new TemporalFormatOptions { TimeZone = TemporalTimeZone.FromId("Asia/Kathmandu") }));
        Assert.Equal("2024-01-03T12:05:01Z", instant.ToString(new TemporalFormatOptions { SmallestUnit = TemporalUnit.Second, RoundingMode = TemporalRoundingMode.HalfExpand }));
    }

    [Fact]
    public void Parse_RequiresOffset()
    {
        Assert.Throws<FormatException>(() => Instant.Parse("2024-01-03T12:05:00"));
        Assert.Equal(Instant.Parse("2024-01-03T12:05:00Z"), Instant.Parse("2024-01-03T13:05:00+01:00[Europe/Paris]"));
    }

    [Fact]
    public void Since_ResultOfInt64MinValueNanoseconds()
    {
        var later = Instant.FromEpochNanoseconds((Int128)long.MaxValue + 1);
        var options = new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Nanosecond };
        Assert.Equal(long.MinValue, Instant.UnixEpoch.Since(later, options).Nanoseconds);
        Assert.Throws<OverflowException>(() => Instant.UnixEpoch.Until(later, options));
    }

    [Fact]
    public void Bcl_Interop()
    {
        var value = new DateTimeOffset(2024, 1, 3, 13, 5, 0, TimeSpan.FromHours(1));
        var instant = Instant.FromDateTimeOffset(value);
        Assert.Equal("2024-01-03T12:05:00Z", instant.ToString());
        Assert.Equal(value, instant.ToDateTimeOffset());
        Assert.Equal(TimeSpan.Zero, instant.ToDateTimeOffset().Offset);
        Assert.Equal(instant, Instant.FromDateTime(value.UtcDateTime));
        Assert.Throws<ArgumentException>(() => Instant.FromDateTime(new DateTime(2024, 1, 3, 0, 0, 0, DateTimeKind.Unspecified)));
        Assert.Throws<OverflowException>(() => Instant.MaxValue.ToDateTimeOffset());
    }

    [Fact]
    public void TemporalNow_UsesTimeProvider()
    {
        #region TemporalNow_TimeProvider
        // FakeTimeProvider comes from the Microsoft.Extensions.TimeProvider.Testing package
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2024, 1, 3, 12, 0, 0, TimeSpan.Zero));
        timeProvider.SetLocalTimeZone(TimeZoneInfo.Utc);
        Assert.Equal("2024-01-03T12:00:00Z", TemporalNow.GetInstant(timeProvider).ToString());
        Assert.Equal(new PlainDate(2024, 1, 3), TemporalNow.GetPlainDate(timeProvider: timeProvider));
        Assert.Equal("2024-01-03T21:00:00+09:00[Asia/Tokyo]", TemporalNow.GetZonedDateTime(TemporalTimeZone.FromId("Asia/Tokyo"), timeProvider: timeProvider).ToString());
        #endregion

        Assert.Equal(TemporalTimeZone.Utc, TemporalNow.GetTimeZone(timeProvider));
        Assert.Equal(new PlainTime(12), TemporalNow.GetPlainTime(timeProvider: timeProvider));
        Assert.Equal(new PlainDateTime(2024, 1, 3, 12), TemporalNow.GetPlainDateTime(timeProvider: timeProvider));
        Assert.True(TemporalNow.GetInstant() > Instant.Parse("2024-01-01T00:00Z"));
    }
}
