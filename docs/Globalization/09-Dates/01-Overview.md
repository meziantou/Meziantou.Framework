---
title: Dates and times
description: Format dates and times from the fields to display, date ranges and time zone names in hundreds of locales, as Intl.DateTimeFormat does.
---

`Meziantou.Framework.Globalization.Dates` formats dates and times the way each language writes them. You choose the fields to display, such as the month and the day, and the locale chooses their order, their separators and the words around them: "Saturday, January 3" in English, "samedi 3 janvier" in French, "1月3日土曜日" in Japanese. The custom format strings of .NET (`"MMMM d"`) fix the order of the fields, which is wrong in most languages.

The package also formats date ranges ("Jan 3 – 5, 2026") and time zone names ("Central European Summer Time"), which .NET does not. The data comes from the Unicode CLDR and the IANA time zone database included in the package, so the results do not depend on the operating system.

<InstallNuGetPackage Id="Meziantou.Framework.Globalization.Dates" />

## Format a date

[DateTimeFormatter.Get](cref:Meziantou.Framework.Globalization.DateTimeFormatter.Get) gives the formatter of a locale and [options](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions). [DateStyle](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.DateStyle) and [TimeStyle](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.TimeStyle) select a format of the locale, from `Full` to `Short`:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Dates.Tests/DateTimeFormatterTests.cs;region=DateTimeFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var date = new DateTimeOffset(2026, 1, 3, 13, 5, 0, TimeSpan.Zero);

var formatter = DateTimeFormatter.Get("en-US", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium });
Assert.Equal("Jan 3, 2026", formatter.Format(date));

var french = DateTimeFormatter.Get("fr", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium });
Assert.Equal("3 janv. 2026", french.Format(date));
```
<!-- endref -->

Without options, the formatter displays the year, the month and the day as numbers: "1/3/2026" in American English.

## Choose the fields

Instead of a style, set the fields to display. Each field has a width: the month can be a number or a name, long or short. The locale chooses the closest of its formats:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Dates.Tests/DateTimeFormatterTests.cs;region=DateTimeFormatter_Fields;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new DateTimeFormatOptions { Weekday = DateTimeTextWidth.Long, Month = MonthDisplay.Long, Day = DateTimeNumericDisplay.Numeric };
var date = new DateOnly(2026, 1, 3);
Assert.Equal("Saturday, January 3", DateTimeFormatter.Get("en", options).Format(date));
Assert.Equal("samedi 3 janvier", DateTimeFormatter.Get("fr", options).Format(date));
Assert.Equal("1月3日土曜日", DateTimeFormatter.Get("ja", options).Format(date));
```
<!-- endref -->

The fields are [Weekday](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.Weekday), [Era](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.Era), [Year](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.Year), [Month](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.Month), [Day](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.Day), [DayPeriod](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.DayPeriod), [Hour](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.Hour), [Minute](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.Minute), [Second](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.Second), [FractionalSecondDigits](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.FractionalSecondDigits) and [TimeZoneName](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.TimeZoneName). A style cannot be combined with fields: `Get` throws an `ArgumentException`. [Pattern](cref:Meziantou.Framework.Globalization.DateTimeFormatter.Pattern) shows the pattern the locale chose, in the syntax of the CLDR (`MMM d, y`).

## Kinds of values

- A `DateTimeOffset` is an instant. It is displayed in the time zone of the options, else in its own offset.
- A `DateTime` is converted as `new DateTimeOffset(value)` does: a UTC value is at offset 0, another one is a local time.
- A `DateOnly` is displayed without its time and time zone, and a `TimeOnly` without its date and time zone. With a `TimeStyle` only, a `DateOnly` has no field to display, and `Format` throws an `InvalidOperationException` (and the same for a `TimeOnly` with a `DateStyle` only).

## Time zones

[TimeZone](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.TimeZone) is an identifier of the IANA time zone database (`Europe/Paris`) or an offset (`+05:30`). The package contains the database, so the time zones are the same on every operating system, including Windows. [TimeZoneName](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.TimeZoneName) displays the name of the time zone at the date of the value, which changes with daylight saving time:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Dates.Tests/DateTimeFormatterTests.cs;region=DateTimeFormatter_TimeZones;format=md-fenced-code-block;dedent=true -->
```csharp
var instant = new DateTimeOffset(2026, 7, 14, 12, 0, 0, TimeSpan.Zero);
var options = new DateTimeFormatOptions
{
    Hour = DateTimeNumericDisplay.Numeric,
    Minute = DateTimeNumericDisplay.TwoDigit,
    TimeZoneName = TimeZoneNameDisplay.Long,
    TimeZone = "Europe/Paris",
};
Assert.Equal("2:00 PM Central European Summer Time", DateTimeFormatter.Get("en", options).Format(instant));

// Without a time zone, an instant is displayed in its own offset
var local = new DateTimeOffset(2026, 7, 14, 9, 30, 0, TimeSpan.FromHours(-4));
var offset = DateTimeFormatter.Get("en", new DateTimeFormatOptions { TimeStyle = DateTimeStyle.Long });
Assert.Equal("9:30:00 AM GMT-4", offset.Format(local));
```
<!-- endref -->

The offsets are `GMT-4` with [TimeZoneNameDisplay.ShortOffset](cref:Meziantou.Framework.Globalization.TimeZoneNameDisplay.ShortOffset) and `GMT-04:00`, always with two digits for the hours, with [TimeZoneNameDisplay.LongOffset](cref:Meziantou.Framework.Globalization.TimeZoneNameDisplay.LongOffset).

## Hour cycles

The locale chooses a 12-hour or a 24-hour clock. [HourCycle](cref:Meziantou.Framework.Globalization.DateTimeFormatOptions.HourCycle) or the `hc` keyword of the locale replaces it:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Dates.Tests/DateTimeFormatterTests.cs;region=DateTimeFormatter_HourCycle;format=md-fenced-code-block;dedent=true -->
```csharp
var time = new TimeOnly(13, 5);
var options = new DateTimeFormatOptions { TimeStyle = DateTimeStyle.Short };
Assert.Equal("1:05 PM", DateTimeFormatter.Get("en-US", options).Format(time));
Assert.Equal("13:05", DateTimeFormatter.Get("en-US", options with { HourCycle = HourCycle.H23 }).Format(time));
Assert.Equal("13:05", DateTimeFormatter.Get("en-US-u-hc-h23", options).Format(time));
```
<!-- endref -->

## Date ranges

[FormatRange](cref:Meziantou.Framework.Globalization.DateTimeFormatter.FormatRange) displays the fields that the two values share once:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Dates.Tests/DateTimeFormatterTests.cs;region=DateTimeFormatter_Ranges;format=md-fenced-code-block;dedent=true -->
```csharp
var formatter = DateTimeFormatter.Get("en", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium });
Assert.Equal("Jan 3\u2009–\u20095, 2026", formatter.FormatRange(new DateOnly(2026, 1, 3), new DateOnly(2026, 1, 5))); // thin spaces
Assert.Equal("Jan 3\u2009–\u2009Feb 5, 2026", formatter.FormatRange(new DateOnly(2026, 1, 3), new DateOnly(2026, 2, 5)));
```
<!-- endref -->

The separator of the ranges of most locales has thin spaces (U+2009) around the dash, not regular spaces.

## Calendars and numbering systems

The dates are in the Gregorian calendar: the `ca` keyword of the locale is ignored. The `nu` keyword selects the digits (`ar-EG-u-nu-latn` displays Latin digits instead of Arabic-Indic ones). The narrow no-break spaces of the CLDR, such as the one before "PM", are regular spaces, as in the browsers.

## Data

The package contains the Gregorian calendar of every locale, the time zone names and the names of the regions (for "France Time"), about 3.7 MB. Most of it is the time zone names.
