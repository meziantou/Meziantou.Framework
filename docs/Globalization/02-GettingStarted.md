---
title: Getting started
description: Get a formatter for a locale or a culture, and know which data it uses.
---

## Install a package

Add the package of the feature you need to your project, for instance:

<InstallNuGetPackage Id="Meziantou.Framework.Globalization.Units" />

The examples of this documentation omit the `using` directives: they need `using Meziantou.Framework.Globalization;` and `using System.Globalization;`. They check their results with assertions such as `Assert.Equal`, which show what each call returns.

## Get a formatter

Every formatter has a static `Get` method that takes a locale and the options, and returns a formatter. A formatter is immutable and thread-safe, and `Get` keeps the last formatters in memory: you can call it every time you format a value, or keep the formatter in a field. A call with a locale and options used recently allocates nothing. [Locale.Get](cref:Meziantou.Framework.Globalization.Locale.Get) is not a formatter: it takes only a language tag and returns a new `Locale` on each call, also immutable and thread-safe.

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

The locale is a BCP 47 language tag, such as `fr`, `en-AU`, `zh-Hant-TW` or `ar-EG-u-nu-latn`. The case is ignored, `_` is accepted instead of `-`, and the deprecated codes are replaced: `iw` is `he`, and `en-UK` is `en-GB`. Each `Get` method also has an overload that takes a `CultureInfo`: it uses the name of the culture, so it works in the invariant globalization mode too.

The formatter uses the data of the locale, or of its nearest parent in the CLDR: `fr-FR` uses the data of `fr`. The usual script of a region changes nothing: `en-Latn-GB` is `en-GB`. The Nastaliq style of the Arabic script uses the data of the Arabic script: `ur-Aran-PK`, a culture of macOS, uses `ur`. The data of another script is never used: the CLDR data of the packages has Punjabi in the Gurmukhi script only, so `pa-PK`, which is written in the Arabic script, uses the root. When no locale matches, it uses the data of the root, `und`, which has no translations of its own. The `Locale` property of the formatter tells which data it uses.

The numbers are written with the digits of the locale: the Arabic digits in `ar-EG`. The `nu` keyword of the language tag selects other digits, when the CLDR has them:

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

## Locales chosen by the users

The locale, the time zone and the digits can come from the users of your application, such as an `Accept-Language` header or a setting of their profile. The memory of the formatters has a limit, whatever these values. The formatters of dates, units, compact numbers, durations and relative times each keep at most 512 instances in memory, a few megabytes, and create the other ones again when you need them: do not rely on `Get` returning the same instance for the same arguments. The formatters of lists, the display names and the plural rules have one instance for each locale of the CLDR and options. The time to read a language tag is proportional to its length, which has no limit: check the length of the text first when it can be very long.

## The texts change with the CLDR

The CLDR changes texts in each version, and a new version of a package can use a newer CLDR. Keep this in mind:

- Do not parse the formatted texts, and do not store them to compare them later: format the value again instead.
- Snapshot tests of texts that come from these packages can fail after an update of the packages.
- Several formatters use special spaces: French puts a no-break space (U+00A0) or a narrow no-break space (U+202F) between a number and its unit, and before the group separators.
