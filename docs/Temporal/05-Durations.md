---
title: Durations
description: Create, balance, round and total durations, with a reference date for the units whose length varies.
---

A [Duration](cref:Meziantou.Framework.Temporal.Duration) has ten fields, from years to nanoseconds, with the same
sign. Its string is the ISO 8601 duration: `P1Y2M3DT4H5M6.007S`. The fields are not balanced: `PT90M` stays 90
minutes until it is rounded.

## The length of the units

A month, a year, a week and even a day have no fixed length: a month has 28 to 31 days, and a day of a time zone has
23 to 25 hours on a daylight saving time change. [Round](cref:Meziantou.Framework.Temporal.Duration.Round),
[Total](cref:Meziantou.Framework.Temporal.Duration.Total) and
[Compare](cref:Meziantou.Framework.Temporal.Duration.Compare) take a
[DurationRelativeTo](cref:Meziantou.Framework.Temporal.DurationRelativeTo), the date the duration starts from, to know
their lengths:

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/DurationTests.cs;region=Duration_RoundRelativeTo;format=md-fenced-code-block;dedent=true -->
```csharp
var duration = Duration.Parse("PT130H");

// Without a reference date, a day is 24 hours
Assert.Equal("P5DT10H", duration.Round(new DurationRoundingOptions { LargestUnit = TemporalUnit.Day }).ToString());

// Months have no fixed length: the reference date gives their lengths
var months = Duration.Parse("P45D");
Assert.Equal("P1M16D", months.Round(new DurationRoundingOptions { LargestUnit = TemporalUnit.Month, RelativeTo = new PlainDate(2024, 2, 1) }).ToString());
Assert.Equal("P1M14D", months.Round(new DurationRoundingOptions { LargestUnit = TemporalUnit.Month, RelativeTo = new PlainDate(2024, 3, 1) }).ToString());

// In a time zone, the day of a daylight saving time change has 23 or 25 hours
var dstChange = ZonedDateTime.Parse("2024-03-10T00:00:00-05:00[America/New_York]");
Assert.Equal("P1DT1H", Duration.Parse("PT24H").Round(new DurationRoundingOptions { LargestUnit = TemporalUnit.Day, RelativeTo = dstChange }).ToString());
Assert.Equal(1.0, Duration.Parse("PT23H").Total(TemporalUnit.Day, dstChange));
```
<!-- endref -->

- A [PlainDate](cref:Meziantou.Framework.Temporal.PlainDate) or a
  [PlainDateTime](cref:Meziantou.Framework.Temporal.PlainDateTime) gives the lengths of the months of its calendar, with
  days of 24 hours.
- A [ZonedDateTime](cref:Meziantou.Framework.Temporal.ZonedDateTime) also gives the lengths of the days of its time zone.
- Without one, a day is 24 hours, and a duration with years, months or weeks throws an `ArgumentException`.

## Arithmetic

[Add](cref:Meziantou.Framework.Temporal.Duration.Add) and [Subtract](cref:Meziantou.Framework.Temporal.Duration.Subtract)
balance the result to the largest unit of their operands. They throw an `ArgumentException` when a duration has years,
months or weeks: add both to a date instead. [Negate](cref:Meziantou.Framework.Temporal.Duration.Negate) and
[Abs](cref:Meziantou.Framework.Temporal.Duration.Abs) change the sign.

## Precision

The fields are `long` values. A field that does not fit in a `long` throws an `OverflowException`: the difference
between the first and the last dates of the range in nanoseconds, for instance. JavaScript stores the fields as numbers,
which round the values above 2^53 nanoseconds (about 104 days), so such results differ from JavaScript: the package
returns the exact value.
