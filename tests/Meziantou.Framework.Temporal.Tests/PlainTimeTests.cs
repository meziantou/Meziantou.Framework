namespace Meziantou.Framework.Temporal.Tests;

public sealed class PlainTimeTests
{
    [Fact]
    public void Fields()
    {
        var time = new PlainTime(13, 5, 30, 123, 456, 789);
        Assert.Equal(13, time.Hour);
        Assert.Equal(5, time.Minute);
        Assert.Equal(30, time.Second);
        Assert.Equal(123, time.Millisecond);
        Assert.Equal(456, time.Microsecond);
        Assert.Equal(789, time.Nanosecond);
        Assert.Equal("13:05:30.123456789", time.ToString());
        Assert.Equal("00:00:00", default(PlainTime).ToString());
        Assert.Equal(default, PlainTime.Midnight);
    }

    [Fact]
    public void Constructor_Validates()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlainTime(24));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlainTime(minute: 60));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlainTime(nanosecond: -1));
        Assert.Equal(new PlainTime(23, 59), PlainTime.From(25, 59));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlainTime.From(25, overflow: TemporalOverflow.Reject));
    }

    [Fact]
    public void Arithmetic_WrapsAroundMidnight()
    {
        var time = new PlainTime(22, 30);
        Assert.Equal(new PlainTime(1, 0), time.Add(Duration.Parse("PT2H30M")));
        Assert.Equal(new PlainTime(22, 30), time.Add(Duration.Parse("P1D")));
        Assert.Equal(new PlainTime(20, 0), time - Duration.Parse("PT2H30M"));
        Assert.Equal("-PT22H30M", time.Until(PlainTime.Midnight).ToString());
        Assert.Equal("PT1350M", time.Since(PlainTime.Midnight, new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Minute }).ToString());
    }

    [Fact]
    public void Round()
    {
        var time = PlainTime.Parse("13:07:30.5");
        Assert.Equal(new PlainTime(13, 8), time.Round(TemporalUnit.Minute));
        Assert.Equal(new PlainTime(13, 15), time.Round(new TemporalRoundingOptions { SmallestUnit = TemporalUnit.Minute, RoundingIncrement = 15, RoundingMode = TemporalRoundingMode.Ceil }));
        Assert.Equal(PlainTime.Midnight, PlainTime.Parse("23:59:59.9").Round(TemporalUnit.Second));
        Assert.Throws<ArgumentOutOfRangeException>(() => time.Round(new TemporalRoundingOptions { SmallestUnit = TemporalUnit.Minute, RoundingIncrement = 7 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => time.Round(TemporalUnit.Day));
    }

    [Fact]
    public void ToString_Precision()
    {
        var time = PlainTime.Parse("13:07:30.123456");
        Assert.Equal("13:07", time.ToString(new TemporalFormatOptions { SmallestUnit = TemporalUnit.Minute }));
        Assert.Equal("13:07:30.12", time.ToString(new TemporalFormatOptions { FractionalSecondDigits = 2 }));
        Assert.Equal("13:07:30.13", time.ToString(new TemporalFormatOptions { FractionalSecondDigits = 2, RoundingMode = TemporalRoundingMode.Ceil }));
        Assert.Equal("13:07:30.123456000", time.ToString(new TemporalFormatOptions { FractionalSecondDigits = 9 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => time.ToString(new TemporalFormatOptions { SmallestUnit = TemporalUnit.Hour }));
        Assert.Throws<ArgumentOutOfRangeException>(() => time.ToString(new TemporalFormatOptions { FractionalSecondDigits = 10 }));
    }

    [Fact]
    public void With()
    {
        var time = new PlainTime(13, 5);
        Assert.Equal(new PlainTime(13, 45), time.With(minute: 45));
        Assert.Equal(new PlainTime(23, 5), time.With(hour: 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => time.With(hour: 30, overflow: TemporalOverflow.Reject));
    }

    [Fact]
    public void TimeOnly_Interop()
    {
        var time = PlainTime.Parse("13:05:30.123456789");
        Assert.Equal(new TimeOnly(13, 5, 30, 123, 456).Add(TimeSpan.FromTicks(7)), time.ToTimeOnly());
        Assert.Equal(new PlainTime(13, 5, 30), PlainTime.FromTimeOnly(new TimeOnly(13, 5, 30)));
    }

    [Fact]
    public void Compare()
    {
        Assert.True(new PlainTime(1) < new PlainTime(2));
        Assert.Equal(-1, PlainTime.Compare(new PlainTime(1), new PlainTime(1, nanosecond: 1)));
        Assert.Throws<FormatException>(() => PlainTime.Parse("24:00"));
        Assert.Throws<FormatException>(() => PlainTime.Parse("12:00Z"));
    }
}
