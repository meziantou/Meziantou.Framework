---
title: Locales and categories
description: Which rules a locale or a culture uses, and the plural forms to translate in each language.
---

## The rules of a locale

[PluralRules.Get](cref:Meziantou.Framework.Globalization.PluralRules.Get) takes a language tag, such as `fr`, `pt-PT` or `zh-Hant-TW`, or a `CultureInfo`. The case does not matter, and `_` is accepted as a separator.

Most rules are the ones of a language. The last subtags are removed until a locale with rules is found: `fr-CA` uses the rules of `fr`. A few locales have their own rules, such as `pt-PT`, which differs from `pt`. A deprecated code has the rules of the code that replaces it: `iw` has the rules of `he`. [Locale](cref:Meziantou.Framework.Globalization.PluralRules.Locale) is the name of the rules that were found.

An unknown language does not throw: its rules are named `und`, and every number is `Other`. The invariant culture has no language, so it has the same rules. Pass `en` when the texts of your neutral resources are in English.

Use the language of the **text**, which is often `CultureInfo.CurrentUICulture`. When a translation is missing and you display the English text instead, use the rules of English.

The rules are created once and cached. A [PluralRules](cref:Meziantou.Framework.Globalization.PluralRules) is immutable and can be used by several threads.

## The categories of a language

[Categories](cref:Meziantou.Framework.Globalization.PluralRules.Categories) lists the forms a language uses. A test can use it to check that the resource files have a text for each one:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.PluralRules.Tests/PluralRulesTests.cs;region=PluralRules_Categories;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal([PluralCategory.One, PluralCategory.Other], PluralRules.Get("en").Categories);
Assert.Equal([PluralCategory.One, PluralCategory.Few, PluralCategory.Many, PluralCategory.Other], PluralRules.Get("ru").Categories);
Assert.Equal([PluralCategory.Other], PluralRules.Get("ja").Categories);
```
<!-- endref -->

Some categories only apply to some numbers. In Polish and in Russian, `Other` is the form of the fractions, such as 1.5, and no integer uses it. In French, `Many` is the form of the millions ("1 million de fichiers").
