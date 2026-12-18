namespace Meziantou.Framework.Temporal.Tests;

public sealed class DurationTests
{
    [Fact]
    public void Constructor_Validates()
    {
        Assert.Equal("P1Y2M3W4DT5H6M7.00800901S", new Duration(1, 2, 3, 4, 5, 6, 7, 8, 9, 10).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Duration(years: 1, months: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Duration(years: 1L << 32));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Duration(seconds: long.MaxValue));
        Assert.Equal("PT0S", Duration.Zero.ToString());
        Assert.True(default(Duration).IsZero);
        Assert.Equal(-1, Duration.Parse("-PT1S").Sign);
    }

    [Fact]
    public void Round_RelativeTo()
    {
        #region Duration_RoundRelativeTo
        var duration = Duration.Parse("PT130H");

        // Without a reference date, a day is 24 hours
        Assert.Equal("P5DT10H", duration.Round(new DurationRoundingOptions { LargestUnit = TemporalUnit.Day }).ToString());

        // Months have no fixed length: the reference date gives their lengths
        var months = Duration.Parse("P45D");
        Assert.Equal("P1M16D", months.Round(new DurationRoundingOptions { LargestUnit = TemporalUnit.Month, RelativeTo = new PlainDate(2024, 2, 1) }).ToString());
        Assert.Equal("P1M14D", months.Round(new DurationRoundingOptions { LargestUnit = TemporalUnit.Month, RelativeTo = new PlainDate(2024, 3, 1) }).ToString());

        // In a time zone, the day of a daylight saving time change has 23 or 25 hours
        var dstChange = ZonedDateTime.Parse("2024-03-10T00:00:00-05:00[America/New_York]");
        Assert.Equal("P1DT1H", Duration.Parse("PT24H").Round(new DurationRoundingOptions { LargestUnit = TemporalUnit.Day, RelativeTo = dstChange }).ToString());
        Assert.Equal(1.0, Duration.Parse("PT23H").Total(TemporalUnit.Day, dstChange));
        #endregion

        Assert.Throws<ArgumentException>(() => months.Round(new DurationRoundingOptions { LargestUnit = TemporalUnit.Month }));
        Assert.Throws<ArgumentException>(() => duration.Round(new DurationRoundingOptions()));
    }

    [Fact]
    public void Compare()
    {
        Assert.Equal(0, Duration.Compare(Duration.Parse("PT24H"), Duration.Parse("P1D")));
        Assert.Equal(1, Duration.Compare(Duration.Parse("PT24H"), Duration.Parse("P1D"), ZonedDateTime.Parse("2024-03-10T00:00:00-05:00[America/New_York]")));
        Assert.Equal(-1, Duration.Compare(Duration.Parse("P1M"), Duration.Parse("P31D"), new PlainDate(2024, 2, 1)));
        Assert.Throws<ArgumentException>(() => Duration.Compare(Duration.Parse("P1M"), Duration.Parse("P31D")));
    }

    [Fact]
    public void Arithmetic()
    {
        var duration = Duration.Parse("PT1H30M");
        Assert.Equal(Duration.Parse("PT3H"), duration + duration);
        Assert.Equal(Duration.Zero, duration - duration);
        Assert.Equal(Duration.Parse("-PT1H30M"), -duration);
        Assert.Equal(Duration.Parse("PT1H30M"), (-duration).Abs());
        Assert.Throws<ArgumentOutOfRangeException>(() => Duration.Parse("P1M").Add(Duration.Parse("P1D")));
        Assert.Equal(Duration.Parse("PT2H30M"), duration.With(hours: 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => duration.With(hours: -2));
    }

    [Fact]
    public void Subtract_Int64MinValueFields()
    {
        var duration = new Duration(nanoseconds: long.MinValue);
        Assert.Equal(Duration.Zero, duration.Subtract(duration));
        Assert.Equal(Duration.Zero, duration - duration);
        Assert.Throws<OverflowException>(() => duration.Negate());
        Assert.Equal(Instant.FromEpochNanoseconds((Int128)long.MaxValue + 1), Instant.UnixEpoch.Subtract(duration));
        Assert.Equal(new PlainTime(23, 47, 16, 854, 775, 808), PlainTime.Midnight.Subtract(duration));
        Assert.Equal(new PlainDateTime(2262, 4, 11, 23, 47, 16, 854, 775, 808), new PlainDateTime(1970, 1, 1).Subtract(duration));
        Assert.Equal("2262-04-11T23:47:16.854775808+00:00[UTC]", default(ZonedDateTime).Subtract(duration).ToString());
        Assert.Equal(new PlainDate(2262, 4, 11), new PlainDate(1970, 1, 1).Subtract(duration));
    }

    [Fact]
    public void Total()
    {
        Assert.Equal(1.5, Duration.Parse("PT1H30M").Total(TemporalUnit.Hour));
        Assert.Equal(90.0, Duration.Parse("PT1H30M").Total(TemporalUnit.Minute));
        // April 1 + 1 month + 15 days is May 16: 15 of the 31 days of May
        Assert.Equal(1 + (15.0 / 31), Duration.Parse("P1M15D").Total(TemporalUnit.Month, new PlainDate(2024, 4, 1)));
    }

    [Fact]
    public void Until_LargeNanoseconds_IsExact()
    {
        // JavaScript stores the fields as numbers, which are not exact above 2^53
        var start = new PlainDateTime(1999, 12, 31, 23, 59, 59, 999, 999, 999);
        var end = new PlainDateTime(2020, 2, 29);
        var duration = start.Until(end, new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Nanosecond });
        Assert.Equal(636_249_600_000_000_001L, duration.Nanoseconds);
        Assert.Equal("PT636249600.000000001S", duration.ToString());
    }

    [Fact]
    public void Until_FieldLargerThanInt64_Throws()
    {
        Assert.Throws<OverflowException>(() => PlainDateTime.MinValue.Until(PlainDateTime.MaxValue, new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Nanosecond }));
    }

    [Fact]
    public void TimeSpan_Interop()
    {
        Assert.Equal("PT26H3M4.005S", Duration.FromTimeSpan(new TimeSpan(1, 2, 3, 4, 5)).ToString());
        Assert.Equal(new TimeSpan(1, 2, 3, 4, 5), Duration.Parse("P1DT2H3M4.005S").ToTimeSpan());
        Assert.Throws<InvalidOperationException>(() => Duration.Parse("P1M").ToTimeSpan());
    }

    [Fact]
    public void Parse_Formats()
    {
        Assert.Equal(Duration.Parse("PT1H30M"), Duration.Parse("PT1.5H"));
        Assert.Equal(Duration.Parse("PT1H30M"), Duration.Parse("pt1h30m"));
        Assert.Throws<FormatException>(() => Duration.Parse("P"));
        Assert.Throws<FormatException>(() => Duration.Parse("PT"));
        Assert.Throws<FormatException>(() => Duration.Parse("P1.5Y"));
        Assert.Throws<FormatException>(() => Duration.Parse("P99999999999999999999Y"));
        Assert.Equal("PT1.5S", Duration.Parse("PT1.5S").ToString(new TemporalFormatOptions { FractionalSecondDigits = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Duration.Parse("PT1S").ToString(new TemporalFormatOptions { SmallestUnit = TemporalUnit.Hour }));
    }
}
