# Meziantou.Framework.Globalization.PluralRules

`Meziantou.Framework.Globalization.PluralRules` selects the plural form of a number in more than 200 languages, with the plural rules of the [Unicode CLDR](https://cldr.unicode.org/index/cldr-spec/plural-rules). It supports quantities ("3 days"), positions ("3rd") and ranges ("1–3 days"). The rules are included in the package: the results do not depend on ICU or on the operating system.

<!-- ref:../../tests/Meziantou.Framework.Globalization.PluralRules.Tests/PluralRulesTests.cs;region=PluralRules_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var rules = PluralRules.Get("pl");

// "1 plik", "3 pliki", "5 plików", "22 pliki"
Assert.Equal(PluralCategory.One, rules.Select(1));
Assert.Equal(PluralCategory.Few, rules.Select(3));
Assert.Equal(PluralCategory.Many, rules.Select(5));
Assert.Equal(PluralCategory.Few, rules.Select(22));
```
<!-- endref -->

Use the category to choose the text to display:

<!-- ref:../../tests/Meziantou.Framework.Globalization.PluralRules.Tests/PluralRulesTests.cs;region=PluralRules_SelectText;format=md-fenced-code-block;dedent=true -->
```csharp
var texts = new Dictionary<PluralCategory, string>
{
    [PluralCategory.One] = "{0} plik",
    [PluralCategory.Few] = "{0} pliki",
    [PluralCategory.Many] = "{0} plików",
    [PluralCategory.Other] = "{0} pliku",
};

Assert.Equal("22 pliki", Format(22));
Assert.Equal("25 plików", Format(25));

string Format(int count)
{
    var category = PluralRules.Get("pl").Select(count);
    return string.Format(CultureInfo.InvariantCulture, texts[category], count);
}
```
<!-- endref -->
