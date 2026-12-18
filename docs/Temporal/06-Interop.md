---
title: Interoperability
description: Convert from and to DateTimeOffset, DateTime, DateOnly, TimeOnly, TimeSpan and TimeZoneInfo, serialize to JSON, and test with a TimeProvider.
---

## .NET date and time types

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/ZonedDateTimeTests.cs;region=Temporal_BclInterop;format=md-fenced-code-block;dedent=true -->
```csharp
var dateTimeOffset = new DateTimeOffset(2024, 1, 3, 13, 5, 0, TimeSpan.FromHours(1));

// A DateTimeOffset has an offset, not a time zone: it becomes a fixed-offset time zone
var zoned = ZonedDateTime.FromDateTimeOffset(dateTimeOffset);
Assert.Equal("2024-01-03T13:05:00+01:00[+01:00]", zoned.ToString());

// Or the same instant in a named time zone, so that arithmetic follows its rules
var paris = ZonedDateTime.FromDateTimeOffset(dateTimeOffset, TemporalTimeZone.FromId("Europe/Paris"));
Assert.Equal(dateTimeOffset, paris.ToDateTimeOffset());

Assert.Equal(new DateOnly(2024, 1, 3), paris.ToPlainDate().ToDateOnly());
Assert.Equal(new TimeOnly(13, 5), paris.ToPlainTime().ToTimeOnly());
Assert.Equal(TimeSpan.FromMinutes(90), Duration.Parse("PT1H30M").ToTimeSpan());
```
<!-- endref -->

| From | To |
| --- | --- |
| [Instant.FromDateTimeOffset](cref:Meziantou.Framework.Temporal.Instant.FromDateTimeOffset), [Instant.FromDateTime](cref:Meziantou.Framework.Temporal.Instant.FromDateTime) | [Instant.ToDateTimeOffset](cref:Meziantou.Framework.Temporal.Instant.ToDateTimeOffset) |
| [ZonedDateTime.FromDateTimeOffset](cref:Meziantou.Framework.Temporal.ZonedDateTime.FromDateTimeOffset) | [ZonedDateTime.ToDateTimeOffset](cref:Meziantou.Framework.Temporal.ZonedDateTime.ToDateTimeOffset) |
| [PlainDateTime.FromDateTime](cref:Meziantou.Framework.Temporal.PlainDateTime.FromDateTime) | [PlainDateTime.ToDateTime](cref:Meziantou.Framework.Temporal.PlainDateTime.ToDateTime) |
| [PlainDate.FromDateOnly](cref:Meziantou.Framework.Temporal.PlainDate.FromDateOnly) | [PlainDate.ToDateOnly](cref:Meziantou.Framework.Temporal.PlainDate.ToDateOnly) |
| [PlainTime.FromTimeOnly](cref:Meziantou.Framework.Temporal.PlainTime.FromTimeOnly) | [PlainTime.ToTimeOnly](cref:Meziantou.Framework.Temporal.PlainTime.ToTimeOnly) |
| [Duration.FromTimeSpan](cref:Meziantou.Framework.Temporal.Duration.FromTimeSpan) | [Duration.ToTimeSpan](cref:Meziantou.Framework.Temporal.Duration.ToTimeSpan) |

- The .NET types have a precision of 100 nanoseconds: the conversions to them truncate the nanoseconds.
- The conversions to the .NET types throw an `OverflowException` outside the years 1 to 9999.
- [Instant.FromDateTime](cref:Meziantou.Framework.Temporal.Instant.FromDateTime) throws for a `DateTime` whose `Kind`
  is `Unspecified`: it is not an exact time.
- [ZonedDateTime.ToDateTimeOffset](cref:Meziantou.Framework.Temporal.ZonedDateTime.ToDateTimeOffset) throws an
  `InvalidOperationException` when the offset has seconds, as the local mean times of the 19th century have.
- [Duration.ToTimeSpan](cref:Meziantou.Framework.Temporal.Duration.ToTimeSpan) throws an `InvalidOperationException`
  for a duration with years, months or weeks, and counts a day as 24 hours.
  [Duration.FromTimeSpan](cref:Meziantou.Framework.Temporal.Duration.FromTimeSpan) returns hours and smaller units.

## TimeZoneInfo

A `TimeZoneInfo` converts implicitly to a [TemporalTimeZone](cref:Meziantou.Framework.Temporal.TemporalTimeZone), so
the methods that take a time zone accept one:

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/TimeZoneTests.cs;region=TemporalTimeZone_TimeZoneInfo;format=md-fenced-code-block;dedent=true -->
```csharp
// A TimeZoneInfo converts implicitly, using its IANA identifier
TemporalTimeZone utc = TimeZoneInfo.Utc;
Assert.Equal(TemporalTimeZone.Utc, utc);

var zoned = Instant.Parse("2024-06-01T00:00:00Z").ToZonedDateTime(TimeZoneInfo.Utc);
Assert.Equal("2024-06-01T00:00:00+00:00[UTC]", zoned.ToString());
```
<!-- endref -->

[FromTimeZoneInfo](cref:Meziantou.Framework.Temporal.TemporalTimeZone.FromTimeZoneInfo) uses the IANA identifier of the
time zone, or maps a Windows identifier with the CLDR data, and uses the rules of the `TimeZoneInfo` for a custom time
zone. The string of a custom time zone with rules ends with its identifier, which
[ZonedDateTime.Parse](cref:Meziantou.Framework.Temporal.ZonedDateTime.Parse) cannot read back, so the JSON converter refuses
to write such a [ZonedDateTime](cref:Meziantou.Framework.Temporal.ZonedDateTime) and throws a `JsonException`: convert it to a
time zone of the database first, or serialize its [Instant](cref:Meziantou.Framework.Temporal.Instant).
[ToTimeZoneInfo](cref:Meziantou.Framework.Temporal.TemporalTimeZone.ToTimeZoneInfo) returns the `TimeZoneInfo` the
time zone was created from, the system time zone with the same identifier, or a custom time zone for an offset. It throws
a `TimeZoneNotFoundException` when the operating system has no time zone with the identifier: the IANA identifiers need ICU
on Windows.

## JSON

Every type has a `JsonConverter` that reads and writes its string, with `System.Text.Json`. See
[Getting started](02-GettingStarted.md#strings).

## The current time and tests

[TemporalNow](cref:Meziantou.Framework.Temporal.TemporalNow) returns the current time as any type. Its methods take a
`TimeProvider`, so that tests can set the time and the time zone, for instance with the `FakeTimeProvider` of the
`Microsoft.Extensions.TimeProvider.Testing` package:

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/InstantTests.cs;region=TemporalNow_TimeProvider;format=md-fenced-code-block;dedent=true -->
```csharp
// FakeTimeProvider comes from the Microsoft.Extensions.TimeProvider.Testing package
var timeProvider = new FakeTimeProvider(new DateTimeOffset(2024, 1, 3, 12, 0, 0, TimeSpan.Zero));
timeProvider.SetLocalTimeZone(TimeZoneInfo.Utc);
Assert.Equal("2024-01-03T12:00:00Z", TemporalNow.GetInstant(timeProvider).ToString());
Assert.Equal(new PlainDate(2024, 1, 3), TemporalNow.GetPlainDate(timeProvider: timeProvider));
Assert.Equal("2024-01-03T21:00:00+09:00[Asia/Tokyo]", TemporalNow.GetZonedDateTime(TemporalTimeZone.FromId("Asia/Tokyo"), timeProvider: timeProvider).ToString());
```
<!-- endref -->

Without a time provider, they use `TimeProvider.System`, and the time zone of the time provider is the default time zone.
