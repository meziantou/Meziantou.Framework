---
title: Relative time
description: Format relative times such as "in 3 days", "yesterday" or "il y a 2 heures", as Intl.RelativeTimeFormat does.
---

`Meziantou.Framework.Globalization.RelativeTime` formats a number of units before or after now, in hundreds of locales: "in 3 days", "1 day ago", "hier", "il y a 2 heures".

<InstallNuGetPackage Id="Meziantou.Framework.Globalization.RelativeTime" />

## Format a relative time

[RelativeTimeFormatter.Get](cref:Meziantou.Framework.Globalization.RelativeTimeFormatter.Get) gives the formatter of a
locale, and [Format](cref:Meziantou.Framework.Globalization.RelativeTimeFormatter.Format) formats a number of
[RelativeTimeUnit](cref:Meziantou.Framework.Globalization.RelativeTimeUnit): a negative number is in the past, a
positive number or zero in the future.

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

With [RelativeTimeNumeric.Auto](cref:Meziantou.Framework.Globalization.RelativeTimeNumeric.Auto), the formatter uses
the words of the language when it has some, such as "yesterday", "now" or "next year". By default it always writes a
number: "1 day ago".

The [RelativeTimeStyle](cref:Meziantou.Framework.Globalization.RelativeTimeStyle) selects the length of the names of
the units:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.RelativeTime.Tests/RelativeTimeFormatterTests.cs;region=RelativeTimeFormatter_Styles;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal("in 3 months", RelativeTimeFormatter.Get("en").Format(3, RelativeTimeUnit.Month));
Assert.Equal("in 3 mo.", RelativeTimeFormatter.Get("en", RelativeTimeStyle.Short).Format(3, RelativeTimeUnit.Month));
Assert.Equal("in 3mo", RelativeTimeFormatter.Get("en", RelativeTimeStyle.Narrow).Format(3, RelativeTimeUnit.Month));
```
<!-- endref -->

## Choose the unit

The formatter formats the number it receives: it does not compute the time between two dates, and it does not choose the
unit. To display "3 hours ago" from two dates, compute the difference and choose the unit yourself. The
`Meziantou.Framework.RelativeDate` package does both, with its own texts in 15 languages: see
[RelativeDate](../../RelativeDate/01-Introduction.md).
