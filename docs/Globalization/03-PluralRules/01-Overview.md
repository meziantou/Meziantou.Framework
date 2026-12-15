---
title: Plural rules
description: Select the plural form of a number in more than 200 languages, for quantities, positions and ranges.
---

`Meziantou.Framework.Globalization.PluralRules` tells which form of a text goes with a number, in more than 200 languages. English has two forms
("1 file", "2 files"), but Polish has "1 plik", "2 pliki", "5 plików" and "22 pliki", and Japanese has a single form. A
test such as `count == 1` only works in some languages.

## What you can do with it

- **Select the form of a quantity**, an integer or a decimal number. See [Selecting a form](02-SelectingAForm.md).
- **Select the form of a position**, such as "1st", "2nd" and "3rd". See
  [Ordinals and ranges](04-OrdinalsAndRanges.md).
- **Select the form of a range**, such as "1–3 days". See [Ordinals and ranges](04-OrdinalsAndRanges.md#ranges).
- **Know the forms a language needs**, to check that a translation is complete. See
  [Locales and categories](03-LocalesAndCategories.md#the-categories-of-a-language).

The package selects a form. It contains no translations, and it does not format the number: you provide the texts.

## Where the rules come from

The rules are the ones of the [Unicode CLDR](https://cldr.unicode.org/index/cldr-spec/plural-rules), which are included in the package. The
results do not depend on the operating system, on the version of ICU, or on the invariant globalization mode.
[PluralRules.CldrVersion](cref:Meziantou.Framework.Globalization.PluralRules.CldrVersion) is the version of the data. A new version of the package
can have the rules of a newer CLDR, which sometimes adds a category to a language.

## Install the package

Add the `Meziantou.Framework.Globalization.PluralRules` package to your project:

<InstallNuGetPackage Id="Meziantou.Framework.Globalization.PluralRules" />

The examples omit the `using` directives: they need `using Meziantou.Framework.Globalization;` and
`using System.Globalization;`. They check their results with assertions such as `Assert.Equal`, which show what each
call returns.
