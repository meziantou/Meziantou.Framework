---
title: Calendars
description: Use the Hebrew, Japanese, Chinese, Islamic and other calendars, with their eras and leap months.
---

The date types have a [TemporalCalendar](cref:Meziantou.Framework.Temporal.TemporalCalendar). The default is the ISO
8601 calendar, and the package supports the calendars of JavaScript: `buddhist`, `chinese`, `coptic`, `dangi`,
`ethioaa`, `ethiopic`, `gregory`, `hebrew`, `indian`, `islamic-civil`, `islamic-tbla`, `islamic-umalqura`, `iso8601`,
`japanese`, `persian` and `roc`. [TemporalCalendar.FromId](cref:Meziantou.Framework.Temporal.TemporalCalendar.FromId)
accepts these identifiers and their aliases, and each calendar also has a property, such as
[TemporalCalendar.Hebrew](cref:Meziantou.Framework.Temporal.TemporalCalendar.Hebrew).

The constructors take ISO fields and a calendar. The fields of the values, the `From` and `With` methods (such as
[PlainDate.From](cref:Meziantou.Framework.Temporal.PlainDate.From) and [PlainDate.With](cref:Meziantou.Framework.Temporal.PlainDate.With)) and the arithmetic use the fields of the
calendar:

- [Year](cref:Meziantou.Framework.Temporal.PlainDate.Year) and [Month](cref:Meziantou.Framework.Temporal.PlainDate.Month)
  count from the start of the calendar. The month is an ordinal: in a year with a leap month, the months after it move.
- [MonthCode](cref:Meziantou.Framework.Temporal.PlainDate.MonthCode) names the month: `M01` to `M13`, with an `L` for a
  leap month (`M05L`). Prefer it to the month number to name a month across years.
- [Era](cref:Meziantou.Framework.Temporal.PlainDate.Era) and [EraYear](cref:Meziantou.Framework.Temporal.PlainDate.EraYear)
  are set in the calendars with eras.

## Leap months

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/CalendarTests.cs;region=Calendar_Hebrew;format=md-fenced-code-block;dedent=true -->
```csharp
// 5784 is a leap year of the Hebrew calendar: Adar I (M05L) comes before Adar (M06)
var date = PlainDate.From(5784, "M05L", 1, TemporalCalendar.Hebrew);
Assert.Equal("2024-02-10[u-ca=hebrew]", date.ToString());
Assert.Equal(6, date.Month);
Assert.Equal(13, date.MonthsInYear);

// Adding a year keeps the month code when it exists: 5785 has no Adar I, the month becomes Adar
Assert.Equal("M06", date.Add(Duration.Parse("P1Y")).MonthCode);
```
<!-- endref -->

## Eras

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/CalendarTests.cs;region=Calendar_Japanese;format=md-fenced-code-block;dedent=true -->
```csharp
var date = PlainDate.From("reiwa", 6, "M01", 3, TemporalCalendar.Japanese);
Assert.Equal(2024, date.Year);
Assert.Equal("reiwa", date.Era);
Assert.Equal(6, date.EraYear);

var heisei = new PlainDate(2019, 4, 30, TemporalCalendar.Japanese);
Assert.Equal("heisei", heisei.Era);
Assert.Equal(31, heisei.EraYear);
```
<!-- endref -->

## Strings

A value of another calendar than ISO 8601 writes it as an annotation, `2024-02-10[u-ca=hebrew]`. The `CalendarName`
of [TemporalFormatOptions](cref:Meziantou.Framework.Temporal.TemporalFormatOptions) writes it always, never, or as a
critical annotation (`[!u-ca=hebrew]`).

## Months and days of a year

A [PlainMonthDay](cref:Meziantou.Framework.Temporal.PlainMonthDay) is a day of every year, and
[ToPlainDate](cref:Meziantou.Framework.Temporal.PlainMonthDay.ToPlainDate) finds it in a given year:

<!-- ref:../../tests/Meziantou.Framework.Temporal.Tests/YearMonthAndMonthDayTests.cs;region=PlainMonthDay_Birthday;format=md-fenced-code-block;dedent=true -->
```csharp
var birthday = PlainMonthDay.From("M02", 29);
Assert.Equal("02-29", birthday.ToString());

// February 29 becomes February 28 in a common year
Assert.Equal(new PlainDate(2023, 2, 28), birthday.ToPlainDate(2023));
Assert.Equal(new PlainDate(2024, 2, 29), birthday.ToPlainDate(2024));
```
<!-- endref -->
