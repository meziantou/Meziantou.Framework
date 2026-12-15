---
title: Selecting a form
description: Select the plural form of a number, display the matching text, and handle decimal numbers.
---

## Select the form of a number

[PluralRules.Get](cref:Meziantou.Framework.Globalization.PluralRules.Get) gives the rules of a language, and [Select](cref:Meziantou.Framework.Globalization.PluralRules.Select) the
[PluralCategory](cref:Meziantou.Framework.Globalization.PluralCategory) of a number:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.PluralRules.Tests/PluralRulesTests.cs;region=PluralRules_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var rules = PluralRules.Get("pl");

// "1 plik", "3 pliki", "5 plików", "22 pliki"
Assert.Equal(PluralCategory.One, rules.Select(1));
Assert.Equal(PluralCategory.Few, rules.Select(3));
Assert.Equal(PluralCategory.Many, rules.Select(5));
Assert.Equal(PluralCategory.Few, rules.Select(22));
```
<!-- endref -->

A category is the name of a form, not a quantity. In Russian, `One` is the form of 1, 21 and 31; in French, the form of 0
and 1. Always go through the rules instead of comparing the number with 1.

## Display the text

Write one text per category, and use the category of the number to choose it. The texts often come from resource files,
with the category in the name of the resource, such as `Files_One` and `Files_Other`:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.PluralRules.Tests/PluralRulesTests.cs;region=PluralRules_SelectText;format=md-fenced-code-block;dedent=true -->
```csharp
var texts = new Dictionary<PluralCategory, string>
{
    [PluralCategory.One] = "{0} plik",
    [PluralCategory.Few] = "{0} pliki",
    [PluralCategory.Many] = "{0} plików",
    [PluralCategory.Other] = "{0} pliku",
};

Assert.Equal("22 pliki", Format(22));
Assert.Equal("25 plików", Format(25));

string Format(int count)
{
    var category = PluralRules.Get("pl").Select(count);
    return string.Format(CultureInfo.InvariantCulture, texts[category], count);
}
```
<!-- endref -->

Every language has the category `Other`: use its text when the one of another category is missing.

## Decimal numbers

The digits you display change the form, even when the value is the same. A `decimal` keeps its trailing zeros, so round it
to the digits you display before you select the form:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.PluralRules.Tests/PluralRulesTests.cs;region=PluralRules_Decimal;format=md-fenced-code-block;dedent=true -->
```csharp
var rules = PluralRules.Get("en");

// "1 day", but "1.0 days" and "1.5 days"
Assert.Equal(PluralCategory.One, rules.Select(1m));
Assert.Equal(PluralCategory.Other, rules.Select(1.0m));
Assert.Equal(PluralCategory.Other, rules.Select(1.5m));
```
<!-- endref -->

There is no overload for `double`, which does not know how many digits are displayed. Format the number, with the
invariant culture and without group separators, and parse the result with
[PluralOperands.Parse](cref:Meziantou.Framework.Globalization.PluralOperands.Parse). It also reads the numbers in a compact notation: "1.2 million" is
`1.2c6`, where the number after `c` is the power of ten.

<!-- ref:../../../tests/Meziantou.Framework.Globalization.PluralRules.Tests/PluralRulesTests.cs;region=PluralRules_DisplayedText;format=md-fenced-code-block;dedent=true -->
```csharp
// The number, with the digits that are displayed
var text = 1.04.ToString("F1", CultureInfo.InvariantCulture);
Assert.Equal("1.0", text);
Assert.Equal(PluralCategory.Other, PluralRules.Get("en").Select(PluralOperands.Parse(text)));

// "1,2 million de fichiers", but "1 200 000 fichiers"
var french = PluralRules.Get("fr");
Assert.Equal(PluralCategory.Many, french.Select(PluralOperands.Parse("1.2c6")));
Assert.Equal(PluralCategory.Other, french.Select(1_200_000));
```
<!-- endref -->

[PluralOperands.TryParse](cref:Meziantou.Framework.Globalization.PluralOperands.TryParse) returns `false` instead of throwing a `FormatException` when
the text is not a number in this format.

## Next steps

- [Locales and categories](03-LocalesAndCategories.md): which rules a locale uses, and the forms to translate.
- [Ordinals and ranges](04-OrdinalsAndRanges.md): "3rd" and "1–3 days".
