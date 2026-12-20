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

It also formats a date, the time between two dates or a `TimeSpan`, in the largest unit that fits in the time:

<!-- ref:../../tests/Meziantou.Framework.Globalization.RelativeTime.Tests/RelativeTimeFormatterTests.cs;region=RelativeTimeFormatter_Dates;format=md-fenced-code-block;dedent=true -->
```csharp
var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero));
var formatter = RelativeTimeFormatter.Get("en", numeric: RelativeTimeNumeric.Auto);
Assert.Equal("now", formatter.Format(timeProvider.GetUtcNow(), timeProvider));
Assert.Equal("5 minutes ago", formatter.Format(new DateTimeOffset(2026, 12, 19, 11, 55, 0, TimeSpan.Zero), timeProvider));
Assert.Equal("yesterday", formatter.Format(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero), timeProvider));
Assert.Equal("in 3 weeks", formatter.Format(new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.Zero), timeProvider));

// The time between two dates, or a time from now
Assert.Equal("next year", formatter.Format(new DateTimeOffset(2028, 3, 1, 0, 0, 0, TimeSpan.Zero), relativeTo: new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero)));
Assert.Equal("il y a 2 heures", RelativeTimeFormatter.Get("fr", numeric: RelativeTimeNumeric.Auto).Format(TimeSpan.FromHours(-2)));
```
<!-- endref -->
