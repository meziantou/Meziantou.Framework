# Meziantou.Framework.Globalization.Units

`Meziantou.Framework.Globalization.Units` formats measures ("42.5 km/h"), compact numbers ("1.2K") and durations ("1 hr, 30 min") in hundreds of locales, as `Intl.NumberFormat` and `Intl.DurationFormat` do, with the data of the [Unicode CLDR](https://cldr.unicode.org/). The results do not depend on ICU or on the operating system.

<!-- ref:../../tests/Meziantou.Framework.Globalization.Units.Tests/UnitFormatterTests.cs;region=UnitFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var speed = UnitFormatter.Get("en", "kilometer-per-hour");
Assert.Equal("42.5 km/h", speed.Format(42.5));

var weight = UnitFormatter.Get("fr", "kilogram", UnitDisplay.Long);
Assert.Equal("1\u00A0kilogramme", weight.Format(1)); // a no-break space
Assert.Equal("3\u00A0kilogrammes", weight.Format(3));
```
<!-- endref -->

<!-- ref:../../tests/Meziantou.Framework.Globalization.Units.Tests/CompactNumberFormatterTests.cs;region=CompactNumberFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var formatter = CompactNumberFormatter.Get("en");
Assert.Equal("1.2K", formatter.Format(1234));
Assert.Equal("15M", formatter.Format(15_300_000));

var german = CompactNumberFormatter.Get("de", CompactDisplay.Long);
Assert.Equal("1,2 Millionen", german.Format(1_234_567));
```
<!-- endref -->

<!-- ref:../../tests/Meziantou.Framework.Globalization.Units.Tests/DurationFormatterTests.cs;region=DurationFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var duration = new TimeSpan(hours: 1, minutes: 30, seconds: 0);
Assert.Equal("1 hr, 30 min", DurationFormatter.Get("en").Format(duration));
Assert.Equal("1 hour, 30 minutes", DurationFormatter.Get("en", DurationStyle.Long).Format(duration));
Assert.Equal("1:30:00", DurationFormatter.Get("en", DurationStyle.Digital).Format(duration));
```
<!-- endref -->
