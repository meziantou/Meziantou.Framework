using System;
using System.Collections.Generic;
using System.Globalization;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Nodes;
using Meziantou.Xunit;

using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Tests;

public class TomlDateTimeTest
{
    [Theory]
    [InlineData("0001-01-01T00:00:00+00:00", -12, false)]
    [InlineData("0001-01-01T00:00:00+00:00", 14, true)]
    [InlineData("9999-12-31T23:59:59+00:00", 14, false)]
    [InlineData("9999-12-31T23:59:59+00:00", -12, true)]
    [InlineData("0001-01-01T03:00:00+01:00", -5, false)]
    [InlineData("0001-01-01T08:00:00+01:00", -5, true)]
    public void OffsetDateTime_LocalTimeOutOfRange_IsDetected(string value, int offsetHours, bool expected)
    {
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(offsetHours), "test", "test");

        Assert.Equal(expected, TomlFormatHelper.IsLocalDateTimeInRange(DateTimeOffset.Parse(value, CultureInfo.InvariantCulture), timeZone));
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00+00:00")]
    [InlineData("9999-12-31T23:59:59+00:00")]
    public void OffsetDateTime_ReadAsLocalDateTime_IsNotClamped(string value)
    {
        // A numeric offset is read as a local DateTime, which cannot hold every instant in every time zone
        var instant = DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
        var toml = "v = " + value;
        if (TomlFormatHelper.IsLocalDateTimeInRange(instant, TimeZoneInfo.Local))
        {
            Assert.Equal(instant.UtcDateTime, TomlSerializer.Deserialize<Dictionary<string, DateTime>>(toml)!["v"].ToUniversalTime());
        }
        else
        {
            Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<Dictionary<string, DateTime>>(toml));
        }
    }

    // The machines of the CI use UTC, where every local value is in range
    [Theory]
    [InlineData(false, 14, true)]
    [InlineData(false, -12, false)]
    [InlineData(true, -12, true)]
    [InlineData(true, 14, false)]
    public void LocalDateTime_OutOfRangeInUtc_IsDetectedInEveryTimeZone(bool maxValue, int offsetHours, bool throws)
    {
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(offsetHours), "test", "test");
        var value = DateTime.SpecifyKind(maxValue ? DateTime.MaxValue : DateTime.MinValue, DateTimeKind.Local);

        if (throws)
        {
            Assert.Throws<TomlException>(() => TomlFormatHelper.ToTomlDateTime(value, TomlPropertyDisplayKind.Default, timeZone));
        }
        else
        {
            var dateTime = TomlFormatHelper.ToTomlDateTime(value, TomlPropertyDisplayKind.Default, timeZone);
            Assert.Equal(TomlDateTimeKind.OffsetDateTimeByNumber, dateTime.Kind);
            Assert.Equal(new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), TimeSpan.FromHours(offsetHours)), dateTime.DateTime);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TomlValue_GetDateTime_OutOfRange_IsAFailedConversion(bool maxValue)
    {
        var instant = maxValue ? DateTimeOffset.MaxValue : DateTimeOffset.MinValue;
        var offsetValue = Nodes.TomlValue.Create(new TomlDateTime(instant, 7, TomlDateTimeKind.OffsetDateTimeByNumber));
        if (TomlFormatHelper.IsLocalDateTimeInRange(instant, TimeZoneInfo.Local))
        {
            Assert.True(offsetValue.TryGetValue<DateTime>(out var value));
            Assert.Equal(instant.UtcDateTime, value.ToUniversalTime());
        }
        else
        {
            Assert.False(offsetValue.TryGetValue<DateTime>(out _));
            Assert.Throws<InvalidOperationException>(() => offsetValue.GetValue<DateTime>());
        }

        var local = DateTime.SpecifyKind(maxValue ? DateTime.MaxValue : DateTime.MinValue, DateTimeKind.Local);
        var localValue = Nodes.TomlValue.Create(local);
        var utcValue = Nodes.TomlValue.Create(DateTime.SpecifyKind(local, DateTimeKind.Utc));
        var representable = TomlFormatHelper.TryToTomlDateTime(local, TimeZoneInfo.Local, out _);
        Assert.Equal(representable, localValue.TryGetValue<TomlDateTime>(out _));
        Assert.True(localValue.Equals(Nodes.TomlValue.Create(local)));
        Assert.Equal(localValue.GetHashCode(), Nodes.TomlValue.Create(local).GetHashCode());
        Assert.Equal(localValue.Equals(utcValue), utcValue.Equals(localValue));
    }

    [Theory]
    [InlineData(false, 14, false)]
    [InlineData(false, -12, true)]
    [InlineData(true, -12, false)]
    [InlineData(true, 14, true)]
    public void LocalDateTime_TryToTomlDateTime_InEveryTimeZone(bool maxValue, int offsetHours, bool expected)
    {
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(offsetHours), "test", "test");
        var value = DateTime.SpecifyKind(maxValue ? DateTime.MaxValue : DateTime.MinValue, DateTimeKind.Local);

        Assert.Equal(expected, TomlFormatHelper.TryToTomlDateTime(value, timeZone, out _));
    }

    [Fact]
    public void LocalDateTime_OutOfRangeInUtc_ThrowsTomlException()
    {
        foreach (var value in new[] { DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Local), DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Local) })
        {
            var utcTicks = value.Ticks - TimeZoneInfo.Local.GetUtcOffset(value).Ticks;
            if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
            {
                Assert.Throws<TomlException>(() => TomlFormatHelper.ToString(value, TomlPropertyDisplayKind.Default));
                Assert.Throws<TomlException>(() => (TomlDateTime)value);
                Assert.Throws<TomlException>(() => TomlSerializer.Serialize(new Dictionary<string, DateTime> { ["value"] = value }));
            }
            else
            {
                Assert.Equal(value, TomlSerializer.Deserialize<Dictionary<string, DateTime>>(TomlSerializer.Serialize(new Dictionary<string, DateTime> { ["value"] = value }))!["value"].ToLocalTime());
            }
        }
    }

    [Fact]
    public void TestIConvertibleToString_NoCulture()
    {
        AssertConvertsToIsoDate(cultureInfo: null);
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData("IV")]
    [InlineData("fr-FR")]
    [InlineData("es-ES")]
    public void TestIConvertibleToString(string cultureName)
    {
        AssertConvertsToIsoDate(CultureInfo.GetCultureInfo(cultureName));
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData("fi-FI")]
    [InlineData("da-DK")]
    public void TestIConvertibleToString_TimeUsesColons(string cultureName)
    {
        var value = new TomlDateTime(new DateTimeOffset(2022, 1, 27, 7, 32, 5, TimeSpan.FromHours(-7)), 0, TomlDateTimeKind.OffsetDateTimeByNumber);

        Assert.Equal("2022-01-27T07:32:05-07:00", Convert.ToString(value, CultureInfo.GetCultureInfo(cultureName)));
    }

    [Theory]
    [InlineData("value = 2024-01-02T03:04:05Z\n")]
    [InlineData("value = 2024-01-02T03:04:05+14:00\n")]
    [InlineData("value = 2024-01-02T03:04:05\n")]
    [InlineData("value = 2024-01-02\n")]
    public void TestIConvertibleToDateTime_MatchesTheDeserializer(string toml)
    {
        var tomlDateTime = (TomlDateTime)TomlSerializer.Deserialize<Nodes.TomlTable>(toml)!["value"]!;
        var expected = TomlSerializer.Deserialize<Dictionary<string, DateTime>>(toml)!["value"];

        var converted = Convert.ToDateTime(tomlDateTime, CultureInfo.InvariantCulture);

        Assert.Equal(expected, converted);
        Assert.Equal(expected.Kind, converted.Kind);
        Assert.Equal(expected, Convert.ChangeType(tomlDateTime, typeof(DateTime), CultureInfo.InvariantCulture));
    }

    private static void AssertConvertsToIsoDate(CultureInfo? cultureInfo)
    {
        var dateTime = new TomlDateTime(new DateTimeOffset(new DateTime(2022, 1, 27)), 0, TomlDateTimeKind.LocalDate);

        var converted = Convert.ToString(dateTime, cultureInfo);

        Assert.Equal("2022-01-27", converted);
    }

    [Fact]
    public void Serialize_DateTimeMembers_KeepFractionalSeconds()
    {
        var model = new DateTimeModel
        {
            Utc = new DateTime(2024, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc),
            Unspecified = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Unspecified).AddTicks(1234567),
            Offset = new DateTimeOffset(2024, 1, 2, 3, 4, 5, 500, TimeSpan.FromHours(14)),
            Time = new TimeOnly(3, 4, 5, 250),
        };

        var toml = TomlSerializer.Serialize(model);

        Assert.Equal(
            """
            Utc = 2024-01-02T03:04:05.678Z
            Unspecified = 2024-01-02T03:04:05.1234567
            Offset = 2024-01-02T03:04:05.5+14:00
            Time = 03:04:05.25

            """.ReplaceLineEndings("\n"),
            toml);

        var roundtrip = TomlSerializer.Deserialize<DateTimeModel>(toml)!;
        Assert.Equal(model.Utc, roundtrip.Utc);
        Assert.Equal(model.Unspecified, roundtrip.Unspecified);
        Assert.Equal(model.Offset, roundtrip.Offset);
        Assert.Equal(model.Offset.Offset, roundtrip.Offset.Offset);
        Assert.Equal(model.Time, roundtrip.Time);
    }

    [Fact]
    public void DateTime_EveryKind_Roundtrips()
    {
        var values = new Dictionary<string, DateTime>
        {
            ["utc"] = new DateTime(2024, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc),
            ["local"] = new DateTime(2024, 1, 2, 3, 4, 5, 678, DateTimeKind.Local),
            ["unspecified"] = new DateTime(2024, 1, 2, 3, 4, 5, 678, DateTimeKind.Unspecified),
        };

        var roundtrip = TomlSerializer.Deserialize<Dictionary<string, DateTime>>(TomlSerializer.Serialize(values))!;

        foreach (var (key, value) in values)
        {
            Assert.Equal(value, roundtrip[key]);
            Assert.Equal(value.Kind, roundtrip[key].Kind);
        }
    }

    [Fact]
    public void Deserialize_DateTimeWithNumericOffset_IsLocal()
    {
        var value = TomlSerializer.Deserialize<Dictionary<string, DateTime>>("value = 2024-01-02T03:04:05+14:00\n")!["value"];

        Assert.Equal(DateTimeKind.Local, value.Kind);
        Assert.Equal(new DateTime(2024, 1, 1, 13, 4, 5, DateTimeKind.Utc), value.ToUniversalTime());
    }

    [Fact]
    public void Serialize_TomlTableDateValues_DoNotDependOnTheMachineTimeZone()
    {
        var table = new Nodes.TomlTable
        {
            ["utc"] = new DateTime(2024, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc),
            ["unspecified"] = DateTime.MinValue,
            ["offset"] = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(14)),
            ["date"] = DateOnly.MinValue,
            ["time"] = new TimeOnly(3, 4, 5, 678),
            ["nanoseconds"] = new TomlDateTime(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234567), 9, TomlDateTimeKind.OffsetDateTimeByZ),
        };

        var toml = TomlSerializer.Serialize(table);

        Assert.Equal(
            """
            utc = 2024-01-02T03:04:05.678Z
            unspecified = 0001-01-01T00:00:00
            offset = 2024-01-02T03:04:05+14:00
            date = 0001-01-01
            time = 03:04:05.678
            nanoseconds = 2024-01-02T03:04:05.1234567Z

            """.ReplaceLineEndings("\n"),
            toml);
    }

    [Fact]
    public void ImplicitConversion_FromDateTime_MatchesTheSerializer()
    {
        TomlDateTime utc = new DateTime(2024, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc);
        TomlDateTime unspecified = new DateTime(2024, 1, 2, 3, 4, 5, 678, DateTimeKind.Unspecified);
        TomlDateTime minValue = DateTime.MinValue;
        TomlDateTime maxValue = DateTime.MaxValue;

        Assert.Equal("2024-01-02T03:04:05.678Z", utc.ToString());
        Assert.Equal(TomlDateTimeKind.OffsetDateTimeByZ, utc.Kind);
        Assert.Equal("2024-01-02T03:04:05.678", unspecified.ToString());
        Assert.Equal(TomlDateTimeKind.LocalDateTime, unspecified.Kind);
        Assert.Equal(TimeSpan.Zero, unspecified.DateTime.Offset);
        Assert.Equal("0001-01-01T00:00:00", minValue.ToString());
        Assert.Equal("9999-12-31T23:59:59.9999999", maxValue.ToString());
        Assert.Equal(new TomlDateTime(DateTime.MinValue), minValue);
    }

    [Fact]
    public void Constructor_FromDateTime_KeepsFractionalSeconds()
    {
        var value = new TomlDateTime(new DateTime(2024, 1, 2, 3, 4, 5, 500, DateTimeKind.Utc));

        Assert.Equal(TomlDateTimeKind.LocalDateTime, value.Kind);
        Assert.Equal(1, value.SecondPrecision);
        Assert.Equal("2024-01-02T03:04:05.5", value.ToString());
    }

    [Theory]
    [InlineData("07:32:00.5", "07:32:00.50")]
    [InlineData("1979-05-27T07:32:00.1Z", "1979-05-27T07:32:00.100Z")]
    [InlineData("1979-05-27T07:32:00", "1979-05-27T07:32:00.000")]
    public void Equals_IgnoresTheNumberOfFractionalDigits(string left, string right)
    {
        var leftValue = (TomlDateTime)TomlSerializer.Deserialize<Nodes.TomlTable>("a = " + left)!["a"]!;
        var rightValue = (TomlDateTime)TomlSerializer.Deserialize<Nodes.TomlTable>("a = " + right)!["a"]!;

        Assert.NotEqual(leftValue.SecondPrecision, rightValue.SecondPrecision);
        Assert.Equal(leftValue, rightValue);
        Assert.Equal(leftValue.GetHashCode(), rightValue.GetHashCode());
    }

    [Fact]
    public void Equals_ComparesTheKind()
    {
        var utc = (TomlDateTime)TomlSerializer.Deserialize<Nodes.TomlTable>("a = 1979-05-27T07:32:00Z")!["a"]!;
        var zeroOffset = (TomlDateTime)TomlSerializer.Deserialize<Nodes.TomlTable>("a = 1979-05-27T07:32:00+00:00")!["a"]!;

        Assert.NotEqual(utc, zeroOffset);
    }

    [Theory]
    [InlineData(TomlDateTimeKind.LocalDateTime)]
    [InlineData(TomlDateTimeKind.LocalDate)]
    [InlineData(TomlDateTimeKind.LocalTime)]
    public void Equals_ComparesTheWallClockValueOfLocalKinds(TomlDateTimeKind kind)
    {
        var wallClock = new DateTime(2020, 1, 1, 7, 32, 0, DateTimeKind.Unspecified);
        var utc = new TomlDateTime(new DateTimeOffset(wallClock, TimeSpan.Zero), 0, kind);
        var otherOffset = new TomlDateTime(new DateTimeOffset(wallClock, TimeSpan.FromHours(10)), 0, kind);
        var sameInstant = new TomlDateTime(new DateTimeOffset(wallClock, TimeSpan.Zero).ToOffset(TimeSpan.FromHours(-10)), 0, kind);

        Assert.Equal(utc, otherOffset);
        Assert.Equal(utc.GetHashCode(), otherOffset.GetHashCode());
        Assert.NotEqual(utc.ToString(), sameInstant.ToString());
        Assert.NotEqual(utc, sameInstant);
    }

    [Fact]
    public void Equals_ComparesTheWrittenPartOfLocalDatesAndTimes()
    {
        var morning = new DateTimeOffset(2020, 1, 1, 7, 32, 0, TimeSpan.Zero);
        var evening = new DateTimeOffset(2020, 1, 1, 19, 0, 0, TimeSpan.Zero);

        Assert.Equal(new TomlDateTime(morning, 0, TomlDateTimeKind.LocalDate), new TomlDateTime(evening, 0, TomlDateTimeKind.LocalDate));
        Assert.Equal(new TomlDateTime(morning, 0, TomlDateTimeKind.LocalTime), new TomlDateTime(morning.AddDays(1), 0, TomlDateTimeKind.LocalTime));
        Assert.NotEqual(new TomlDateTime(morning, 0, TomlDateTimeKind.LocalDateTime), new TomlDateTime(evening, 0, TomlDateTimeKind.LocalDateTime));
    }

    // The values of a document, of its tree and of the reader are the same, whatever the form of the date
    [Theory]
    [InlineData("1979-05-27T07:32:00Z", TomlDateTimeKind.OffsetDateTimeByZ, 1979, 5, 27, 7, 32, 0, 0, 0, 0)]
    [InlineData("1979-05-27 07:32z", TomlDateTimeKind.OffsetDateTimeByZ, 1979, 5, 27, 7, 32, 0, 0, 0, 0)]
    [InlineData("1979-05-27T00:32:00.999999-07:30", TomlDateTimeKind.OffsetDateTimeByNumber, 1979, 5, 27, 0, 32, 0, 9999990, 6, -450)]
    [InlineData("1979-05-27t00:32+14:00", TomlDateTimeKind.OffsetDateTimeByNumber, 1979, 5, 27, 0, 32, 0, 0, 0, 840)]
    [InlineData("1979-05-27T00:32:01.1234567891-00:00", TomlDateTimeKind.OffsetDateTimeByNumber, 1979, 5, 27, 0, 32, 1, 1234567, 7, 0)]
    [InlineData("1979-05-27T07:32:00.5", TomlDateTimeKind.LocalDateTime, 1979, 5, 27, 7, 32, 0, 5000000, 1, null)]
    [InlineData("9999-12-31 23:59:59.99999999", TomlDateTimeKind.LocalDateTime, 9999, 12, 31, 23, 59, 59, 9999999, 7, null)]
    [InlineData("2024-02-29", TomlDateTimeKind.LocalDate, 2024, 2, 29, 0, 0, 0, 0, 0, null)]
    [InlineData("07:32", TomlDateTimeKind.LocalTime, 1, 1, 1, 7, 32, 0, 0, 0, null)]
    [InlineData("23:59:59.0010", TomlDateTimeKind.LocalTime, 1, 1, 1, 23, 59, 59, 10000, 4, null)]
    [InlineData("0001-01-01T00:00:00Z", TomlDateTimeKind.OffsetDateTimeByZ, 1, 1, 1, 0, 0, 0, 0, 0, 0)]
    [InlineData("0001-01-01T14:00:00+14:00", TomlDateTimeKind.OffsetDateTimeByNumber, 1, 1, 1, 14, 0, 0, 0, 0, 840)]
    [InlineData("9999-12-31t23:59:59.9999999z", TomlDateTimeKind.OffsetDateTimeByZ, 9999, 12, 31, 23, 59, 59, 9999999, 7, 0)]
    [InlineData("2000-02-29 00:00:00-13:59", TomlDateTimeKind.OffsetDateTimeByNumber, 2000, 2, 29, 0, 0, 0, 0, 0, -839)]
    [InlineData("2023-04-30T23:59:59", TomlDateTimeKind.LocalDateTime, 2023, 4, 30, 23, 59, 59, 0, 0, null)]
    public void Parse_EveryForm(string text, TomlDateTimeKind kind, int year, int month, int day, int hour, int minute, int second, int ticks, int precision, int? offsetMinutes)
    {
        var toml = "a = " + text + "\n";
        using var document = TomlDocument.Parse(toml);
        var reader = new Utf8TomlReader(System.Text.Encoding.UTF8.GetBytes(toml));
        reader.Read();
        reader.Read();
        foreach (var value in new[] { document.RootElement.GetProperty("a").GetTomlDateTime(), Nodes.TomlTable.Parse(toml)["a"]!.GetValue<TomlDateTime>(), TomlSerializer.Deserialize<Dictionary<string, TomlDateTime>>(toml)!["a"], reader.GetTomlDateTime() })
        {
            Assert.Equal(kind, value.Kind);
            Assert.Equal(precision, value.SecondPrecision);
            Assert.Equal(new DateTime(year, month, day, hour, minute, second).AddTicks(ticks), value.DateTime.DateTime);
            if (offsetMinutes is not null)
            {
                Assert.Equal(TimeSpan.FromMinutes(offsetMinutes.Value), value.DateTime.Offset);
            }
        }
    }

    [Theory]
    [InlineData("0000-01-01")]
    [InlineData("0000-01-01T00:00:00")]
    [InlineData("1979-00-27")]
    [InlineData("1979-13-27T07:32:00")]
    [InlineData("1979-05-00")]
    [InlineData("1979-04-31T07:32:00Z")]
    [InlineData("2023-02-29")]
    [InlineData("1900-02-29 07:32:00")]
    [InlineData("1979-05-2")]
    [InlineData("1979-05/27")]
    [InlineData("1979-0:-27")]
    [InlineData("1979-05-27T")]
    [InlineData("1979-05-27T7:32:00")]
    [InlineData("1979-05-27T24:00:00")]
    [InlineData("1979-05-27T07:60:00")]
    [InlineData("1979-05-27T07:32:60")]
    [InlineData("1979-05-27T07-32-00")]
    [InlineData("1979-05-27T07:32:00.")]
    [InlineData("1979-05-27T07:32:00.Z")]
    [InlineData("1979-05-27T07:32:00Z1")]
    [InlineData("1979-05-27T07:32:00+7:00")]
    [InlineData("1979-05-27T07:32:00+07-00")]
    [InlineData("1979-05-27T07:32:00+07:60")]
    [InlineData("1979-05-27T07:32:00+14:01")]
    [InlineData("0001-01-01T00:00:00+00:01")]
    [InlineData("9999-12-31T23:59:59-00:01")]
    [InlineData("1979-05-27  07:32:00")]
    [InlineData("1979-05-27T07:32:00 08:00:00")]
    [InlineData("07:32:00Z")]
    [InlineData("07:32:00+01:00")]
    [InlineData("24:00:00")]
    public void Parse_InvalidDates_Throws(string text)
    {
        foreach (var toml in new[] { $"a = {text}\n", $"a = [{text}]", $"a = {{ b = {text} }}" })
        {
            Assert.Throws<TomlException>(() => TomlDocument.Parse(toml).Dispose());
        }
    }

    [Fact]
    public void Deserialize_LocalTime_HasTheFirstDate()
    {
        var value = (TomlDateTime)TomlSerializer.Deserialize<Nodes.TomlTable>("a = 07:32:00.5")!["a"]!;

        Assert.Equal(new DateTimeOffset(1, 1, 1, 7, 32, 0, 500, TimeSpan.Zero), value.DateTime);
        Assert.Equal(Helpers.TomlFormatHelper.ToTomlDateTime(new TimeOnly(7, 32, 0, 500)), value);
    }

    private sealed class DateTimeModel
    {
        public DateTime Utc { get; set; }

        public DateTime Unspecified { get; set; }

        public DateTimeOffset Offset { get; set; }

        public TimeOnly Time { get; set; }
    }
}
