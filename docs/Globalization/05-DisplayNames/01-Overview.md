---
title: Display names
description: Get the names of languages, regions, scripts, currencies and calendars in any language, as Intl.DisplayNames does.
---

`Meziantou.Framework.Globalization.DisplayNames` gives the names of languages, regions, scripts, currencies and calendars in any language: "Germany" is "Allemagne" in French and "Deutschland" in German. `CultureInfo.DisplayName` only gives the name in the language of the user interface, and `RegionInfo` does not know every region.

<InstallNuGetPackage Id="Meziantou.Framework.Globalization.DisplayNames" />

## Get a name

[DisplayNames.Get](cref:Meziantou.Framework.Globalization.DisplayNames.Get) gives the names in a locale:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.DisplayNames.Tests/DisplayNamesTests.cs;region=DisplayNames_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var names = DisplayNames.Get("fr");
Assert.Equal("Allemagne", names.GetRegionName("DE"));
Assert.Equal("anglais britannique", names.GetLanguageName("en-GB"));
Assert.Equal("cyrillique", names.GetScriptName("Cyrl"));
Assert.Equal("dollar des États-Unis", names.GetCurrencyName("USD"));
Assert.Equal("calendrier hébraïque", names.GetCalendarName("hebrew"));
```
<!-- endref -->

- [GetLanguageName](cref:Meziantou.Framework.Globalization.DisplayNames.GetLanguageName) takes a language tag, such as `en-GB` or `zh-Hant`, or a `CultureInfo`.
- [GetRegionName](cref:Meziantou.Framework.Globalization.DisplayNames.GetRegionName) takes a region code: two letters (`DE`) or three digits (`419`, Latin America).
- [GetScriptName](cref:Meziantou.Framework.Globalization.DisplayNames.GetScriptName) takes a script code of four letters (`Cyrl`).
- [GetCurrencyName](cref:Meziantou.Framework.Globalization.DisplayNames.GetCurrencyName) takes a currency code of three letters (`USD`), also of a currency that is no longer in use (`DEM`).
- [GetCalendarName](cref:Meziantou.Framework.Globalization.DisplayNames.GetCalendarName) takes a calendar of the CLDR (`gregorian`, `hebrew`, `islamic-civil`...).

The codes are not case-sensitive. The methods throw an `ArgumentException` when a code is not well-formed, such as a region code of three letters.

## Options

The [LanguageDisplay](cref:Meziantou.Framework.Globalization.LanguageDisplay) selects how a language with a region is named, and the [DisplayNameStyle](cref:Meziantou.Framework.Globalization.DisplayNameStyle) the length of the names:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.DisplayNames.Tests/DisplayNamesTests.cs;region=DisplayNames_Options;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal("British English", DisplayNames.Get("en").GetLanguageName("en-GB"));
Assert.Equal("English (United Kingdom)", DisplayNames.Get("en", languageDisplay: LanguageDisplay.Standard).GetLanguageName("en-GB"));
Assert.Equal("United Kingdom", DisplayNames.Get("en").GetRegionName("GB"));
Assert.Equal("UK", DisplayNames.Get("en", DisplayNameStyle.Short).GetRegionName("GB"));
```
<!-- endref -->

## Missing names

The methods return `null` when the CLDR has no name for the code, instead of returning the code: choose your own fallback.

<!-- ref:../../../tests/Meziantou.Framework.Globalization.DisplayNames.Tests/DisplayNamesTests.cs;region=DisplayNames_Missing;format=md-fenced-code-block;dedent=true -->
```csharp
var names = DisplayNames.Get("en");
Assert.Null(names.GetRegionName("XY"));
Assert.Null(names.GetLanguageName("en-XY"));
Assert.Equal("XY", names.GetRegionName("XY") ?? "XY");
```
<!-- endref -->

The names take about 4 MB of data, of which the currencies are 0.9 MB. The package does not contain the symbols of the currencies.
