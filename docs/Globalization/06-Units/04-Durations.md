---
title: Durations
description: Format a TimeSpan as a list of units, such as "1 hr, 30 min", or as a clock, such as "1:30:00".
---

[DurationFormatter.Get](cref:Meziantou.Framework.Globalization.DurationFormatter.Get) gives the formatter of a locale,
and [Format](cref:Meziantou.Framework.Globalization.DurationFormatter.Format) formats a `TimeSpan`:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Units.Tests/DurationFormatterTests.cs;region=DurationFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var duration = new TimeSpan(hours: 1, minutes: 30, seconds: 0);
Assert.Equal("1 hr, 30 min", DurationFormatter.Get("en").Format(duration));
Assert.Equal("1 hour, 30 minutes", DurationFormatter.Get("en", DurationStyle.Long).Format(duration));
Assert.Equal("1:30:00", DurationFormatter.Get("en", DurationStyle.Digital).Format(duration));
```
<!-- endref -->

The [DurationStyle](cref:Meziantou.Framework.Globalization.DurationStyle) selects the length of the names of the units
(`Short`, `Long`, `Narrow`), or `Digital` to write the hours, minutes and seconds as a clock.

## Which units are displayed

The duration is split into days, hours, minutes, seconds, milliseconds, microseconds and nanoseconds. The units whose
value is zero are omitted, so a zero duration is an empty string, except in the digital style. A negative duration has
one minus sign, before its first unit:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Units.Tests/DurationFormatterTests.cs;region=DurationFormatter_Values;format=md-fenced-code-block;dedent=true -->
```csharp
var formatter = DurationFormatter.Get("en");
Assert.Equal("2 days, 3 hr", formatter.Format(new TimeSpan(2, 3, 0, 0)));
Assert.Equal("-1 hr, 30 min", formatter.Format(TimeSpan.FromMinutes(-90)));
Assert.Equal("", formatter.Format(TimeSpan.Zero));
```
<!-- endref -->

A `TimeSpan` has no months or years: 400 days stay "400 days".

The minus sign goes in the number of the first unit. Some languages write a unit without a number when its value is 1:
Arabic writes "يوم" for one day. Then the text of a negative duration has no minus sign, as with `Intl.DurationFormat`.
Check the sign of the `TimeSpan` yourself when it matters.

## Fractions of a second

In the digital style, the milliseconds, microseconds and nanoseconds are the fraction of the seconds. By default, the
fraction has no trailing zeros; the `fractionalDigits` argument sets its number of digits, from 0 to 9, and truncates
the rest:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Units.Tests/DurationFormatterTests.cs;region=DurationFormatter_FractionalDigits;format=md-fenced-code-block;dedent=true -->
```csharp
var duration = new TimeSpan(days: 0, hours: 0, minutes: 2, seconds: 5, milliseconds: 250);
Assert.Equal("0:02:05.25", DurationFormatter.Get("en", DurationStyle.Digital).Format(duration));
Assert.Equal("0:02:05.250", DurationFormatter.Get("en", DurationStyle.Digital, fractionalDigits: 3).Format(duration));
Assert.Equal("0:02:05", DurationFormatter.Get("en", DurationStyle.Digital, fractionalDigits: 0).Format(duration));
```
<!-- endref -->
