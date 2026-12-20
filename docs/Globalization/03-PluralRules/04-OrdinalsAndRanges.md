---
title: Ordinals and ranges
description: Select the form of a position, such as "3rd", and of a range, such as "1–3 days".
---

## Ordinals

The positions in a sequence have their own rules: pass [PluralRuleType.Ordinal](cref:Meziantou.Framework.Globalization.PluralRuleType.Ordinal) to [PluralRules.Get](cref:Meziantou.Framework.Globalization.PluralRules.Get).

<!-- ref:../../../tests/Meziantou.Framework.Globalization.PluralRules.Tests/PluralRulesTests.cs;region=PluralRules_Ordinal;format=md-fenced-code-block;dedent=true -->
```csharp
var rules = PluralRules.Get("en", PluralRuleType.Ordinal);

Assert.Equal("1st", Format(1));
Assert.Equal("2nd", Format(2));
Assert.Equal("3rd", Format(3));
Assert.Equal("11th", Format(11));
Assert.Equal("21st", Format(21));

string Format(int position) => rules.Select(position) switch
{
    PluralCategory.One => $"{position}st",
    PluralCategory.Two => $"{position}nd",
    PluralCategory.Few => $"{position}rd",
    _ => $"{position}th",
};
```
<!-- endref -->

The categories do not say what to write: the suffixes are part of the translation. In many languages, all the positions have the same form and the only category is `Other`.

## Ranges

The form of a range depends on the forms of its two numbers. Select each one, then call [SelectRange](cref:Meziantou.Framework.Globalization.PluralRules.SelectRange):

<!-- ref:../../../tests/Meziantou.Framework.Globalization.PluralRules.Tests/PluralRulesTests.cs;region=PluralRules_Range;format=md-fenced-code-block;dedent=true -->
```csharp
// "0–1 jour", "1–3 jours"
var rules = PluralRules.Get("fr");
Assert.Equal(PluralCategory.One, rules.SelectRange(rules.Select(0), rules.Select(1)));
Assert.Equal(PluralCategory.Other, rules.SelectRange(rules.Select(1), rules.Select(3)));
```
<!-- endref -->

The CLDR does not have data for every language. Without data, the form of the range is the one of its end, as the Unicode standard specifies. [TrySelectRange](cref:Meziantou.Framework.Globalization.PluralRules.TrySelectRange) returns `false` in this case, so you can choose another form. The data is about quantities, and the rules of the positions use the same.
