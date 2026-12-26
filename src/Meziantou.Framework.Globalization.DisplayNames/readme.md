# Meziantou.Framework.Globalization.DisplayNames

`Meziantou.Framework.Globalization.DisplayNames` gives the names of languages, regions, scripts, currencies and calendars in any language ("Allemagne", "anglais britannique"), as `Intl.DisplayNames` does, with the data of the [Unicode CLDR](https://cldr.unicode.org/). The results do not depend on ICU or on the operating system.

<!-- ref:../../tests/Meziantou.Framework.Globalization.DisplayNames.Tests/DisplayNamesTests.cs;region=DisplayNames_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var names = DisplayNames.Get("fr");
Assert.Equal("Allemagne", names.GetRegionName("DE"));
Assert.Equal("anglais britannique", names.GetLanguageName("en-GB"));
Assert.Equal("cyrillique", names.GetScriptName("Cyrl"));
Assert.Equal("dollar des États-Unis", names.GetCurrencyName("USD"));
Assert.Equal("calendrier hébraïque", names.GetCalendarName("hebrew"));
```
<!-- endref -->
