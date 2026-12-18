namespace Meziantou.Framework.Temporal.Tests;

/// <summary>Compares the results of the package with the Temporal objects of Meziantou.Framework.JavaScriptEngine.</summary>
public sealed class DifferentialTests
{
    private static readonly string[] Dates = ["2024-01-31", "2024-02-29", "2023-03-31", "1970-01-01", "-000001-12-31", "2026-11-01", "+275760-09-13", "-271821-04-19", "2024-03-10[u-ca=hebrew]", "2024-02-29[u-ca=japanese]", "2023-06-15[u-ca=chinese]", "2024-05-01[u-ca=islamic-umalqura]", "2024-08-20[u-ca=persian]", "2024-12-31[u-ca=ethiopic]"];

    private static readonly string[] DateTimes = ["2024-01-31T12:30:45.123456789", "1999-12-31T23:59:59.999999999", "2020-02-29T00:00", "2026-03-29T02:30", "+275760-09-13T00:00", "2024-03-10T08:00[u-ca=hebrew]"];

    private static readonly string[] Durations = ["P1M", "P1Y", "-P1M", "P1Y2M3W4DT5H6M7.008009010S", "PT36H", "-P2DT12H", "P11M", "PT0S", "P400Y", "PT1.5H", "-PT0.000000001S", "P1W", "P13M", "PT24H"];

    private static readonly string[] ZonedDateTimes = ["2024-03-09T02:30:00-05:00[America/New_York]", "2024-11-03T01:30:00-04:00[America/New_York]", "2024-11-03T01:30:00-05:00[America/New_York]", "2024-10-27T02:30:00+02:00[Europe/Paris]", "2024-01-15T12:00:00+05:30[Asia/Kolkata]", "2024-04-07T01:45:00+11:00[Australia/Lord_Howe]", "2024-06-01T00:00:00+00:00[UTC]", "2024-06-01T00:00:00+05:45[+05:45]", "2024-03-10T08:00:00-04:00[America/New_York][u-ca=hebrew]"];

    private static readonly string[] Units = ["year", "month", "week", "day", "hour", "minute", "second", "millisecond", "microsecond", "nanosecond"];

    private static readonly string[] RoundingModes = ["ceil", "floor", "expand", "trunc", "halfCeil", "halfFloor", "halfExpand", "halfTrunc", "halfEven"];

    private static string Js(string value) => "'" + value + "'";

    private static TemporalUnit Unit(string unit) => Enum.Parse<TemporalUnit>(unit, ignoreCase: true);

    private static TemporalRoundingMode Mode(string mode) => Enum.Parse<TemporalRoundingMode>(mode, ignoreCase: true);

    [Fact]
    public void PlainDate_FieldsAndArithmetic()
    {
        var oracle = new TemporalOracle();
        foreach (var date in Dates)
        {
            oracle.Add($"(d => [d.era, d.eraYear, d.year, d.month, d.monthCode, d.day, d.dayOfWeek, d.dayOfYear, d.weekOfYear, d.yearOfWeek, d.daysInWeek, d.daysInMonth, d.daysInYear, d.monthsInYear, d.inLeapYear].join('|'))(Temporal.PlainDate.from({Js(date)}))", () =>
            {
                var d = PlainDate.Parse(date);
                return string.Join('|', d.Era, d.EraYear, d.Year, d.Month, d.MonthCode, d.Day, d.DayOfWeek, d.DayOfYear, d.WeekOfYear, d.YearOfWeek, d.DaysInWeek, d.DaysInMonth, d.DaysInYear, d.MonthsInYear, d.InLeapYear ? "true" : "false");
            });

            oracle.Add($"Temporal.PlainDate.from({Js(date)}).toString()", () => PlainDate.Parse(date).ToString());
            oracle.Add($"Temporal.PlainDate.from({Js(date)}).toPlainYearMonth().toString()", () => PlainDate.Parse(date).ToPlainYearMonth().ToString());
            oracle.Add($"Temporal.PlainDate.from({Js(date)}).toPlainMonthDay().toString()", () => PlainDate.Parse(date).ToPlainMonthDay().ToString());
            oracle.Add($"Temporal.PlainDate.from({Js(date)}).with({{ day: 1 }}).toString()", () => PlainDate.Parse(date).With(day: 1).ToString());
            oracle.Add($"Temporal.PlainDate.from({Js(date)}).with({{ monthCode: 'M05L' }}, {{ overflow: 'constrain' }}).toString()", () => PlainDate.Parse(date).With(monthCode: "M05L").ToString());
            oracle.Add($"Temporal.PlainDate.from({Js(date)}).toZonedDateTime('America/New_York').toString()", () => PlainDate.Parse(date).ToZonedDateTime(TemporalTimeZone.FromId("America/New_York")).ToString());
            foreach (var duration in Durations)
            {
                oracle.Add($"Temporal.PlainDate.from({Js(date)}).add({Js(duration)}).toString()", () => PlainDate.Parse(date).Add(Duration.Parse(duration)).ToString());
                oracle.Add($"Temporal.PlainDate.from({Js(date)}).subtract({Js(duration)}, {{ overflow: 'reject' }}).toString()", () => PlainDate.Parse(date).Subtract(Duration.Parse(duration), TemporalOverflow.Reject).ToString());
            }

            foreach (var other in Dates)
            {
                foreach (var unit in Units.AsSpan(0, 4))
                {
                    oracle.Add($"Temporal.PlainDate.from({Js(date)}).until({Js(other)}, {{ largestUnit: '{unit}' }}).toString()", () => PlainDate.Parse(date).Until(PlainDate.Parse(other), new TemporalDifferenceOptions { LargestUnit = Unit(unit) }).ToString());
                }

                oracle.Add($"Temporal.PlainDate.from({Js(date)}).since({Js(other)}, {{ smallestUnit: 'month', roundingMode: 'halfExpand' }}).toString()", () => PlainDate.Parse(date).Since(PlainDate.Parse(other), new TemporalDifferenceOptions { SmallestUnit = TemporalUnit.Month, RoundingMode = TemporalRoundingMode.HalfExpand }).ToString());
                oracle.Add($"Temporal.PlainDate.compare({Js(date)}, {Js(other)})", () => PlainDate.Compare(PlainDate.Parse(date), PlainDate.Parse(other)));
                oracle.Add($"Temporal.PlainDate.from({Js(date)}).equals({Js(other)})", () => PlainDate.Parse(date).Equals(PlainDate.Parse(other)) ? "true" : "false");
            }
        }

        oracle.AssertAll();
    }

    [Fact]
    public void PlainDateTime_RoundAndDifference()
    {
        var oracle = new TemporalOracle();
        foreach (var dateTime in DateTimes)
        {
            oracle.Add($"Temporal.PlainDateTime.from({Js(dateTime)}).toString()", () => PlainDateTime.Parse(dateTime).ToString());
            foreach (var unit in Units.AsSpan(3))
            {
                foreach (var mode in RoundingModes)
                {
                    oracle.Add($"Temporal.PlainDateTime.from({Js(dateTime)}).round({{ smallestUnit: '{unit}', roundingMode: '{mode}' }}).toString()", () => PlainDateTime.Parse(dateTime).Round(new TemporalRoundingOptions { SmallestUnit = Unit(unit), RoundingMode = Mode(mode) }).ToString());
                }

                oracle.Add($"Temporal.PlainDateTime.from({Js(dateTime)}).round({{ smallestUnit: '{unit}', roundingIncrement: 3 }}).toString()", () => PlainDateTime.Parse(dateTime).Round(new TemporalRoundingOptions { SmallestUnit = Unit(unit), RoundingIncrement = 3 }).ToString());
            }

            foreach (var digits in new[] { 0, 3, 9 })
            {
                oracle.Add($"Temporal.PlainDateTime.from({Js(dateTime)}).toString({{ fractionalSecondDigits: {digits}, roundingMode: 'halfExpand' }})", () => PlainDateTime.Parse(dateTime).ToString(new TemporalFormatOptions { FractionalSecondDigits = digits, RoundingMode = TemporalRoundingMode.HalfExpand }));
            }

            oracle.Add($"Temporal.PlainDateTime.from({Js(dateTime)}).toString({{ smallestUnit: 'minute', calendarName: 'always' }})", () => PlainDateTime.Parse(dateTime).ToString(new TemporalFormatOptions { SmallestUnit = TemporalUnit.Minute, CalendarName = CalendarNameDisplay.Always }));
            foreach (var duration in Durations)
            {
                oracle.Add($"Temporal.PlainDateTime.from({Js(dateTime)}).add({Js(duration)}).toString()", () => PlainDateTime.Parse(dateTime).Add(Duration.Parse(duration)).ToString());
            }

            foreach (var other in DateTimes)
            {
                // JavaScript stores the fields of a duration as numbers: a number of microseconds or nanoseconds larger than 2^53
                // loses precision there, whereas the package keeps it exact (DurationTests.Until_LargeNanoseconds_IsExact)
                foreach (var unit in Units.AsSpan(0, 8))
                {
                    oracle.Add($"Temporal.PlainDateTime.from({Js(dateTime)}).until({Js(other)}, {{ largestUnit: '{unit}' }}).toString()", () => PlainDateTime.Parse(dateTime).Until(PlainDateTime.Parse(other), new TemporalDifferenceOptions { LargestUnit = Unit(unit) }).ToString());
                }

                oracle.Add($"Temporal.PlainDateTime.from({Js(dateTime)}).since({Js(other)}, {{ smallestUnit: 'hour', roundingIncrement: 6, roundingMode: 'ceil' }}).toString()", () => PlainDateTime.Parse(dateTime).Since(PlainDateTime.Parse(other), new TemporalDifferenceOptions { SmallestUnit = TemporalUnit.Hour, RoundingIncrement = 6, RoundingMode = TemporalRoundingMode.Ceil }).ToString());
            }
        }

        oracle.AssertAll();
    }

    [Fact]
    public void ZonedDateTime_TimeZones()
    {
        var oracle = new TemporalOracle();
        foreach (var zoned in ZonedDateTimes)
        {
            oracle.Add($"Temporal.ZonedDateTime.from({Js(zoned)}).toString()", () => ZonedDateTime.Parse(zoned).ToString());
            oracle.Add($"(z => [z.offset, z.offsetNanoseconds, z.hoursInDay, z.epochMilliseconds, z.year, z.month, z.day, z.hour, z.minute].join('|'))(Temporal.ZonedDateTime.from({Js(zoned)}))", () =>
            {
                var z = ZonedDateTime.Parse(zoned);
                return string.Join('|', z.ToString(new TemporalFormatOptions { TimeZoneName = TimeZoneNameDisplay.Never, CalendarName = CalendarNameDisplay.Never })[^6..], z.OffsetNanoseconds, z.HoursInDay.ToString(System.Globalization.CultureInfo.InvariantCulture), z.EpochMilliseconds, z.Year, z.Month, z.Day, z.Hour, z.Minute);
            });
            oracle.Add($"Temporal.ZonedDateTime.from({Js(zoned)}).startOfDay().toString()", () => ZonedDateTime.Parse(zoned).StartOfDay().ToString());
            oracle.Add($"String(Temporal.ZonedDateTime.from({Js(zoned)}).getTimeZoneTransition('next'))", () => ZonedDateTime.Parse(zoned).GetTimeZoneTransition(TemporalTransitionDirection.Next)?.ToString() ?? "null");
            oracle.Add($"String(Temporal.ZonedDateTime.from({Js(zoned)}).getTimeZoneTransition('previous'))", () => ZonedDateTime.Parse(zoned).GetTimeZoneTransition(TemporalTransitionDirection.Previous)?.ToString() ?? "null");
            oracle.Add($"Temporal.ZonedDateTime.from({Js(zoned)}).round({{ smallestUnit: 'day' }}).toString()", () => ZonedDateTime.Parse(zoned).Round(TemporalUnit.Day).ToString());
            oracle.Add($"Temporal.ZonedDateTime.from({Js(zoned)}).round({{ smallestUnit: 'hour', roundingMode: 'floor' }}).toString()", () => ZonedDateTime.Parse(zoned).Round(new TemporalRoundingOptions { SmallestUnit = TemporalUnit.Hour, RoundingMode = TemporalRoundingMode.Floor }).ToString());
            oracle.Add($"Temporal.ZonedDateTime.from({Js(zoned)}).with({{ hour: 2, minute: 30 }}).toString()", () => ZonedDateTime.Parse(zoned).With(hour: 2, minute: 30).ToString());
            oracle.Add($"Temporal.ZonedDateTime.from({Js(zoned)}).with({{ hour: 1, minute: 30 }}, {{ disambiguation: 'later', offset: 'ignore' }}).toString()", () => ZonedDateTime.Parse(zoned).With(hour: 1, minute: 30, disambiguation: TemporalDisambiguation.Later, offsetOption: TemporalOffsetOption.Ignore).ToString());
            oracle.Add($"Temporal.ZonedDateTime.from({Js(zoned)}).withPlainTime('02:30').toString()", () => ZonedDateTime.Parse(zoned).WithPlainTime(PlainTime.Parse("02:30")).ToString());
            oracle.Add($"Temporal.ZonedDateTime.from({Js(zoned)}).withTimeZone('Asia/Tokyo').toString({{ fractionalSecondDigits: 3, offset: 'never', timeZoneName: 'critical' }})", () => ZonedDateTime.Parse(zoned).WithTimeZone(TemporalTimeZone.FromId("Asia/Tokyo")).ToString(new TemporalFormatOptions { FractionalSecondDigits = 3, Offset = OffsetDisplay.Never, TimeZoneName = TimeZoneNameDisplay.Critical }));
            foreach (var duration in Durations)
            {
                oracle.Add($"Temporal.ZonedDateTime.from({Js(zoned)}).add({Js(duration)}).toString()", () => ZonedDateTime.Parse(zoned).Add(Duration.Parse(duration)).ToString());
                oracle.Add($"Temporal.ZonedDateTime.from({Js(zoned)}).subtract({Js(duration)}).toString()", () => ZonedDateTime.Parse(zoned).Subtract(Duration.Parse(duration)).ToString());
            }

            foreach (var other in ZonedDateTimes)
            {
                foreach (var unit in new[] { "year", "month", "day", "hour", "second" })
                {
                    oracle.Add($"Temporal.ZonedDateTime.from({Js(zoned)}).until({Js(other)}, {{ largestUnit: '{unit}' }}).toString()", () => ZonedDateTime.Parse(zoned).Until(ZonedDateTime.Parse(other), new TemporalDifferenceOptions { LargestUnit = Unit(unit) }).ToString());
                }

                oracle.Add($"Temporal.ZonedDateTime.compare({Js(zoned)}, {Js(other)})", () => ZonedDateTime.Compare(ZonedDateTime.Parse(zoned), ZonedDateTime.Parse(other)));
            }
        }

        foreach (var text in new[] { "2024-03-10T02:30:00[America/New_York]", "2024-11-03T01:30:00[America/New_York]", "2024-11-03T01:30:00-04:00[America/New_York]", "2024-11-03T01:30:00-06:00[America/New_York]", "2024-06-01T12:00Z[Europe/Paris]" })
        {
            foreach (var disambiguation in new[] { "compatible", "earlier", "later", "reject" })
            {
                foreach (var offset in new[] { "prefer", "use", "ignore", "reject" })
                {
                    oracle.Add($"Temporal.ZonedDateTime.from({Js(text)}, {{ disambiguation: '{disambiguation}', offset: '{offset}' }}).toString()", () => ZonedDateTime.Parse(text, new TemporalParseOptions { Disambiguation = Enum.Parse<TemporalDisambiguation>(disambiguation, ignoreCase: true), Offset = Enum.Parse<TemporalOffsetOption>(offset, ignoreCase: true) }).ToString());
                }
            }

            oracle.Add($"Temporal.PlainDateTime.from({Js(text[..19])}).toZonedDateTime('America/New_York', {{ disambiguation: 'earlier' }}).toString()", () => PlainDateTime.Parse(text[..19]).ToZonedDateTime(TemporalTimeZone.FromId("America/New_York"), TemporalDisambiguation.Earlier).ToString());
        }

        oracle.AssertAll();
    }

    [Fact]
    public void Duration_RoundTotalCompare()
    {
        var oracle = new TemporalOracle();
        string[] relativeTos = ["2024-01-31", "2024-02-29T00:00[u-ca=hebrew]", "2024-03-09T12:00-05:00[America/New_York]"];
        foreach (var duration in Durations)
        {
            oracle.Add($"Temporal.Duration.from({Js(duration)}).toString()", () => Duration.Parse(duration).ToString());
            oracle.Add($"Temporal.Duration.from({Js(duration)}).negated().abs().toString()", () => Duration.Parse(duration).Negate().Abs().ToString());
            oracle.Add($"Temporal.Duration.from({Js(duration)}).toString({{ fractionalSecondDigits: 2, roundingMode: 'halfExpand' }})", () => Duration.Parse(duration).ToString(new TemporalFormatOptions { FractionalSecondDigits = 2, RoundingMode = TemporalRoundingMode.HalfExpand }));
            oracle.Add($"Temporal.Duration.from({Js(duration)}).toString({{ smallestUnit: 'second' }})", () => Duration.Parse(duration).ToString(new TemporalFormatOptions { SmallestUnit = TemporalUnit.Second }));
            foreach (var unit in Units)
            {
                oracle.Add($"Temporal.Duration.from({Js(duration)}).round({{ largestUnit: '{unit}' }}).toString()", () => Duration.Parse(duration).Round(new DurationRoundingOptions { LargestUnit = Unit(unit) }).ToString());
                oracle.Add($"Temporal.Duration.from({Js(duration)}).total({{ unit: '{unit}' }}).toExponential()", () => FormatNumber(Duration.Parse(duration).Total(Unit(unit))));
                foreach (var relativeTo in relativeTos)
                {
                    oracle.Add($"Temporal.Duration.from({Js(duration)}).round({{ smallestUnit: '{unit}', largestUnit: 'year', relativeTo: {Js(relativeTo)} }}).toString()", () => Duration.Parse(duration).Round(new DurationRoundingOptions { SmallestUnit = Unit(unit), LargestUnit = TemporalUnit.Year, RelativeTo = ParseRelativeTo(relativeTo) }).ToString());
                    oracle.Add($"Temporal.Duration.from({Js(duration)}).total({{ unit: '{unit}', relativeTo: {Js(relativeTo)} }}).toExponential()", () => FormatNumber(Duration.Parse(duration).Total(Unit(unit), ParseRelativeTo(relativeTo))));
                }
            }

            foreach (var other in Durations)
            {
                oracle.Add($"Temporal.Duration.from({Js(duration)}).add({Js(other)}).toString()", () => Duration.Parse(duration).Add(Duration.Parse(other)).ToString());
                oracle.Add($"Temporal.Duration.compare({Js(duration)}, {Js(other)})", () => Duration.Compare(Duration.Parse(duration), Duration.Parse(other)));
                oracle.Add($"Temporal.Duration.compare({Js(duration)}, {Js(other)}, {{ relativeTo: {Js(relativeTos[2])} }})", () => Duration.Compare(Duration.Parse(duration), Duration.Parse(other), ParseRelativeTo(relativeTos[2])));
            }
        }

        oracle.AssertAll();

        static DurationRelativeTo ParseRelativeTo(string value) => value.Contains('[', StringComparison.Ordinal) && !value.Contains("u-ca", StringComparison.Ordinal) ? ZonedDateTime.Parse(value) : PlainDateTime.Parse(value);
    }

    [Fact]
    public void Instant_PlainTime_YearMonth_MonthDay()
    {
        var oracle = new TemporalOracle();
        foreach (var text in new[] { "2024-01-31T12:30:45.123456789Z", "1969-12-31T23:59:59.999999999Z", "+275760-09-13T00:00Z", "-271821-04-20T00:00Z", "2024-01-31T12:30:45+05:45", "2024-01-31T12:30:45,5-00:00:01.5" })
        {
            oracle.Add($"Temporal.Instant.from({Js(text)}).toString()", () => Instant.Parse(text).ToString());
            oracle.Add($"Temporal.Instant.from({Js(text)}).epochMilliseconds", () => Instant.Parse(text).EpochMilliseconds);
            oracle.Add($"Temporal.Instant.from({Js(text)}).toString({{ timeZone: 'Asia/Kathmandu', smallestUnit: 'minute' }})", () => Instant.Parse(text).ToString(new TemporalFormatOptions { TimeZone = TemporalTimeZone.FromId("Asia/Kathmandu"), SmallestUnit = TemporalUnit.Minute }));
            oracle.Add($"Temporal.Instant.from({Js(text)}).round({{ smallestUnit: 'minute', roundingIncrement: 15 }}).toString()", () => Instant.Parse(text).Round(new TemporalRoundingOptions { SmallestUnit = TemporalUnit.Minute, RoundingIncrement = 15 }).ToString());
            oracle.Add($"Temporal.Instant.from({Js(text)}).until('2000-01-01T00:00Z', {{ largestUnit: 'hour' }}).toString()", () => Instant.Parse(text).Until(Instant.Parse("2000-01-01T00:00Z"), new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Hour }).ToString());
            oracle.Add($"Temporal.Instant.from({Js(text)}).add('PT1000H').toString()", () => Instant.Parse(text).Add(Duration.Parse("PT1000H")).ToString());
        }

        foreach (var text in new[] { "00:00", "12:30:45.123456789", "23:59:59.999999999", "T12", "1970-01-01T08:00" })
        {
            oracle.Add($"Temporal.PlainTime.from({Js(text)}).toString()", () => PlainTime.Parse(text).ToString());
            oracle.Add($"Temporal.PlainTime.from({Js(text)}).add('PT13H45M').toString()", () => PlainTime.Parse(text).Add(Duration.Parse("PT13H45M")).ToString());
            oracle.Add($"Temporal.PlainTime.from({Js(text)}).round({{ smallestUnit: 'hour', roundingIncrement: 4 }}).toString()", () => PlainTime.Parse(text).Round(new TemporalRoundingOptions { SmallestUnit = TemporalUnit.Hour, RoundingIncrement = 4 }).ToString());
            oracle.Add($"Temporal.PlainTime.from({Js(text)}).until('06:15', {{ largestUnit: 'minute' }}).toString()", () => PlainTime.Parse(text).Until(PlainTime.Parse("06:15"), new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Minute }).ToString());
        }

        foreach (var text in new[] { "2024-01", "2024-02-15[u-ca=hebrew]", "2023-03-22[u-ca=chinese]", "-271821-04", "+275760-09" })
        {
            oracle.Add($"Temporal.PlainYearMonth.from({Js(text)}).toString()", () => PlainYearMonth.Parse(text).ToString());
            oracle.Add($"Temporal.PlainYearMonth.from({Js(text)}).add('P13M').toString()", () => PlainYearMonth.Parse(text).Add(Duration.Parse("P13M")).ToString());
            oracle.Add($"Temporal.PlainYearMonth.from({Js(text)}).until('2030-06', {{ largestUnit: 'month' }}).toString()", () => PlainYearMonth.Parse(text).Until(PlainYearMonth.Parse("2030-06"), new TemporalDifferenceOptions { LargestUnit = TemporalUnit.Month }).ToString());
            oracle.Add($"Temporal.PlainYearMonth.from({Js(text)}).toPlainDate({{ day: 31 }}).toString()", () => PlainYearMonth.Parse(text).ToPlainDate(31).ToString());
            oracle.Add($"(v => [v.year, v.month, v.monthCode, v.daysInMonth, v.monthsInYear, v.inLeapYear].join('|'))(Temporal.PlainYearMonth.from({Js(text)}))", () =>
            {
                var v = PlainYearMonth.Parse(text);
                return string.Join('|', v.Year, v.Month, v.MonthCode, v.DaysInMonth, v.MonthsInYear, v.InLeapYear ? "true" : "false");
            });
        }

        foreach (var text in new[] { "02-29", "--12-25", "1972-01-01", "2024-03-10[u-ca=hebrew]", "2023-03-22[u-ca=chinese]" })
        {
            oracle.Add($"Temporal.PlainMonthDay.from({Js(text)}).toString()", () => PlainMonthDay.Parse(text).ToString());
            oracle.Add($"Temporal.PlainMonthDay.from({Js(text)}).toPlainDate({{ year: 2023 }}).toString()", () => PlainMonthDay.Parse(text).ToPlainDate(2023).ToString());
            oracle.Add($"Temporal.PlainMonthDay.from({Js(text)}).with({{ day: 30 }}).toString()", () => PlainMonthDay.Parse(text).With(day: 30).ToString());
        }

        oracle.AssertAll();
    }

    /// <summary>Number.prototype.toExponential() without fraction digits: the shortest digits that round-trip.</summary>
    private static string FormatNumber(double value)
    {
        var shortest = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        var mantissa = shortest.Split('E')[0].TrimStart('-').Replace(".", "", StringComparison.Ordinal).TrimStart('0').TrimEnd('0');
        var digits = Math.Max(1, mantissa.Length);
        var result = value.ToString("E" + (digits - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
        var exponentIndex = result.IndexOf('E', StringComparison.Ordinal);
        var exponent = int.Parse(result[(exponentIndex + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        return result[..exponentIndex] + "e" + (exponent < 0 ? "-" : "+") + Math.Abs(exponent).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
