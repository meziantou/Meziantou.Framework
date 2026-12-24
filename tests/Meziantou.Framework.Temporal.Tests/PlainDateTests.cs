using System.Text.Json;

namespace Meziantou.Framework.Temporal.Tests;

public sealed class PlainDateTests
{
    [Fact]
    public void Default_IsUnixEpochDate()
    {
        var date = default(PlainDate);
        Assert.Equal("1970-01-01", date.ToString());
        Assert.Equal(TemporalCalendar.Iso8601, date.Calendar);
        Assert.Equal(PlainDate.Parse("1970-01-01"), date);
    }

    [Fact]
    public void Constructor_ValidatesDate()
    {
        Assert.Equal("2024-02-29", new PlainDate(2024, 2, 29).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlainDate(2023, 2, 29));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlainDate(2024, 13, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlainDate(275_760, 9, 14));
    }

    [Fact]
    public void MinValueAndMaxValue()
    {
        Assert.Equal("-271821-04-19", PlainDate.MinValue.ToString());
        Assert.Equal("+275760-09-13", PlainDate.MaxValue.ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => PlainDate.MaxValue.Add(new Duration(days: 1)));
    }

    [Fact]
    public void From_Constrain_Reject()
    {
        Assert.Equal("2023-02-28", PlainDate.From(2023, 2, 31).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => PlainDate.From(2023, 2, 31, overflow: TemporalOverflow.Reject));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlainDate.From(2023, 0, 1));
    }

    [Fact]
    public void Fields()
    {
        var date = PlainDate.Parse("2024-12-30");
        Assert.Equal(2024, date.Year);
        Assert.Equal(12, date.Month);
        Assert.Equal("M12", date.MonthCode);
        Assert.Equal(30, date.Day);
        Assert.Equal(1, date.DayOfWeek);
        Assert.Equal(365, date.DayOfYear);
        Assert.Equal(1, date.WeekOfYear);
        Assert.Equal(2025, date.YearOfWeek);
        Assert.Equal(31, date.DaysInMonth);
        Assert.Equal(366, date.DaysInYear);
        Assert.Equal(12, date.MonthsInYear);
        Assert.True(date.InLeapYear);
        Assert.Null(date.Era);
        Assert.Null(date.EraYear);
    }

    [Fact]
    public void Arithmetic_EndOfMonth()
    {
        #region PlainDate_Arithmetic
        var date = PlainDate.Parse("2024-01-31");

        // Adding a month keeps the day when it exists, and uses the last day of the month otherwise
        Assert.Equal("2024-02-29", date.Add(Duration.Parse("P1M")).ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => date.Add(Duration.Parse("P1M"), TemporalOverflow.Reject));

        // The difference between two dates, in the largest unit of the options
        var other = new PlainDate(2025, 3, 15);
        Assert.Equal("P409D", date.Until(other).ToString());
        Assert.Equal("P1Y1M15D", date.Until(other, new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Year }).ToString());

        // A copy with some fields replaced
        Assert.Equal("2024-01-01", date.With(day: 1).ToString());
        #endregion
    }

    [Fact]
    public void Since_IsNegatedUntil()
    {
        var a = PlainDate.Parse("2024-01-31");
        var b = PlainDate.Parse("2024-03-01");
        Assert.Equal("P30D", b.Since(a).ToString());
        Assert.Equal("-P30D", a.Since(b).ToString());
        Assert.Equal(Duration.Zero, a.Until(a));
    }

    [Fact]
    public void Until_DifferentCalendars_Throws()
    {
        var iso = PlainDate.Parse("2024-01-31");
        Assert.Throws<ArgumentOutOfRangeException>(() => iso.Until(iso.WithCalendar(TemporalCalendar.Hebrew)));
    }

    [Fact]
    public void CompareAndEquals_DifferOnCalendar()
    {
        var iso = PlainDate.Parse("2024-01-31");
        var hebrew = iso.WithCalendar(TemporalCalendar.Hebrew);
        Assert.Equal(0, PlainDate.Compare(iso, hebrew));
        Assert.NotEqual(iso, hebrew);
        Assert.True(iso < PlainDate.Parse("2024-02-01"));
        Assert.True(iso >= hebrew);
        Assert.Equal(1, iso.CompareTo(null));
    }

    [Fact]
    public void ToPlainDateTimeAndZonedDateTime()
    {
        var date = PlainDate.Parse("2024-03-10");
        Assert.Equal("2024-03-10T13:30:00", date.ToPlainDateTime(new PlainTime(13, 30)).ToString());
        Assert.Equal("2024-03-10T00:00:00", date.ToPlainDateTime().ToString());

        // A time skipped by the time zone uses the later instant
        var newYork = TemporalTimeZone.FromId("America/New_York");
        Assert.Equal("2024-03-10T03:30:00-04:00[America/New_York]", date.ToZonedDateTime(newYork, new PlainTime(2, 30)).ToString());

        // The start of the day is not always midnight
        var santiago = TemporalTimeZone.FromId("America/Santiago");
        Assert.Equal("2024-09-08T01:00:00-03:00[America/Santiago]", PlainDate.Parse("2024-09-08").ToZonedDateTime(santiago).ToString());
    }

    [Fact]
    public void ToPlainYearMonthAndMonthDay()
    {
        var date = PlainDate.Parse("2024-02-29");
        Assert.Equal("2024-02", date.ToPlainYearMonth().ToString());
        Assert.Equal("02-29", date.ToPlainMonthDay().ToString());
    }

    [Fact]
    public void Parse_Invalid()
    {
        Assert.Throws<FormatException>(() => PlainDate.Parse("2024-02-30"));
        Assert.Throws<FormatException>(() => PlainDate.Parse("2024-01-01Z"));
        Assert.Throws<FormatException>(() => PlainDate.Parse("2024-01-01[u-ca=unknown]"));
        Assert.Throws<FormatException>(() => PlainDate.Parse("+275760-09-14"));
        Assert.False(PlainDate.TryParse("not a date", out _));
        Assert.False(PlainDate.TryParse((string?)null, out _));
        Assert.True(PlainDate.TryParse("2024-01-01T10:00", out var result));
        Assert.Equal("2024-01-01", result.ToString());
    }

    [Fact]
    public void ParseAndFormat_SpansAndUtf8()
    {
        Assert.Equal(new PlainDate(2024, 1, 3), PlainDate.Parse("2024-01-03".AsSpan()));
        Assert.Equal(new PlainDate(2024, 1, 3), PlainDate.Parse("2024-01-03"u8));
        Assert.True(PlainDate.TryParse("2024-01-03"u8, out var date));

        Span<char> chars = stackalloc char[10];
        Assert.True(date.TryFormat(chars, out var charsWritten));
        Assert.Equal("2024-01-03", chars[..charsWritten].ToString());
        Assert.False(date.TryFormat(chars[..5], out charsWritten));
        Assert.Equal(0, charsWritten);

        Span<byte> bytes = stackalloc byte[32];
        Assert.True(date.TryFormat(bytes, out var bytesWritten));
        Assert.Equal("2024-01-03", System.Text.Encoding.UTF8.GetString(bytes[..bytesWritten]));
        Assert.False(date.TryFormat(bytes[..8], out bytesWritten));
        Assert.Equal(0, bytesWritten);

        Assert.Equal("2024-01-03", $"{date}");
        Assert.Throws<FormatException>(() => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:yyyy}", date));
    }

    [Fact]
    public void GenericParsing()
    {
        Assert.Equal(new PlainDate(2024, 1, 3), ParseGeneric<PlainDate>("2024-01-03"));
        Assert.Equal(new PlainTime(10, 30), ParseGeneric<PlainTime>("10:30"));
        Assert.Equal(Duration.Parse("PT1H"), ParseGeneric<Duration>("PT1H"));

        static T ParseGeneric<T>(string value)
            where T : ISpanParsable<T>
        {
            return T.Parse(value, provider: null);
        }
    }

    [Fact]
    public void Json_RoundTrip()
    {
        #region Temporal_Json
        var json = JsonSerializer.Serialize(new PlainDate(2024, 1, 3));
        Assert.Equal("\"2024-01-03\"", json);
        Assert.Equal(new PlainDate(2024, 1, 3), JsonSerializer.Deserialize<PlainDate>(json));
        #endregion

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PlainDate>("\"2024-13-01\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PlainDate>("20240103"));
    }

    [Fact]
    public void DateOnly_Interop()
    {
        Assert.Equal(new DateOnly(2024, 1, 3), new PlainDate(2024, 1, 3).ToDateOnly());
        Assert.Equal(new PlainDate(2024, 1, 3), PlainDate.FromDateOnly(new DateOnly(2024, 1, 3)));
        Assert.Throws<OverflowException>(() => new PlainDate(10_000, 1, 1).ToDateOnly());
    }

    [Fact]
    public void Operators()
    {
        var date = new PlainDate(2024, 1, 31);
        Assert.Equal(new PlainDate(2024, 2, 29), date + Duration.Parse("P1M"));
        Assert.Equal(new PlainDate(2023, 12, 31), date - Duration.Parse("P1M"));
        Assert.True(date == new PlainDate(2024, 1, 31));
        Assert.True(date != new PlainDate(2024, 1, 30));
    }
}
