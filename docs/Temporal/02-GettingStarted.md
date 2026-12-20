---
title: Getting started
description: Install the package, create dates and times, compute with them, and read and write them as strings.
---

## Install the package

Add the `Meziantou.Framework.Temporal` package to your project:

<InstallNuGetPackage Id="Meziantou.Framework.Temporal" />

The types are in the `Meziantou.Framework.Temporal` namespace. The examples check their results with assertions such as `Assert.Equal`, which show what each call returns.

## Create dates and times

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

The constructors take ISO fields and validate them. The `From` methods, such as [PlainDate.From](cref:Meziantou.Framework.Temporal.PlainDate.From), take the fields of a calendar, and an overflow option: [TemporalOverflow.Constrain](cref:Meziantou.Framework.Temporal.TemporalOverflow.Constrain), the default, moves an invalid day to the last day of the month, and [TemporalOverflow.Reject](cref:Meziantou.Framework.Temporal.TemporalOverflow.Reject) throws.

## Compute with dates

[Add](cref:Meziantou.Framework.Temporal.PlainDate.Add), [Subtract](cref:Meziantou.Framework.Temporal.PlainDate.Subtract), [Until](cref:Meziantou.Framework.Temporal.PlainDate.Until), [Since](cref:Meziantou.Framework.Temporal.PlainDate.Since) and [With](cref:Meziantou.Framework.Temporal.PlainDate.With) return new values:

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/PlainDateTests.cs;region=PlainDate_Arithmetic;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

[Until](cref:Meziantou.Framework.Temporal.PlainDate.Until) and [Since](cref:Meziantou.Framework.Temporal.PlainDate.Since) return days by default, not months, because the length of a month depends on the dates. Set [LargestUnit](cref:Meziantou.Framework.Temporal.TemporalDifferenceOptions.LargestUnit) to get years and months, and [SmallestUnit](cref:Meziantou.Framework.Temporal.TemporalDifferenceOptions.SmallestUnit), [RoundingIncrement](cref:Meziantou.Framework.Temporal.TemporalDifferenceOptions.RoundingIncrement) and [RoundingMode](cref:Meziantou.Framework.Temporal.TemporalDifferenceOptions.RoundingMode) to round the result.

The `+` and `-` operators add and subtract a [Duration](cref:Meziantou.Framework.Temporal.Duration). There is no operator between two dates: [Until](cref:Meziantou.Framework.Temporal.PlainDate.Until) makes the unit of the result explicit.

## Compare values

[Compare](cref:Meziantou.Framework.Temporal.PlainDate.Compare) and the comparison operators order the values by their ISO date and time, or by their exact time for a [ZonedDateTime](cref:Meziantou.Framework.Temporal.ZonedDateTime). [Equals](cref:Meziantou.Framework.Temporal.PlainDate.Equals) also compares the calendar and the time zone, so two values can be in the same position without being equal: a date of the ISO calendar and the same date of the Hebrew calendar compare as `0`, but are not equal.

[PlainMonthDay](cref:Meziantou.Framework.Temporal.PlainMonthDay) has no order, as in JavaScript.

## Strings

[ToString](cref:Meziantou.Framework.Temporal.PlainDate.ToString) writes the RFC 9557 string of a value, as JavaScript does, and [Parse](cref:Meziantou.Framework.Temporal.PlainDate.Parse) and [TryParse](cref:Meziantou.Framework.Temporal.PlainDate.TryParse) read it. Both work with `string`, `ReadOnlySpan<char>` and UTF-8 bytes. The format strings of `IFormattable` are not supported: a format other than `null` or an empty string throws a `FormatException`. A [TemporalFormatOptions](cref:Meziantou.Framework.Temporal.TemporalFormatOptions) sets the precision of the seconds, the calendar annotation, and the offset and the time zone of a [ZonedDateTime](cref:Meziantou.Framework.Temporal.ZonedDateTime).

Every type has a JSON converter that reads and writes its string:

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/PlainDateTests.cs;region=Temporal_Json;format=md-fenced-code-block;dedent=true -->
```csharp
var json = JsonSerializer.Serialize(new PlainDate(2024, 1, 3));
Assert.Equal("\"2024-01-03\"", json);
Assert.Equal(new PlainDate(2024, 1, 3), JsonSerializer.Deserialize<PlainDate>(json));
```
<!-- endref -->
