---
title: Time zones and daylight saving time
description: Convert between exact times and wall-clock times, and choose what happens to the times that a time zone skips or repeats.
---

A [TemporalTimeZone](cref:Meziantou.Framework.Temporal.TemporalTimeZone) is an IANA time zone, such as `Europe/Paris`, or a fixed offset, such as `+05:30`. The package embeds the IANA time zone database, so the results are the same on every operating system and in the browser. [TemporalTimeZone.DatabaseVersion](cref:Meziantou.Framework.Temporal.TemporalTimeZone.DatabaseVersion) gives its version.

- [FromId](cref:Meziantou.Framework.Temporal.TemporalTimeZone.FromId) accepts the identifiers of the database (in any case) and the offsets. [Id](cref:Meziantou.Framework.Temporal.TemporalTimeZone.Id) keeps the identifier it was created with, and [PrimaryId](cref:Meziantou.Framework.Temporal.TemporalTimeZone.PrimaryId) gives the main identifier of a link: `Asia/Calcutta` is `Asia/Kolkata`. Two time zones are equal when their main identifiers are. Two [custom time zones](06-Interop.md#custom-time-zones) must also have the same rules.
- [Utc](cref:Meziantou.Framework.Temporal.TemporalTimeZone.Utc) is UTC, and [Local](cref:Meziantou.Framework.Temporal.TemporalTimeZone.Local) is the time zone of the system.

## Daylight saving time

On the day of a change, a [ZonedDateTime](cref:Meziantou.Framework.Temporal.ZonedDateTime) keeps the wall-clock time when it adds days, and adds exact time when it adds hours:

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

When a wall-clock time is skipped (the clocks move forward) or repeated (the clocks move back), the [TemporalDisambiguation](cref:Meziantou.Framework.Temporal.TemporalDisambiguation) chooses the instant:

| Value | Skipped time | Repeated time |
| --- | --- | --- |
| `Compatible` (default) | The later instant, as `DateTime` and JavaScript `Date` do | The earlier instant |
| `Earlier` | The earlier instant | The earlier instant |
| `Later` | The later instant | The later instant |
| `Reject` | Throws an `ArgumentException` | Throws an `ArgumentException` |

[GetPossibleInstants](cref:Meziantou.Framework.Temporal.TemporalTimeZone.GetPossibleInstants) returns the instants of a wall-clock time: none for a skipped time, two for a repeated time.

## Offsets in strings

A string such as `2024-11-03T01:30:00-04:00[America/New_York]` has both an offset and a time zone. The offset chooses between the two instants of a repeated time. When the rules of the time zone changed after the string was written, the offset and the time zone can disagree: the `Offset` of [TemporalParseOptions](cref:Meziantou.Framework.Temporal.TemporalParseOptions) chooses what to do.

| Value | Result |
| --- | --- |
| `Reject` (default of [ZonedDateTime.Parse](cref:Meziantou.Framework.Temporal.ZonedDateTime.Parse)) | Throws a `FormatException` when they disagree |
| `Use` | Keeps the exact time of the offset |
| `Ignore` | Keeps the wall-clock time, with the disambiguation |
| `Prefer` | Uses the offset when it is valid for the time zone, otherwise ignores it |

[ZonedDateTime.With](cref:Meziantou.Framework.Temporal.ZonedDateTime.With) takes the same option, with `Prefer` as the default, as in JavaScript.

## Transitions

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/TimeZoneTests.cs;region=TemporalTimeZone_Transitions;format=md-fenced-code-block;dedent=true -->
```csharp
var paris = TemporalTimeZone.FromId("Europe/Paris");
var instant = Instant.Parse("2024-06-01T00:00:00Z");
Assert.Equal(TimeSpan.FromHours(2), paris.GetOffset(instant));

// The next change of offset: the end of summer time
Assert.Equal(Instant.Parse("2024-10-27T01:00:00Z"), paris.GetNextTransition(instant));
Assert.Equal(Instant.Parse("2024-03-31T01:00:00Z"), paris.GetPreviousTransition(instant));
```
<!-- endref -->

[ZonedDateTime.GetTimeZoneTransition](cref:Meziantou.Framework.Temporal.ZonedDateTime.GetTimeZoneTransition) returns the next or the previous transition as a [ZonedDateTime](cref:Meziantou.Framework.Temporal.ZonedDateTime), and [StartOfDay](cref:Meziantou.Framework.Temporal.ZonedDateTime.StartOfDay) the first instant of the day, which is not always midnight. [HoursInDay](cref:Meziantou.Framework.Temporal.ZonedDateTime.HoursInDay) gives the length of the day.
