---
title: Compact numbers
description: Format large numbers in a short form, such as "1.2K" or "15 million".
---

[CompactNumberFormatter.Get](cref:Meziantou.Framework.Globalization.CompactNumberFormatter.Get) gives the formatter of a
locale, and [Format](cref:Meziantou.Framework.Globalization.CompactNumberFormatter.Format) formats a number with the
magnitude of the language:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Units.Tests/CompactNumberFormatterTests.cs;region=CompactNumberFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var formatter = CompactNumberFormatter.Get("en");
Assert.Equal("1.2K", formatter.Format(1234));
Assert.Equal("15M", formatter.Format(15_300_000));

var german = CompactNumberFormatter.Get("de", CompactDisplay.Long);
Assert.Equal("1,2 Millionen", german.Format(1_234_567));
```
<!-- endref -->

- The [CompactDisplay](cref:Meziantou.Framework.Globalization.CompactDisplay) selects `Short` symbols ("1.2K") or
  `Long` words ("1.2 thousand").
- The magnitudes depend on the language: Japanese and Chinese group by ten thousands, Hindi uses lakhs and crores.
- By default, the number has 2 significant digits, and the integers below 100 keep all their digits.
  [NumberDigits](cref:Meziantou.Framework.Globalization.NumberDigits) changes it.
- A number below 10,000 has no group separator: Japanese writes "1000", because its first magnitude is ten thousand.

The plural form of a compact number is not the one of the number: in French, "1,2 million" takes the form `Many`. See
[Selecting a form](../03-PluralRules/02-SelectingAForm.md#decimal-numbers) to select it.
