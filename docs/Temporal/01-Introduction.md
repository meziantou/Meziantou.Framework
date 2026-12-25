---
title: Introduction
description: The types of Meziantou.Framework.Temporal, and which one to use for each kind of date and time.
---

`Meziantou.Framework.Temporal` brings the model of the JavaScript [Temporal](https://tc39.es/proposal-temporal/docs/) API to .NET. Each kind of date and time has its own type, so the type of a value says what it means:

| Type | What it is | Example |
| --- | --- | --- |
| [Instant](cref:Meziantou.Framework.Temporal.Instant) | An exact time, with no time zone and no calendar | `2026-01-03T12:00:00Z` |
| [ZonedDateTime](cref:Meziantou.Framework.Temporal.ZonedDateTime) | An exact time in a time zone and a calendar: the time on the clocks of a place | `2026-01-03T13:00:00+01:00[Europe/Paris]` |
| [PlainDateTime](cref:Meziantou.Framework.Temporal.PlainDateTime) | A date and a time with no time zone | `2026-01-03T13:00:00` |
| [PlainDate](cref:Meziantou.Framework.Temporal.PlainDate) | A date: a birthday, a holiday | `2026-01-03` |
| [PlainTime](cref:Meziantou.Framework.Temporal.PlainTime) | A time of the day: the opening time of a shop | `13:00:00` |
| [PlainYearMonth](cref:Meziantou.Framework.Temporal.PlainYearMonth) | A month of a year: the expiration of a credit card | `2026-01` |
| [PlainMonthDay](cref:Meziantou.Framework.Temporal.PlainMonthDay) | A day of a year, every year: an anniversary | `01-03` |
| [Duration](cref:Meziantou.Framework.Temporal.Duration) | An amount of time, in calendar units and in time units | `P1Y2M3DT4H` |

## When to use which type

- Store and compare the time of an event with an [Instant](cref:Meziantou.Framework.Temporal.Instant).
- Show or compute a time as the people of a place see it, across daylight saving time changes, with a [ZonedDateTime](cref:Meziantou.Framework.Temporal.ZonedDateTime). Adding a day to a [ZonedDateTime](cref:Meziantou.Framework.Temporal.ZonedDateTime) keeps the time of the day, even when the day has 23 or 25 hours.
- Use a "plain" type when there is no time zone: a date of birth is not an instant.

## Compared with the .NET types

| .NET type | Temporal type | Difference |
| --- | --- | --- |
| `DateTimeOffset` | [Instant](cref:Meziantou.Framework.Temporal.Instant), [ZonedDateTime](cref:Meziantou.Framework.Temporal.ZonedDateTime) | An offset is not a time zone: it does not change at a daylight saving time change |
| `DateTime` | [PlainDateTime](cref:Meziantou.Framework.Temporal.PlainDateTime) | No `Kind`, nanosecond precision, years -271821 to 275760 |
| `DateOnly` | [PlainDate](cref:Meziantou.Framework.Temporal.PlainDate) | Every calendar, not only the Gregorian one |
| `TimeOnly` | [PlainTime](cref:Meziantou.Framework.Temporal.PlainTime) | Nanosecond precision |
| `TimeSpan` | [Duration](cref:Meziantou.Framework.Temporal.Duration) | Years, months and weeks, whose length depends on the date they start from |
| `TimeZoneInfo` | [TemporalTimeZone](cref:Meziantou.Framework.Temporal.TemporalTimeZone) | The same IANA time zone database on every operating system |

[Interoperability](06-Interop.md) shows how to convert between them.

## Differences with JavaScript

The types follow the JavaScript API: the same names (with a `Temporal` prefix for [TemporalTimeZone](cref:Meziantou.Framework.Temporal.TemporalTimeZone), [TemporalCalendar](cref:Meziantou.Framework.Temporal.TemporalCalendar) and [TemporalNow](cref:Meziantou.Framework.Temporal.TemporalNow)), the same results and the same strings. They differ in a few ways:

- The types are immutable structs, and `default` is a valid value: `1970-01-01`, midnight, the Unix epoch in UTC, or a zero duration.
- The options are named parameters (`date.With(day: 1)`) or option records ([TemporalDifferenceOptions](cref:Meziantou.Framework.Temporal.TemporalDifferenceOptions), [TemporalRoundingOptions](cref:Meziantou.Framework.Temporal.TemporalRoundingOptions), ...).
- A `RangeError` is an `ArgumentException` (often an `ArgumentOutOfRangeException`), and a string that is not valid throws a `FormatException`.
- The fields of a [Duration](cref:Meziantou.Framework.Temporal.Duration) are `long` values, which are exact. JavaScript stores them as numbers, which lose precision above 2^53: a difference of more than about 104 days in nanoseconds differs. A field that does not fit in a `long` throws an `OverflowException`.
- [Instant.Add](cref:Meziantou.Framework.Temporal.Instant.Add) and [Instant.Subtract](cref:Meziantou.Framework.Temporal.Instant.Subtract) accept a duration with days, and count a day as 24 hours. JavaScript throws a `RangeError`. Both reject years, months and weeks.
- The strings are the RFC 9557 (ISO 8601) strings of JavaScript. There is no localized formatting.
