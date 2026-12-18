namespace Meziantou.Framework.Temporal.Tests;

public sealed class YearMonthAndMonthDayTests
{
    [Fact]
    public void PlainYearMonth_Basics()
    {
        var value = new PlainYearMonth(2024, 2);
        Assert.Equal("2024-02", value.ToString());
        Assert.Equal(29, value.DaysInMonth);
        Assert.Equal("2025-03", value.Add(Duration.Parse("P1Y1M")).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => value.Add(Duration.Parse("P1D")));
        Assert.Equal("P1Y1M", value.Until(new PlainYearMonth(2025, 3)).ToString());
        Assert.Equal("P13M", value.Until(new PlainYearMonth(2025, 3), new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Month }).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => value.Until(new PlainYearMonth(2025, 3), new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Day }));
        Assert.Equal(new PlainDate(2024, 2, 29), value.ToPlainDate(31));
        Assert.Equal("2024-06", value.With(month: 6).ToString());
        Assert.Equal("1970-01", default(PlainYearMonth).ToString());
        Assert.True(value < new PlainYearMonth(2024, 3));
        Assert.Equal(value, PlainYearMonth.From(2024, "M02"));
    }

    [Fact]
    public void PlainMonthDay_Basics()
    {
        #region PlainMonthDay_Birthday
        var birthday = PlainMonthDay.From("M02", 29);
        Assert.Equal("02-29", birthday.ToString());

        // February 29 becomes February 28 in a common year
        Assert.Equal(new PlainDate(2023, 2, 28), birthday.ToPlainDate(2023));
        Assert.Equal(new PlainDate(2024, 2, 29), birthday.ToPlainDate(2024));
        #endregion

        Assert.Equal("01-01", default(PlainMonthDay).ToString());
        Assert.Equal(PlainMonthDay.Parse("01-01"), default);
        Assert.Equal(PlainMonthDay.Parse("--12-25"), new PlainMonthDay(12, 25));
        Assert.Equal(new PlainMonthDay(12, 25), PlainMonthDay.From(12, 25));
        Assert.Equal("12-01", new PlainMonthDay(12, 25).With(day: 1).ToString());
        Assert.Throws<ArgumentException>(() => PlainMonthDay.From(5, 1, TemporalCalendar.Hebrew));
        Assert.Equal("M05", PlainMonthDay.From(5, 1, TemporalCalendar.Hebrew, year: 5785).MonthCode);
    }
}
