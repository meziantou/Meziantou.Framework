# Meziantou.Framework.Unicode.Hyphenation

This package provides the hyphenation dictionaries of 46 languages, compiled from the patterns of the
[hyph-utf8](https://ctan.org/pkg/hyph-utf8) project, for the `Hyphenator` and `HyphenatorRegistry` classes of
`Meziantou.Framework.Unicode`. The dictionaries are read in place from the package: a dictionary is loaded the first time it is
used, then shared by the threads. The types are in the `Meziantou.Framework` namespace.

<!-- ref:../../tests/Meziantou.Framework.Unicode.Hyphenation.Tests/HyphenationDictionariesTests.cs;region=HyphenationDictionaries_Register;format=md-fenced-code-block;dedent=true -->
```csharp
// Once, when the application starts. The dictionaries are loaded the first time they are used.
HyphenationDictionaries.Register();

// The hyphenator of a language: "en" is American English, "de-DE" is the German of the 1996 orthography
var hyphenator = HyphenatorRegistry.Default.Get("en")!;

Span<int> positions = stackalloc int[hyphenator.MaxWordLength];
var count = hyphenator.Hyphenate("hyphenation", positions);
Assert.Equal<int>([2, 6], positions[..count]); // hy-phen-ation
```
<!-- endref -->

The registry takes a BCP 47 language tag and finds the dictionary with the language fallbacks of Chrome
(`en-AU` is British English, `de-DE` the German of the 1996 orthography, `pt-BR` Portuguese). It returns `null` for a
language without a dictionary:

<!-- ref:../../tests/Meziantou.Framework.Unicode.Hyphenation.Tests/HyphenationDictionariesTests.cs;region=HyphenationDictionaries_Languages;format=md-fenced-code-block;dedent=true -->
```csharp
// A registry of your own, when a library must not change the one of the application
var registry = new HyphenatorRegistry();
HyphenationDictionaries.Register(registry);

Assert.True(registry.TryGet("fr-CA", out var hyphenator));
Assert.Equal("fr", registry.ResolveLanguage("fr-CA"));
Assert.False(registry.TryGet("ja", out _)); // no dictionary
Assert.Contains("de-1996", HyphenationDictionaries.SupportedLanguages);
```
<!-- endref -->

You can register the patterns of other languages:

<!-- ref:../../tests/Meziantou.Framework.Unicode.Hyphenation.Tests/HyphenationDictionariesTests.cs;region=HyphenatorRegistry_AddLanguage;format=md-fenced-code-block;dedent=true -->
```csharp
var registry = new HyphenatorRegistry();
HyphenationDictionaries.Register(registry);

// A language without a dictionary in the package. The factory is called the first time the language is used:
// use Hyphenator.Load to read the patterns from a file.
registry.Register("cs", () => Hyphenator.Parse("1ho 1da"));

Assert.Equal("cs", registry.ResolveLanguage("cs-CZ"));
```
<!-- endref -->

- A word shorter than 5 or longer than 62 UTF-16 code units has no break.
- A break is never before a combining mark or a joiner (U+200C and U+200D).
- The patterns of the German orthography of 1901 are not included, except the Swiss ones (`de-CH-1901`): `Get("de-1901")`
  returns `null`, and `de-DE-1901` and `de-AT-1901` give the dictionary of the 1996 orthography.
- `Hyphenator.HyphenatesCapitalizedWords` is `false` for English: the words that start with an uppercase letter are
  usually proper nouns.
- The patterns keep their licenses, listed in the `hyphenation/LICENSES.txt` file of the package.
