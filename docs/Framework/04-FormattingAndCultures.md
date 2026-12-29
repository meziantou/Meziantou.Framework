---
title: Formatting and cultures
description: Format values with the invariant culture, run code with another culture, compare cultures, and write ordinals and country flags.
---

## Format with the invariant culture

`ToString()` uses the current culture: `1234.5` becomes `1234,5` in French. Values written to files, logs, URLs or protocols must be formatted the same way everywhere:

<!-- ref:../../tests/Meziantou.Framework.Tests/CultureInfoUtilitiesTests.cs;region=FormattableExtensions_ToStringInvariant;format=md-fenced-code-block;dedent=true -->
```csharp
// Numbers, dates and any IFormattable, formatted with the invariant culture
Assert.Equal("1234.5", 1234.5.ToStringInvariant());
Assert.Equal("1,234.50", 1234.5m.ToStringInvariant("N2"));
Assert.Equal("2024-03-15", new DateOnly(2024, 3, 15).ToStringInvariant("yyyy-MM-dd"));
Assert.Equal("00:30:00", TimeSpan.FromMinutes(30).ToStringInvariant());
```
<!-- endref -->

[ToStringInvariant](cref:Meziantou.Framework.NumberExtensions.ToStringInvariant) exists for the numeric types (`int`, `long`, `double`, `decimal`, `Half` and the others), for `DateTime`, `DateOnly` and `TimeOnly`, and for any `IFormattable`, with or without a format string.

## Append invariant values

<!-- ref:../../tests/Meziantou.Framework.Tests/StringBuilderExtensionsTests.cs;region=StringBuilderExtensions_AppendInvariant;format=md-fenced-code-block;dedent=true -->
```csharp
var sb = new StringBuilder();

// The values are formatted with the invariant culture, whatever the current culture
sb.AppendInvariant(1234.5).Append(' ');
sb.AppendInvariant($"{0.25:P0} of {1000:N0}").Append(' ');
sb.AppendFormatInvariant("{0:F2}", 3.14159);

Assert.Equal("1234.5 25 % of 1,000 3.14", sb.ToString());
```
<!-- endref -->

- [AppendInvariant](cref:Meziantou.Framework.StringBuilderExtensions.AppendInvariant) appends a number, a nullable number, an `IFormattable` or an object, formatted with the invariant culture.
- With an interpolated string, [AppendInvariant](cref:Meziantou.Framework.StringBuilderExtensions.AppendInvariant) formats every hole with the invariant culture.
- [AppendFormatInvariant](cref:Meziantou.Framework.StringBuilderExtensions.AppendFormatInvariant) is `AppendFormat` with the invariant culture.

## Run code with another culture

<!-- ref:../../tests/Meziantou.Framework.Tests/CultureInfoUtilitiesTests.cs;region=CultureInfoUtilities_UseCulture;format=md-fenced-code-block;dedent=true -->
```csharp
// Run code with another current culture, then restore the previous one
var formatted = CultureInfoUtilities.UseCulture("fr-FR", () => 1234.5.ToString("N1", CultureInfo.CurrentCulture));
Assert.Equal("1\u202f234,5", formatted);

// Compare cultures by language
var canadianFrench = CultureInfo.GetCultureInfo("fr-CA");
Assert.Equal("fr", canadianFrench.GetNeutralCulture().Name);
Assert.True(canadianFrench.NeutralEquals(CultureInfo.GetCultureInfo("fr-FR")));
```
<!-- endref -->

- [CultureInfoUtilities.UseCulture](cref:Meziantou.Framework.CultureInfoUtilities.UseCulture) sets the current culture and the current UI culture of the thread, runs the delegate, and restores the previous cultures, even when the delegate throws. It takes a culture or a culture name, and an `Action` or a `Func<T>`.
- The delegate is synchronous. With an `async` lambda, the cultures are restored at the first `await` that does not complete synchronously.
- [SetCurrentThreadCulture](cref:Meziantou.Framework.CultureInfoUtilities.SetCurrentThreadCulture) sets both cultures without restoring them.
- [GetCulture](cref:Meziantou.Framework.CultureInfoUtilities.GetCulture) returns a culture from its name or its LCID, or `null` when it does not exist. A number is always read as an LCID. The .NET runtime keeps each culture it creates until the process ends, and it creates one for many names that no culture has, such as `en-x-1`. When the name comes from someone else, compare it first with the names that the application supports.
- [GetNeutralCulture](cref:Meziantou.Framework.CultureInfoUtilities.GetNeutralCulture) returns the neutral culture (`fr` for `fr-CA`), and [NeutralEquals](cref:Meziantou.Framework.CultureInfoUtilities.NeutralEquals) tells whether two cultures share the same neutral culture.

Named cultures are not available when the application runs in invariant globalization mode.

## Ordinals

<!-- ref:../../tests/Meziantou.Framework.Tests/CultureInfoUtilitiesTests.cs;region=NumberExtensions_Ordinals;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal("1st", NumberExtensions.ToEnglishOrdinal(1, CultureInfo.InvariantCulture));
Assert.Equal("22nd", NumberExtensions.ToEnglishOrdinal(22, CultureInfo.InvariantCulture));
Assert.Equal("13th", NumberExtensions.ToEnglishOrdinal(13, CultureInfo.InvariantCulture));

Assert.Equal("1er", NumberExtensions.ToFrenchOrdinal(1, CultureInfo.InvariantCulture));
Assert.Equal("2e", NumberExtensions.ToFrenchOrdinal(2, CultureInfo.InvariantCulture));
```
<!-- endref -->

[ToEnglishOrdinal](cref:Meziantou.Framework.NumberExtensions.ToEnglishOrdinal) and [ToFrenchOrdinal](cref:Meziantou.Framework.NumberExtensions.ToFrenchOrdinal) add the English or French ordinal suffix to a positive number. Zero and negative numbers are returned without a suffix. The format provider formats the number; without it, the current culture is used.

## Country flags

<!-- ref:../../tests/Meziantou.Framework.Tests/CountryTests.cs;region=Country_GetUnicodeFlag;format=md-fenced-code-block;dedent=true -->
```csharp
var region = new RegionInfo("US");
string flag = Country.GetUnicodeFlag(region);
Assert.Equal("\U0001F1FA\U0001F1F8", flag); // US flag emoji

string flag2 = Country.GetUnicodeFlag("FR");
Assert.Equal("\U0001F1EB\U0001F1F7", flag2); // FR flag emoji
```
<!-- endref -->

[Country.GetUnicodeFlag](cref:Meziantou.Framework.Country.GetUnicodeFlag) returns the flag emoji of a country, from a `RegionInfo` or a two-letter ISO region code. The emoji is made of two regional indicator symbols: how it is displayed depends on the fonts of the system.

The region code must be made of two ASCII letters, uppercase or lowercase: `GetUnicodeFlag` throws an `ArgumentException` otherwise. This includes regions whose `TwoLetterISORegionName` is a numeric UN M.49 code, such as `419` for `es-419`. Use [Country.TryGetUnicodeFlag](cref:Meziantou.Framework.Country.TryGetUnicodeFlag) when the code comes from user input or from an arbitrary `RegionInfo`:

<!-- ref:../../tests/Meziantou.Framework.Tests/CountryTests.cs;region=Country_TryGetUnicodeFlag;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.True(Country.TryGetUnicodeFlag("FR", out var flag));
Assert.Equal("\U0001F1EB\U0001F1F7", flag); // FR flag emoji

// "419" (Latin America) is a numeric UN M.49 code, not a country code
Assert.False(Country.TryGetUnicodeFlag("419", out _));
```
<!-- endref -->
