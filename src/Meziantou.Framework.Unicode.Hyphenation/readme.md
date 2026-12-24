# Meziantou.Framework.Unicode.Hyphenation

This package provides the hyphenation dictionaries of 46 languages, compiled from the patterns of the
[hyph-utf8](https://ctan.org/pkg/hyph-utf8) project, and finds where a word can be hyphenated with the pattern algorithm
of Franklin Liang. The dictionaries are read in place from the package: a dictionary is loaded the first time it is
used, then shared by the threads. The types are in the `Meziantou.Framework` namespace.

<!-- ref:../../tests/Meziantou.Framework.Unicode.Hyphenation.Tests/HyphenationDictionaryTests.cs;region=HyphenationDictionary_Hyphenate;format=md-fenced-code-block;dedent=true -->
```csharp
// The dictionary of a language: "en" is American English, "de-DE" is the German of the 1996 orthography
var dictionary = HyphenationDictionary.Get("en")!;

Span<int> positions = stackalloc int[HyphenationDictionary.MaxWordLength];
var count = dictionary.Hyphenate("hyphenation", positions);
Assert.Equal<int>([2, 6], positions[..count]); // hy-phen-ation
```
<!-- endref -->

`HyphenationDictionary.Get` takes a BCP 47 language tag and finds the dictionary with the language fallbacks of Chrome
(`en-AU` is British English, `de-DE` the German of the 1996 orthography, `pt-BR` Portuguese). It returns `null` for a
language without a dictionary:

<!-- ref:../../tests/Meziantou.Framework.Unicode.Hyphenation.Tests/HyphenationDictionaryTests.cs;region=HyphenationDictionary_TryGet;format=md-fenced-code-block;dedent=true -->
```csharp
if (HyphenationDictionary.TryGet("fr-CA", out var dictionary))
{
    Assert.Equal("fr", dictionary.Locale);
}

Assert.False(HyphenationDictionary.TryGet("ja", out _)); // no dictionary
Assert.Contains("de-1996", HyphenationDictionary.SupportedLanguages);
```
<!-- endref -->

- A word shorter than 5 or longer than `HyphenationDictionary.MaxWordLength` UTF-16 code units has no break.
- A break is never before a combining mark or a joiner (U+200C and U+200D).
- The patterns of the German orthography of 1901 are not included, except the Swiss ones (`de-CH-1901`): `Get("de-1901")`
  returns `null`, and `de-DE-1901` and `de-AT-1901` give the dictionary of the 1996 orthography.
- `HyphenatesCapitalizedWords` is `false` for English: the words that start with an uppercase letter are usually proper
  nouns.
- The patterns keep their licenses, listed in the `hyphenation/LICENSES.txt` file of the package.

To hyphenate with patterns you provide, use `Hyphenator` of `Meziantou.Framework.Unicode`.
