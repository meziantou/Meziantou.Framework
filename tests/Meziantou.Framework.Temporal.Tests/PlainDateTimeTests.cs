namespace Meziantou.Framework.Temporal.Tests;

public sealed class PlainDateTimeTests
{
    [Fact]
    public void Fields()
    {
        var value = new PlainDateTime(2024, 1, 3, 13, 5, 30, 1, 2, 3);
        Assert.Equal("2024-01-03T13:05:30.001002003", value.ToString());
        Assert.Equal(2024, value.Year);
        Assert.Equal(3, value.Day);
        Assert.Equal(13, value.Hour);
        Assert.Equal(3, value.Nanosecond);
        Assert.Equal(new PlainDate(2024, 1, 3), value.ToPlainDate());
        Assert.Equal(new PlainTime(13, 5, 30, 1, 2, 3), value.ToPlainTime());
        Assert.Equal("1970-01-01T00:00:00", default(PlainDateTime).ToString());
    }

    [Fact]
    public void Limits()
    {
        Assert.Equal("-271821-04-19T00:00:00.000000001", PlainDateTime.MinValue.ToString());
        Assert.Equal("+275760-09-13T23:59:59.999999999", PlainDateTime.MaxValue.ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlainDateTime(-271_821, 4, 19));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlainDateTime.MaxValue.Add(new Duration(nanoseconds: 1)));
    }

    [Fact]
    public void Arithmetic()
    {
        var value = PlainDateTime.Parse("2024-01-31T22:00");
        Assert.Equal("2024-03-01T00:00:00", value.Add(Duration.Parse("P1MT2H")).ToString());
        // January 31 + 1 month would be February 31: it passes the end date, so the difference has no whole month
        Assert.Equal("P29DT2H", value.Until(PlainDateTime.Parse("2024-03-01T00:00"), new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Month }).ToString());
        Assert.Equal("P29DT2H", value.Until(PlainDateTime.Parse("2024-03-01T00:00")).ToString());
        Assert.Equal("P29D", value.Until(PlainDateTime.Parse("2024-03-01T00:00"), new TemporalDifferenceOptions { SmallestUnit = TemporalUnit.Day }).ToString());
    }

    [Fact]
    public void FromAndWith()
    {
        Assert.Equal("2024-02-29T23:59:00", PlainDateTime.From(2024, 2, 30, 24, 59).ToString());
        var value = PlainDateTime.Parse("2024-01-31T22:00");
        Assert.Equal("2024-02-29T22:30:00", value.With(month: 2, minute: 30).ToString());
        Assert.Equal("2024-01-31T00:00:00", value.WithPlainTime().ToString());
        Assert.Equal("2024-01-31T06:00:00", value.WithPlainTime(new PlainTime(6)).ToString());
        Assert.Equal("2024-01-31T22:00:00[u-ca=japanese]", value.WithCalendar(TemporalCalendar.Japanese).ToString());
    }

    [Fact]
    public void Round()
    {
        var value = PlainDateTime.Parse("2024-01-31T12:00");
        Assert.Equal("2024-02-01T00:00:00", value.Round(TemporalUnit.Day).ToString());
        Assert.Equal("2024-01-31T00:00:00", value.Round(new TemporalRoundingOptions { SmallestUnit = TemporalUnit.Day, RoundingMode = TemporalRoundingMode.HalfTrunc }).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => value.Round(new TemporalRoundingOptions { SmallestUnit = TemporalUnit.Day, RoundingIncrement = 2 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => value.Round(TemporalUnit.Month));
    }

    [Fact]
    public void DateTime_Interop()
    {
        var value = PlainDateTime.FromDateTime(new DateTime(2024, 1, 3, 13, 5, 30, DateTimeKind.Utc).AddTicks(1));
        Assert.Equal("2024-01-03T13:05:30.0000001", value.ToString());
        var dateTime = value.ToDateTime();
        Assert.Equal(DateTimeKind.Unspecified, dateTime.Kind);
        Assert.Equal(new DateTime(2024, 1, 3, 13, 5, 30, DateTimeKind.Unspecified).AddTicks(1), dateTime);
    }
}
