---
title: Getting started
description: Get a formatter for a locale or a culture, and know which data it uses.
---

## Install a package

Add the package of the feature you need to your project, for instance:

<InstallNuGetPackage Id="Meziantou.Framework.Globalization.Units" />

The examples of this documentation omit the `using` directives: they need `using Meziantou.Framework.Globalization;` and
`using System.Globalization;`. They check their results with assertions such as `Assert.Equal`, which show what each
call returns.

## Get a formatter

Every formatter has a static `Get` method that takes a locale and the options, and returns a formatter. A formatter is
immutable and thread-safe, and `Get` returns the same instance for the same arguments: you can call it every time you
format a value, or keep the formatter in a field. [Locale.Get](cref:Meziantou.Framework.Globalization.Locale.Get) is
not a formatter: it takes only a language tag and returns a new `Locale` on each call, also immutable and thread-safe.

<!-- ref:../../tests/Meziantou.Framework.Globalization.Units.Tests/UnitFormatterTests.cs;region=UnitFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var speed = UnitFormatter.Get("en", "kilometer-per-hour");
Assert.Equal("42.5 km/h", speed.Format(42.5));

var weight = UnitFormatter.Get("fr", "kilogram", UnitDisplay.Long);
Assert.Equal("1\u00A0kilogramme", weight.Format(1)); // a no-break space
Assert.Equal("3\u00A0kilogrammes", weight.Format(3));
```
<!-- endref -->

## Locales

The locale is a BCP 47 language tag, such as `fr`, `en-AU`, `zh-Hant-TW` or `ar-EG-u-nu-latn`. The case is ignored, and
`_` is accepted instead of `-`. Each `Get` method also has an overload that takes a `CultureInfo`: it uses the name of
the culture, so it works in the invariant globalization mode too.

The formatter uses the data of the locale, or of its nearest parent in the CLDR: `fr-FR` uses the data of `fr`. When no
locale matches, it uses the data of the root, `und`, which has no translations of its own. The `Locale`
property of the formatter tells which data it uses.

The numbers are written with the digits of the locale: the Arabic digits in `ar-EG`. The `nu` keyword of the language
tag selects other digits, when the CLDR has them:

<!-- ref:../../tests/Meziantou.Framework.Globalization.Units.Tests/UnitFormatterTests.cs;region=UnitFormatter_Locale;format=md-fenced-code-block;dedent=true -->
```csharp
// The data of the nearest locale of the CLDR
Assert.Equal("fr", UnitFormatter.Get("fr-FR", "meter").Locale);
Assert.Equal("und", UnitFormatter.Get("tlh", "meter").Locale);

// The digits of the locale, or of the "nu" keyword
Assert.Equal("arab", UnitFormatter.Get("ar-EG", "meter").NumberingSystem);
Assert.Equal("latn", UnitFormatter.Get("ar-EG-u-nu-latn", "meter").NumberingSystem);
```
<!-- endref -->

## The texts change with the CLDR

The CLDR changes texts in each version, and a new version of a package can use a newer CLDR. Keep this in mind:

- Do not parse the formatted texts, and do not store them to compare them later: format the value again instead.
- Snapshot tests of texts that come from these packages can fail after an update of the packages.
- Several formatters use special spaces: French puts a no-break space (U+00A0) or a narrow no-break space (U+202F)
  between a number and its unit, and before the group separators.
