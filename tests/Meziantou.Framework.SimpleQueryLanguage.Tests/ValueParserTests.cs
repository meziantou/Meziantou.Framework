namespace Meziantou.Framework.SimpleQueryLanguage.Tests;

public class ValueParserTests
{
    [Fact]
    public void ParseDateTimeOffset_DateOnly()
    {
        Assert.True(ValueConverter.TryParseValue<DateTimeOffset>("2022-01-01", out var result));
        Assert.Equal(new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero), result);
    }

    [Fact]
    public void ParseDateTimeOffset_DateTime()
    {
        Assert.True(ValueConverter.TryParseValue<DateTimeOffset>("2022-01-01T00:00:00", out var result));
        Assert.Equal(new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero), result);
    }

    [Fact]
    public void ParseDateTimeOffset_DateTimeAndZ()
    {
        Assert.True(ValueConverter.TryParseValue<DateTimeOffset>("2022-01-01T00:00:00Z", out var result));
        Assert.Equal(new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero), result);
    }

    [Fact]
    public void ParseDateTimeOffset_DateTimeAndOffset()
    {
        Assert.True(ValueConverter.TryParseValue<DateTimeOffset>("2022-01-01T00:00:00+0001", out var result));
        Assert.Equal(new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.FromMinutes(1)), result);
    }

    [Fact]
    public void ParseDateTime_DateOnly()
    {
        Assert.True(ValueConverter.TryParseValue<DateTime>("2022-01-01", out var result));
        Assert.Equal(new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc), result);
        Assert.Equal(DateTimeKind.Utc, result.Kind);
    }

    [Fact]
    public void ParseDateTime_DateTime()
    {
        Assert.True(ValueConverter.TryParseValue<DateTime>("2022-01-01T00:00:00", out var result));
        Assert.Equal(new DateTime(2022, 1, 1, 0, 0, 0), result);
        Assert.Equal(DateTimeKind.Utc, result.Kind);
    }

    [Fact]
    public void ParseDateTime_DateTimeAndZ()
    {
        Assert.True(ValueConverter.TryParseValue<DateTime>("2022-01-01T00:00:00Z", out var result));
        Assert.Equal(new DateTime(2022, 1, 1, 0, 0, 0), result);
        Assert.Equal(DateTimeKind.Utc, result.Kind);
    }

    [Fact]
    public void ParseDateTime_DateTimeAndOffset()
    {
        Assert.True(ValueConverter.TryParseValue<DateTime>("2022-01-01T00:00:00", out var result));
        Assert.Equal(new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc), result);
        Assert.Equal(DateTimeKind.Utc, result.Kind);
    }

    // Each token is one of 8, so that a text is a number of 3 bits per token
    [Theory]
    [InlineData("3|2019|Jan|.|-| |:|AM", 100)]
    [InlineData("3|2019|年|月|日| |:|時", 10)]
    [InlineData("3|2019|Jan|Fri|-| |:|AM", 100)]
    public void ParseDateTime_EveryShortText_DoesNotCompleteTheDate(string tokenList, int minParsedCount)
    {
        // Neither the first day of a month nor the year of the clock is in a token, so .NET completed a date that has one of them
        const int Length = 6;
        var tokens = tokenList.Split('|');
        var count = 1 << (3 * Length);
        var parsedCount = 0;
        var completedDates = new List<string>();
        var differences = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var text = string.Concat(Enumerable.Range(0, Length).Select(position => tokens[(i >> (3 * position)) & 7]));

            // Two numbers in a row are another number
            if (text.Contains("33", StringComparison.Ordinal) || text.Contains("32019", StringComparison.Ordinal) || text.Contains("20193", StringComparison.Ordinal) || text.Contains("20192019", StringComparison.Ordinal))
                continue;

            var isParsed = ValueConverter.TryParseValue<DateTime>(text, out var dateTime);
            if (isParsed != ValueConverter.TryParseValue<DateTimeOffset>(text, out _))
            {
                differences.Add(text);
            }

            if (!isParsed)
                continue;

            // The offset can move the date to the previous or to the next day
            parsedCount++;
            if (!Enumerable.Range(-1, 3).Any(days => dateTime.AddDays(days) is { Day: 3, Year: 3 or 2003 or 2019 }))
            {
                completedDates.Add(text);
            }
        }

        Assert.Empty(completedDates);
        Assert.Empty(differences);
        Assert.True(parsedCount >= minParsedCount, $"{parsedCount} texts are dates");
    }

    // .NET completes the missing parts of a date, with the system clock for the year or the whole date
    [Theory]
    [InlineData("2026-03-18", true)]
    [InlineData("2026-3-8", true)]
    [InlineData("2026/03/18", true)]
    [InlineData("03/18/2026", true)]
    [InlineData("3.18.2026", true)]
    [InlineData("3-18-2026", true)]
    [InlineData("03/18/26", true)]
    [InlineData("18 Mar 2026", true)]
    [InlineData("Wed, 18 Mar 2026", true)]
    [InlineData("03/18/2026 10:30 AM", true)]
    [InlineData("2026-03-18T10:30Z", true)]
    [InlineData("2026-03-18T10:30:15.123", true)]
    [InlineData("3/18/2026 9 30 AM", true)]
    [InlineData("3.18.2026-0800", true)]
    [InlineData("18 Mar 26", true)]
    [InlineData("March 18, 2026", true)]
    [InlineData("Wed, 18 Mar 2026 10:30:00 GMT", true)]
    [InlineData("2026-03-18T10:30", true)]
    [InlineData("2026-03-18T10:30:15.123Z", true)]
    [InlineData("2026-03-18T10:30-08:00", true)]
    [InlineData("2026-03-18 +02:00", true)]
    [InlineData("3/18/2026 10 AM", true)]
    [InlineData("10:00 3/18/2026", true)]
    [InlineData("10 AM 3/18/2026", true)]
    [InlineData("2026-01", false)]
    [InlineData("01/2026", false)]
    [InlineData("03/2026", false)]
    [InlineData("3 9AM3-1", false)]
    [InlineData("5 6PM 2026-3", false)]
    [InlineData("9PM 3 18 5AM", false)]
    [InlineData("3.18.-1026", false)]
    [InlineData("3.18. -0800", false)]
    [InlineData("Mar 18, -0800", false)]
    [InlineData("-1Dec2", false)]
    [InlineData("-0.4Jan", false)]
    [InlineData("10:Z30 Jan 5", false)]
    [InlineData("1PM 2PM 3/18", false)]
    [InlineData("10:30 PM 3/18/2026", true)]
    [InlineData("10:30, 2026-03-18", true)]
    [InlineData("10:30,2026-03-18", true)]
    [InlineData("10:30 AM, 3/18/2026", true)]
    [InlineData("10:30:15, 3/18/2026", true)]
    [InlineData("10:30:15.123, 3/18/2026", true)]
    [InlineData("10:30Z, 18 Mar 2026", true)]
    [InlineData("10:30 Wed, 18 Mar 2026", true)]
    [InlineData("10:30, 3/18", false)]
    [InlineData("10:30:15.5 3/18", false)]
    [InlineData("10:30:15.5, 3/18", false)]
    [InlineData("2026-03-18 AM 10:30", true)]
    [InlineData("2026-03-18 PM 10:30:15", true)]
    [InlineData("3/18/2026 AM 10:30", true)]
    [InlineData("3/18 AM 10:30", false)]
    [InlineData("2026-03 AM 10:30", false)]
    [InlineData("AM3 5 2026AM", false)]
    [InlineData("2026年3月18日", true)]
    [InlineData("2026年3月18日 10時30分", true)]
    [InlineData("2026年3月18日10时30分15秒", true)]
    [InlineData("2026년 3월 18일 AM 10:30", true)]
    [InlineData("3/18/2026 10時30分", true)]
    [InlineData("2026年3月18", true)]
    [InlineData("2026年3月18 10:30", false)]
    [InlineData("2026年3月", false)]
    [InlineData("2026年3 18", false)]
    [InlineData("3月18日", false)]
    [InlineData("3月18日 10時30分", false)]
    [InlineData("3月18日 10时30分", false)]
    [InlineData("10時30分 3月18日", false)]
    [InlineData("3月18 10", false)]
    [InlineData("10時30分 2026年3月18日", true)]
    [InlineData("1时 2 3-8", false)]
    [InlineData("10時 30 3/18", false)]
    [InlineData("2秒02 6-1", false)]
    [InlineData("8 4Mar3 9分", false)]
    [InlineData("3/18 10時", false)]
    [InlineData("Mar 18 10時", false)]
    [InlineData("Jan 2026", false)]
    [InlineData("2026-01 10:00", false)]
    [InlineData("2026-01 10:00:15.5", false)]
    [InlineData("2026-01 +08", false)]
    [InlineData("2026-01 -08:00", false)]
    [InlineData("2026-01 10:00 -0800", false)]
    [InlineData("1/2", false)]
    [InlineData("1.5", false)]
    [InlineData("Mar 18", false)]
    [InlineData("Mar 18 10:00", false)]
    [InlineData("3/18 10 AM", false)]
    [InlineData("3/18 10 : 30", false)]
    [InlineData("10:00", false)]
    [InlineData("10:30:15.123", false)]
    [InlineData("10 AM", false)]
    [InlineData("Wed 10:00", false)]
    [InlineData("18 Wed Mar 2026", true)]
    [InlineData("18 Wednesday March 2026", true)]
    [InlineData("Mar Wed 18 2026", true)]
    [InlineData("18 Mar Wed 2026", true)]
    [InlineData("18 Wed Mar 2026 10:30", true)]
    [InlineData("18 Wed Mar", false)]
    [InlineData("Wed 18", false)]
    [InlineData("Wed Mar 2026", false)]
    [InlineData("Sun Mar 2026", false)]
    [InlineData("Mar Sun 2026", false)]
    [InlineData("2019-3 Fri -3", false)]
    [InlineData("Jan 2019 Tue-3", false)]
    public void ParseDate_RequiresYearMonthAndDay(string value, bool expected)
    {
        Assert.Equal(expected, ValueConverter.TryParseValue<DateTime>(value, out _));
        Assert.Equal(expected, ValueConverter.TryParseValue<DateTime?>(value, out _));
        Assert.Equal(expected, ValueConverter.TryParseValue<DateTimeOffset>(value, out _));

        // DateOnly rejects most of the texts that have a time
        if (!expected)
        {
            Assert.False(ValueConverter.TryParseValue<DateOnly>(value, out _));
        }
    }

    [Fact]
    public void ParseTimeSpan()
    {
        Assert.True(ValueConverter.TryParseValue<TimeSpan>("12:34:56", out var result));
        Assert.Equal(new TimeSpan(12, 34, 56), result);
    }

    [Fact]
    public void ParseString_ReturnsTheValue()
    {
        var value = "text";

        Assert.True(ValueConverter.TryParseValue<string>(value, out var result));
        Assert.Same(value, result);
    }

    [Fact]
    public void ParseTypesWithTryParseMethod_RepeatedCalls()
    {
        // The TryParse methods are looked up once per type, so each type is parsed several times, successfully or not
        for (var i = 0; i < 3; i++)
        {
            Assert.True(ValueConverter.TryParseValue<bool>("True", out var boolean));
            Assert.True(boolean);
            Assert.False(ValueConverter.TryParseValue<bool>("yes", out _));

            Assert.True(ValueConverter.TryParseValue<char>("c", out var character));
            Assert.Equal('c', character);
            Assert.False(ValueConverter.TryParseValue<char>("cc", out _));

            Assert.True(ValueConverter.TryParseValue<Guid>("3f2504e0-4f89-11d3-9a0c-0305e82c3301", out var guid));
            Assert.Equal(new Guid("3f2504e0-4f89-11d3-9a0c-0305e82c3301"), guid);
            Assert.False(ValueConverter.TryParseValue<Guid>("not a guid", out _));

            Assert.True(ValueConverter.TryParseValue<Guid?>("3f2504e0-4f89-11d3-9a0c-0305e82c3301", out var nullableGuid));
            Assert.Equal(new Guid("3f2504e0-4f89-11d3-9a0c-0305e82c3301"), nullableGuid);

            Assert.True(ValueConverter.TryParseValue<CustomTypeWithTryParse>("test", out var custom));
            Assert.NotNull(custom);
            Assert.False(ValueConverter.TryParseValue<CustomTypeWithTryParse>("", out _));
        }
    }

    [Fact]
    public void TryParseMethod()
    {
        Assert.True(ValueConverter.TryParseValue<CustomTypeWithTryParse>("test", out var result));
        Assert.NotNull(result);
    }

    [Fact]
    public void TryParseMethod_Empty()
    {
        Assert.False(ValueConverter.TryParseValue<CustomTypeWithTryParse>("", out _));
    }

    [Fact]
    public void ParseNullableInt32()
    {
        Assert.True(ValueConverter.TryParseValue<int?>("10", out var result));
        Assert.Equal(10, result);
    }

    [Fact]
    public void ParseNullableInt32_Invalid()
    {
        Assert.False(ValueConverter.TryParseValue<int?>("not-a-number", out _));
    }

    [Fact]
    public void ParseNullableDateTimeOffset()
    {
        Assert.True(ValueConverter.TryParseValue<DateTimeOffset?>("2022-01-01", out var result));
        Assert.Equal(new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero), result);
    }

    [Fact]
    public void ParseNullableEnum()
    {
        Assert.True(ValueConverter.TryParseValue<DayOfWeek?>("monday", out var result));
        Assert.Equal(DayOfWeek.Monday, result);
    }

    [Fact]
    public void ParseNullableCustomTypeWithTryParse()
    {
        Assert.True(ValueConverter.TryParseValue<CustomStructWithTryParse?>("test", out var result));
        Assert.NotNull(result);
    }

    private readonly struct CustomStructWithTryParse
    {
        public static bool TryParse(string value, out CustomStructWithTryParse result)
        {
            result = default;
            return !string.IsNullOrEmpty(value);
        }
    }

    private sealed class CustomTypeWithTryParse
    {
        public static bool TryParse(string value, out CustomTypeWithTryParse? result)
        {
            if (string.IsNullOrEmpty(value))
            {
                result = null;
                return false;
            }

            result = new CustomTypeWithTryParse();
            return true;
        }
    }
}
