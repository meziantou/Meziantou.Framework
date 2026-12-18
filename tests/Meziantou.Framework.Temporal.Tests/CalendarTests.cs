namespace Meziantou.Framework.Temporal.Tests;

public sealed class CalendarTests
{
    [Fact]
    public void Calendars_Ids()
    {
        Assert.Equal("iso8601", TemporalCalendar.Iso8601.Id);
        Assert.Equal("islamic-umalqura", TemporalCalendar.IslamicUmmAlQura.Id);
        Assert.Contains("hebrew", TemporalCalendar.AvailableIds);
        Assert.HasCount(16, TemporalCalendar.AvailableIds);
        Assert.Equal(TemporalCalendar.EthiopicAmeteAlem, TemporalCalendar.FromId("ethiopic-amete-alem"));
        Assert.Equal(TemporalCalendar.Gregorian, TemporalCalendar.FromId("GREGORY"));
        Assert.Throws<ArgumentOutOfRangeException>(() => TemporalCalendar.FromId("unknown"));
        Assert.False(TemporalCalendar.TryFromId("islamic", out _));
        Assert.False(TemporalCalendar.TryFromId(null, out _));
    }

    [Fact]
    public void Hebrew_LeapMonth()
    {
        #region Calendar_Hebrew
        // 5784 is a leap year of the Hebrew calendar: Adar I (M05L) comes before Adar (M06)
        var date = PlainDate.From(5784, "M05L", 1, TemporalCalendar.Hebrew);
        Assert.Equal("2024-02-10[u-ca=hebrew]", date.ToString());
        Assert.Equal(6, date.Month);
        Assert.Equal(13, date.MonthsInYear);

        // Adding a year keeps the month code when it exists: 5785 has no Adar I, the month becomes Adar
        Assert.Equal("M06", date.Add(Duration.Parse("P1Y")).MonthCode);
        #endregion
    }

    [Fact]
    public void Japanese_Eras()
    {
        #region Calendar_Japanese
        var date = PlainDate.From("reiwa", 6, "M01", 3, TemporalCalendar.Japanese);
        Assert.Equal(2024, date.Year);
        Assert.Equal("reiwa", date.Era);
        Assert.Equal(6, date.EraYear);

        var heisei = new PlainDate(2019, 4, 30, TemporalCalendar.Japanese);
        Assert.Equal("heisei", heisei.Era);
        Assert.Equal(31, heisei.EraYear);
        #endregion
    }

    [Fact]
    public void Chinese_LeapMonth()
    {
        var date = PlainDate.Parse("2023-04-01[u-ca=chinese]");
        Assert.Equal("M02L", date.MonthCode);
        Assert.Equal(13, date.MonthsInYear);
    }

    [Fact]
    public void Era_InCalendarWithoutEras_Throws()
    {
        Assert.Throws<ArgumentException>(() => PlainDate.From("ce", 2024, "M01", 1, TemporalCalendar.Chinese));
        Assert.Throws<ArgumentException>(() => default(PlainDate).With(era: "ce"));
    }

    [Fact]
    public void With_NoField_Throws()
    {
        Assert.Throws<ArgumentException>(() => default(PlainDate).With());
        Assert.Throws<ArgumentException>(() => default(PlainTime).With());
        Assert.Throws<ArgumentException>(() => default(PlainDateTime).With());
        Assert.Throws<ArgumentException>(() => default(ZonedDateTime).With());
    }

    [Fact]
    public void ToString_CalendarName()
    {
        var date = PlainDate.Parse("2024-01-03");
        Assert.Equal("2024-01-03[u-ca=iso8601]", date.ToString(new TemporalFormatOptions { CalendarName = CalendarNameDisplay.Always }));
        Assert.Equal("2024-01-03[!u-ca=iso8601]", date.ToString(new TemporalFormatOptions { CalendarName = CalendarNameDisplay.Critical }));
        Assert.Equal("2024-01-03", date.WithCalendar(TemporalCalendar.Gregorian).ToString(new TemporalFormatOptions { CalendarName = CalendarNameDisplay.Never }));
    }
}
