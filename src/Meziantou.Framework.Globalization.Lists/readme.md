# Meziantou.Framework.Globalization.Lists

`Meziantou.Framework.Globalization.Lists` joins items into a list with the conjunctions and the punctuation of a language ("apples, pears, and plums", "pommes, poires ou prunes"), as `Intl.ListFormat` does, with the data of the [Unicode CLDR](https://cldr.unicode.org/). The results do not depend on ICU or on the operating system.

<!-- ref:../../tests/Meziantou.Framework.Globalization.Lists.Tests/ListFormatterTests.cs;region=ListFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var formatter = ListFormatter.Get("en");
Assert.Equal("apples, pears, and plums", formatter.Format("apples", "pears", "plums"));

var french = ListFormatter.Get("fr", ListType.Disjunction);
Assert.Equal("pommes, poires ou prunes", french.Format("pommes", "poires", "prunes"));
```
<!-- endref -->
