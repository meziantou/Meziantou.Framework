---
title: Locales
description: Get the first day of the week, the weekend, the hour cycle and the other conventions of a locale, and the canonical, maximized and minimized forms of its language tag, as Intl.Locale does.
---

`Meziantou.Framework.Globalization.Locales` tells you the conventions of a locale: the first day of the week, the days of the weekend, the hour cycle, the calendars, the numbering system, the time zones of its region and the direction of its text. It also normalizes language tags. The data comes from the Unicode CLDR, so the results are the same on every operating system, unlike `CultureInfo`, whose week data depends on ICU and is wrong for every culture in invariant globalization mode.

<InstallNuGetPackage Id="Meziantou.Framework.Globalization.Locales" />

## Get the conventions of a locale

[Locale.Get](cref:Meziantou.Framework.Globalization.Locale.Get) parses a BCP 47 language tag:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Locales.Tests/LocaleTests.cs;region=Locale_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var us = Locale.Get("en-US");
Assert.Equal(DayOfWeek.Sunday, us.FirstDayOfWeek);
Assert.Equal(HourCycle.H12, us.HourCycle);

var france = Locale.Get("fr-FR");
Assert.Equal(DayOfWeek.Monday, france.FirstDayOfWeek);
Assert.Equal(4, france.MinimalDaysInFirstWeek); // ISO 8601 weeks
Assert.Equal(HourCycle.H23, france.HourCycle);
Assert.Equal([DayOfWeek.Saturday, DayOfWeek.Sunday], france.Weekend);
```
<!-- endref -->

The conventions come from the region of the locale. When the tag has no region, it is the likely region of the language: `fr` is France, `en` is the United States.

- [FirstDayOfWeek](cref:Meziantou.Framework.Globalization.Locale.FirstDayOfWeek) and [MinimalDaysInFirstWeek](cref:Meziantou.Framework.Globalization.Locale.MinimalDaysInFirstWeek) give the weeks of a calendar. With a minimum of 4 days and Monday as the first day, the weeks are the ISO 8601 weeks.
- [Weekend](cref:Meziantou.Framework.Globalization.Locale.Weekend) lists the days of the weekend, which are not always Saturday and Sunday:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Locales.Tests/LocaleTests.cs;region=Locale_Weekend;format=md-fenced-code-block;dedent=true -->
```csharp
var saudiArabia = Locale.Get("ar-SA");
Assert.Equal([DayOfWeek.Friday, DayOfWeek.Saturday], saudiArabia.Weekend);
Assert.Equal(DayOfWeek.Sunday, saudiArabia.FirstDayOfWeek);
Assert.True(saudiArabia.IsRightToLeft);
```
<!-- endref -->

- [HourCycle](cref:Meziantou.Framework.Globalization.Locale.HourCycle) says whether the locale uses a 12-hour or a 24-hour clock.
- [Calendars](cref:Meziantou.Framework.Globalization.Locale.Calendars) lists the calendars of the region, the preferred one first, [NumberingSystem](cref:Meziantou.Framework.Globalization.Locale.NumberingSystem) gives the digits of the locale, and [TimeZones](cref:Meziantou.Framework.Globalization.Locale.TimeZones) lists the IANA time zones of the region:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Locales.Tests/LocaleTests.cs;region=Locale_Calendars;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal(["gregory"], Locale.Get("en-US").Calendars);
Assert.Equal(["gregory", "islamic-umalqura"], Locale.Get("ar-SA").Calendars);
Assert.Equal("arab", Locale.Get("ar-EG").NumberingSystem);
Assert.Equal(["Europe/Paris"], Locale.Get("fr-FR").TimeZones);
```
<!-- endref -->

- [IsRightToLeft](cref:Meziantou.Framework.Globalization.Locale.IsRightToLeft) says whether the text is written from right to left.

## Override a convention

The keywords of the Unicode extension of the tag (`-u-`) replace the conventions of the region: `fw` the first day of the week, `hc` the hour cycle, `ca` the calendar and `nu` the numbering system:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Locales.Tests/LocaleTests.cs;region=Locale_Keywords;format=md-fenced-code-block;dedent=true -->
```csharp
var locale = Locale.Get("en-US-u-fw-mon-hc-h23");
Assert.Equal(DayOfWeek.Monday, locale.FirstDayOfWeek);
Assert.Equal(HourCycle.H23, locale.HourCycle);
```
<!-- endref -->

`rg` takes the week, the weekend, the hour cycle and the calendars of another region. Its value is the region followed by `zzzz`, or one of its subdivisions (`gbeng` is England, and gives the conventions of the United Kingdom):

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Locales.Tests/LocaleTests.cs;region=Locale_RegionOverride;format=md-fenced-code-block;dedent=true -->
```csharp
// English texts with the conventions of the United Kingdom
var locale = Locale.Get("en-US-u-rg-gbzzzz");
Assert.Equal(DayOfWeek.Monday, locale.FirstDayOfWeek);
Assert.Equal(HourCycle.H23, locale.HourCycle);
```
<!-- endref -->

The values are used as follows:

- `sd` is the subdivision where the user is (`en-u-sd-gbeng`). Its region is used only when the tag has no region.
- `rg` and `sd` are ignored when their region is unknown (`en-US-u-rg-xxzzzz`). The subdivision itself is not checked.
- `ca-iso8601` also selects the ISO 8601 weeks: a minimum of 4 days, and Monday as the first day, unless `fw` or `rg` gives another one.

## Normalize a language tag

[Name](cref:Meziantou.Framework.Globalization.Locale.Name) is the canonical form of the tag: the case of each subtag is fixed, the deprecated codes are replaced (`iw` is `he`), and `_` is accepted as a separator. [Maximize](cref:Meziantou.Framework.Globalization.Locale.Maximize) adds the likely script and region, and [Minimize](cref:Meziantou.Framework.Globalization.Locale.Minimize) removes the subtags that `Maximize` would add back:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Locales.Tests/LocaleTests.cs;region=Locale_Tags;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal("zh-Hant-TW", Locale.Get("zh-TW").Maximize().Name);
Assert.Equal("zh-TW", Locale.Get("zh-Hant-TW").Minimize().Name);
Assert.Equal("he-IL", Locale.Get("iw_il").Name); // a deprecated code, "_" and any case
Assert.Equal("en-Latn-US", Locale.Get("en").Maximize().Name);
```
<!-- endref -->

`Get` throws an `ArgumentException` when the tag is not well-formed; use [TryGet](cref:Meziantou.Framework.Globalization.Locale.TryGet) to check a tag that a user typed.

## Data

The package contains the conventions of the regions, the likely subtags and the aliases of the CLDR, and the IANA time zone database for the time zones of the regions, about 200 KB in total.
