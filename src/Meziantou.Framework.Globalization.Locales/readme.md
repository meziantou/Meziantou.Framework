# Meziantou.Framework.Globalization.Locales

`Meziantou.Framework.Globalization.Locales` gives the conventions of a locale, as `Intl.Locale` does: the first day of the week, the weekend, the hour cycle, the calendars, the numbering system, the time zones of its region and the direction of its text. It also gives the canonical, maximized and minimized forms of a language tag. The data comes from the [Unicode CLDR](https://cldr.unicode.org/): the results do not depend on ICU or on the operating system.

<!-- ref:../../tests/Meziantou.Framework.Globalization.Locales.Tests/LocaleTests.cs;region=Locale_Usage;format=md-fenced-code-block;dedent=true -->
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

<!-- ref:../../tests/Meziantou.Framework.Globalization.Locales.Tests/LocaleTests.cs;region=Locale_Tags;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal("zh-Hant-TW", Locale.Get("zh-TW").Maximize().Name);
Assert.Equal("zh-TW", Locale.Get("zh-Hant-TW").Minimize().Name);
Assert.Equal("he-IL", Locale.Get("iw_il").Name); // a deprecated code, "_" and any case
Assert.Equal("en-Latn-US", Locale.Get("en").Maximize().Name);
```
<!-- endref -->
