---
title: Measures
description: Format a number with a unit, such as a speed, a weight, a size or a temperature.
---

## Format a measure

[UnitFormatter.Get](cref:Meziantou.Framework.Globalization.UnitFormatter.Get) gives the formatter of a unit in a locale, and [Format](cref:Meziantou.Framework.Globalization.UnitFormatter.Format) formats a number:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Units.Tests/UnitFormatterTests.cs;region=UnitFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var speed = UnitFormatter.Get("en", "kilometer-per-hour");
Assert.Equal("42.5 km/h", speed.Format(42.5));

var weight = UnitFormatter.Get("fr", "kilogram", UnitDisplay.Long);
Assert.Equal("1\u00A0kilogramme", weight.Format(1)); // a no-break space
Assert.Equal("3\u00A0kilogrammes", weight.Format(3));
```
<!-- endref -->

The name of the unit takes the plural form of the number, which [Plural rules](../03-PluralRules/01-Overview.md) explains:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Units.Tests/UnitFormatterTests.cs;region=UnitFormatter_PluralForms;format=md-fenced-code-block;dedent=true -->
```csharp
var days = UnitFormatter.Get("ru", "day", UnitDisplay.Long);
Assert.Equal("1 день", days.Format(1));
Assert.Equal("3 дня", days.Format(3));
Assert.Equal("5 дней", days.Format(5));
Assert.Equal("1,5 дня", days.Format(1.5));
```
<!-- endref -->

## Units

The units are the ones of `Intl.NumberFormat`, such as `meter`, `kilogram`, `celsius`, `byte` or `hour`: [UnitFormatter.SupportedUnits](cref:Meziantou.Framework.Globalization.UnitFormatter.SupportedUnits) lists them. Join two units with `-per-` to make a ratio: `kilometer-per-hour`, `liter-per-kilometer`. `Get` throws an `ArgumentException` for another unit.

The [UnitDisplay](cref:Meziantou.Framework.Globalization.UnitDisplay) selects the length of the name: `Short` (the default, "16 km/h"), `Long` ("16 kilometers per hour") or `Narrow` ("16km/h"). The percent is a unit too, whose long name is a word:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Units.Tests/UnitFormatterTests.cs;region=UnitFormatter_Percent;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal("5%", UnitFormatter.Get("en", "percent").Format(5));
Assert.Equal("5 percent", UnitFormatter.Get("en", "percent", UnitDisplay.Long).Format(5));
Assert.Equal("1–2 percent", UnitFormatter.Get("en", "percent", UnitDisplay.Long).FormatRange(1, 2));
```
<!-- endref -->

## Digits and ranges

By default, a number has up to 3 fraction digits. [NumberDigits](cref:Meziantou.Framework.Globalization.NumberDigits) sets the digits, and [FormatRange](cref:Meziantou.Framework.Globalization.UnitFormatter.FormatRange) formats two numbers with one unit:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Units.Tests/UnitFormatterTests.cs;region=UnitFormatter_Digits;format=md-fenced-code-block;dedent=true -->
```csharp
var size = UnitFormatter.Get("en", "megabyte", digits: new NumberDigits { MaximumFractionDigits = 1 });
Assert.Equal("1.3 MB", size.Format(1.25));
Assert.Equal("1,234.6 MB", size.Format(1234.56m));

var distance = UnitFormatter.Get("en", "kilometer");
Assert.Equal("3–5 km", distance.FormatRange(3, 5));
```
<!-- endref -->

The numbers are rounded half away from zero. When the significant digits are set, they take precedence over the fraction digits. A `double` is formatted from its shortest representation: 0.1 is "0.1".

## Get the patterns

[GetPattern](cref:Meziantou.Framework.Globalization.UnitFormatter.GetPattern) gives the text of the unit in a plural form, for the code that formats the numbers itself. `{0}` is the place of the number:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Units.Tests/UnitFormatterTests.cs;region=UnitFormatter_Patterns;format=md-fenced-code-block;dedent=true -->
```csharp
var days = UnitFormatter.Get("ru", "day", UnitDisplay.Long);
Assert.Equal("{0} день", days.GetPattern(PluralCategory.One));
Assert.Equal("{0} дня", days.GetPattern(PluralCategory.Few));
Assert.Equal("{0} дней", days.GetPattern(PluralCategory.Many));
```
<!-- endref -->

[PluralRules](cref:Meziantou.Framework.Globalization.PluralRules) gives the forms of a language and the one of a number: see [Selecting a form](../03-PluralRules/02-SelectingAForm.md). A form that the language does not have gives the pattern of `Other`. A pattern has no `{0}` when the language writes the form without a number: Arabic has a word for two days. A negative number has its minus sign in the place of `{0}`, except with the symbol of the percent: the place of the sign then depends on the language ("-%5" in Turkish), so use `Format` for the negative percentages.
