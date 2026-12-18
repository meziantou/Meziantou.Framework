# Meziantou.Framework.Temporal

`Meziantou.Framework.Temporal` brings the model of the JavaScript [Temporal](https://tc39.es/proposal-temporal/docs/) API
to .NET: an exact time (`Instant`), a time in a time zone (`ZonedDateTime`), dates and times with no time zone
(`PlainDate`, `PlainTime`, `PlainDateTime`, `PlainYearMonth`, `PlainMonthDay`), and durations with calendar units
(`Duration`). It supports every calendar of JavaScript, and embeds the IANA time zone database, so the results are the same
on every operating system. The types are in the `Meziantou.Framework.Temporal` namespace.

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/ZonedDateTimeTests.cs;region=Temporal_GettingStarted;format=md-fenced-code-block;dedent=true -->
```csharp
// An exact time, with nanosecond precision
var instant = Instant.Parse("2026-01-03T12:00:00Z");

// The same instant on the clocks of Paris
var paris = instant.ToZonedDateTime(TemporalTimeZone.FromId("Europe/Paris"));
Assert.Equal("2026-01-03T13:00:00+01:00[Europe/Paris]", paris.ToString());
Assert.Equal(13, paris.Hour);

// A date and a time with no time zone
var meeting = new PlainDateTime(2026, 3, 29, 9, 30);
var meetingInParis = meeting.ToZonedDateTime(TemporalTimeZone.FromId("Europe/Paris"));
Assert.Equal("2026-03-29T09:30:00+02:00[Europe/Paris]", meetingInParis.ToString());
Assert.Equal("2026-03-29T07:30:00Z", meetingInParis.ToInstant().ToString());
```
<!-- endref -->

Daylight saving time changes are explicit:

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/ZonedDateTimeTests.cs;region=ZonedDateTime_DaylightSavingTime;format=md-fenced-code-block;dedent=true -->
```csharp
var newYork = TemporalTimeZone.FromId("America/New_York");
var beforeChange = ZonedDateTime.Parse("2024-03-09T12:00:00-05:00[America/New_York]");

// Adding a day keeps the wall-clock time: the day of the change has 23 hours
var nextDay = beforeChange.Add(Duration.Parse("P1D"));
Assert.Equal("2024-03-10T12:00:00-04:00[America/New_York]", nextDay.ToString());
Assert.Equal(23, nextDay.HoursInDay);

// Adding 24 hours adds exact time
Assert.Equal("2024-03-10T13:00:00-04:00[America/New_York]", beforeChange.Add(Duration.Parse("PT24H")).ToString());

// 02:30 does not exist on 2024-03-10: the disambiguation chooses the instant
var skipped = new PlainDateTime(2024, 3, 10, 2, 30);
Assert.Equal("2024-03-10T03:30:00-04:00[America/New_York]", skipped.ToZonedDateTime(newYork).ToString());
Assert.Equal("2024-03-10T01:30:00-05:00[America/New_York]", skipped.ToZonedDateTime(newYork, TemporalDisambiguation.Earlier).ToString());
Assert.Throws<ArgumentOutOfRangeException>(() => skipped.ToZonedDateTime(newYork, TemporalDisambiguation.Reject));
```
<!-- endref -->

The strings are the RFC 9557 strings of JavaScript, and every type has a `System.Text.Json` converter.
