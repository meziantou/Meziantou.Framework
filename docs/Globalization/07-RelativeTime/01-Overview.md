---
title: Relative time
description: Format relative times such as "in 3 days", "yesterday" or "il y a 2 heures", as Intl.RelativeTimeFormat does.
---

`Meziantou.Framework.Globalization.RelativeTime` formats a number of units before or after now, in hundreds of locales: "in 3 days", "1 day ago", "hier", "il y a 2 heures".

<InstallNuGetPackage Id="Meziantou.Framework.Globalization.RelativeTime" />

## Format a relative time

[RelativeTimeFormatter.Get](cref:Meziantou.Framework.Globalization.RelativeTimeFormatter.Get) gives the formatter of a locale, and [Format](cref:Meziantou.Framework.Globalization.RelativeTimeFormatter.Format) formats a number of [RelativeTimeUnit](cref:Meziantou.Framework.Globalization.RelativeTimeUnit): a negative number is in the past, a positive number or zero in the future.

<!-- ref:../../../tests/Meziantou.Framework.Globalization.RelativeTime.Tests/RelativeTimeFormatterTests.cs;region=RelativeTimeFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var formatter = RelativeTimeFormatter.Get("en");
Assert.Equal("in 3 days", formatter.Format(3, RelativeTimeUnit.Day));
Assert.Equal("1 day ago", formatter.Format(-1, RelativeTimeUnit.Day));

var words = RelativeTimeFormatter.Get("fr", numeric: RelativeTimeNumeric.Auto);
Assert.Equal("hier", words.Format(-1, RelativeTimeUnit.Day));
Assert.Equal("il y a 2 heures", words.Format(-2, RelativeTimeUnit.Hour));
```
<!-- endref -->

With [RelativeTimeNumeric.Auto](cref:Meziantou.Framework.Globalization.RelativeTimeNumeric.Auto), the formatter uses the words of the language when it has some, such as "yesterday", "now" or "next year". By default it always writes a number: "1 day ago".

The [RelativeTimeStyle](cref:Meziantou.Framework.Globalization.RelativeTimeStyle) selects the length of the names of the units:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.RelativeTime.Tests/RelativeTimeFormatterTests.cs;region=RelativeTimeFormatter_Styles;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal("in 3 months", RelativeTimeFormatter.Get("en").Format(3, RelativeTimeUnit.Month));
Assert.Equal("in 3 mo.", RelativeTimeFormatter.Get("en", RelativeTimeStyle.Short).Format(3, RelativeTimeUnit.Month));
Assert.Equal("in 3mo", RelativeTimeFormatter.Get("en", RelativeTimeStyle.Narrow).Format(3, RelativeTimeUnit.Month));
```
<!-- endref -->

## Format a date

[Format](cref:Meziantou.Framework.Globalization.RelativeTimeFormatter.Format) also takes a date, the time between two dates, or a `TimeSpan` from now, and chooses the unit itself: the largest one that fits in the time. Create the formatter with [RelativeTimeNumeric.Auto](cref:Meziantou.Framework.Globalization.RelativeTimeNumeric.Auto) to get "now", "yesterday" or "next year" instead of "in 0 seconds", "1 day ago" or "in 1 year". The current time comes from a `TimeProvider`, `TimeProvider.System` by default, so a test can set it:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.RelativeTime.Tests/RelativeTimeFormatterTests.cs;region=RelativeTimeFormatter_Dates;format=md-fenced-code-block;dedent=true -->
```csharp
var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero));
var formatter = RelativeTimeFormatter.Get("en", numeric: RelativeTimeNumeric.Auto);
Assert.Equal("now", formatter.Format(timeProvider.GetUtcNow(), timeProvider));
Assert.Equal("5 minutes ago", formatter.Format(new DateTimeOffset(2026, 12, 19, 11, 55, 0, TimeSpan.Zero), timeProvider));
Assert.Equal("yesterday", formatter.Format(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero), timeProvider));
Assert.Equal("in 3 weeks", formatter.Format(new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.Zero), timeProvider));

// The time between two dates, or a time from now
Assert.Equal("next year", formatter.Format(new DateTimeOffset(2028, 3, 1, 0, 0, 0, TimeSpan.Zero), relativeTo: new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero)));
Assert.Equal("il y a 2 heures", RelativeTimeFormatter.Get("fr", numeric: RelativeTimeNumeric.Auto).Format(TimeSpan.FromHours(-2)));
```
<!-- endref -->

The unit is seconds under a minute, then minutes, hours, days under a week, weeks under a month, months under a year, and years. The number is the count of whole units, so 1 hour and 59 minutes is "1 hour ago". A month is a twelfth of the average Gregorian year (365.2425 days), and the days are counted in elapsed time, not in calendar days: 23 hours before 9 AM is "23 hours ago", not "yesterday".

To choose the unit or round the number yourself, compute the number of units and format it with [Format](cref:Meziantou.Framework.Globalization.RelativeTimeFormatter.Format) and a [RelativeTimeUnit](cref:Meziantou.Framework.Globalization.RelativeTimeUnit). The `Meziantou.Framework.RelativeDate` package formats dates too, with its own texts in 15 languages: see [RelativeDate](../../RelativeDate/01-Introduction.md).

## Get the patterns

[GetPattern](cref:Meziantou.Framework.Globalization.RelativeTimeFormatter.GetPattern) gives the text of a unit before or after now in a plural form, for the code that formats the numbers itself, and [GetPhrase](cref:Meziantou.Framework.Globalization.RelativeTimeFormatter.GetPhrase) the words that the language has for a number of units:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.RelativeTime.Tests/RelativeTimeFormatterTests.cs;region=RelativeTimeFormatter_Patterns;format=md-fenced-code-block;dedent=true -->
```csharp
var formatter = RelativeTimeFormatter.Get("en");
Assert.Equal("in {0} day", formatter.GetPattern(RelativeTimeUnit.Day, RelativeTimeTense.Future, PluralCategory.One));
Assert.Equal("{0} days ago", formatter.GetPattern(RelativeTimeUnit.Day, RelativeTimeTense.Past, PluralCategory.Other));

// The words that RelativeTimeNumeric.Auto uses instead of a number
Assert.Equal("yesterday", formatter.GetPhrase(-1, RelativeTimeUnit.Day));
Assert.Null(formatter.GetPhrase(-5, RelativeTimeUnit.Day));
```
<!-- endref -->

`{0}` is the place of the number, without its sign: the [RelativeTimeTense](cref:Meziantou.Framework.Globalization.RelativeTimeTense) gives the direction. [PluralRules](cref:Meziantou.Framework.Globalization.PluralRules) gives the forms of a language and the one of a number: see [Selecting a form](../03-PluralRules/02-SelectingAForm.md). A form that the language does not have gives the pattern of `Other`, and a pattern has no `{0}` when the language writes the form without a number.
