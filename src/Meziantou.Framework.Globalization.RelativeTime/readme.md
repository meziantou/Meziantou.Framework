# Meziantou.Framework.Globalization.RelativeTime

`Meziantou.Framework.Globalization.RelativeTime` formats relative times ("in 3 days", "yesterday", "il y a 2 heures") in hundreds of locales, as `Intl.RelativeTimeFormat` does, with the data of the [Unicode CLDR](https://cldr.unicode.org/). The results do not depend on ICU or on the operating system.

<!-- ref:../../tests/Meziantou.Framework.Globalization.RelativeTime.Tests/RelativeTimeFormatterTests.cs;region=RelativeTimeFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var formatter = RelativeTimeFormatter.Get("en");
Assert.Equal("in 3 days", formatter.Format(3, RelativeTimeUnit.Day));
Assert.Equal("1 day ago", formatter.Format(-1, RelativeTimeUnit.Day));

var words = RelativeTimeFormatter.Get("fr", numeric: RelativeTimeNumeric.Auto);
Assert.Equal("hier", words.Format(-1, RelativeTimeUnit.Day));
Assert.Equal("il y a 2 heures", words.Format(-2, RelativeTimeUnit.Hour));
```
<!-- endref -->
