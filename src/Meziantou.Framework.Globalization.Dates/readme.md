# Meziantou.Framework.Globalization.Dates

`Meziantou.Framework.Globalization.Dates` formats dates and times from the fields to display, as `Intl.DateTimeFormat` does: the locale chooses the order of the fields, their separators and the words around them ("Jan 3, 2026", "3 janv. 2026"). It also formats date ranges ("Jan 3 – 5, 2026") and time zone names ("Central European Summer Time"). The data comes from the [Unicode CLDR](https://cldr.unicode.org/) and the [IANA time zone database](https://www.iana.org/time-zones): the results do not depend on ICU or on the operating system.

<!-- ref:../../tests/Meziantou.Framework.Globalization.Dates.Tests/DateTimeFormatterTests.cs;region=DateTimeFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var date = new DateTimeOffset(2026, 1, 3, 13, 5, 0, TimeSpan.Zero);

var formatter = DateTimeFormatter.Get("en-US", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium });
Assert.Equal("Jan 3, 2026", formatter.Format(date));

var french = DateTimeFormatter.Get("fr", new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium });
Assert.Equal("3 janv. 2026", french.Format(date));
```
<!-- endref -->

<!-- ref:../../tests/Meziantou.Framework.Globalization.Dates.Tests/DateTimeFormatterTests.cs;region=DateTimeFormatter_Fields;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new DateTimeFormatOptions { Weekday = DateTimeTextWidth.Long, Month = MonthDisplay.Long, Day = DateTimeNumericDisplay.Numeric };
var date = new DateOnly(2026, 1, 3);
Assert.Equal("Saturday, January 3", DateTimeFormatter.Get("en", options).Format(date));
Assert.Equal("samedi 3 janvier", DateTimeFormatter.Get("fr", options).Format(date));
Assert.Equal("1月3日土曜日", DateTimeFormatter.Get("ja", options).Format(date));
```
<!-- endref -->
