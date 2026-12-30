---
title: Hyphenation
description: Find where a word can be hyphenated, from the dictionaries of 46 languages or from the hyphenation patterns you register for a language.
---

## Hyphenate a word

The rules of Unicode say where a line can break, but hyphenating a word needs data for its language. [Hyphenator](cref:Meziantou.Framework.Hyphenator) applies the pattern algorithm of TeX (Franklin Liang) to patterns you provide:

<!-- ref:../../tests/Meziantou.Framework.Unicode.Tests/HyphenatorTests.cs;region=Hyphenator_Hyphenate;format=md-fenced-code-block;dedent=true -->
```csharp
// The patterns, as plain text: "hy3ph he2n ..." or a \patterns{...} group, then exceptions such as "as-so-ciate".
// Use Hyphenator.Load("hyph-en-us.pat.txt", "hyph-en-us.hyp.txt") to read them from files.
var hyphenator = Hyphenator.Parse("hy3ph he2n hena4 hen5at 1na n2at 1tio 2io", "as-so-ciate");

Span<int> positions = stackalloc int[32];
var count = hyphenator.Hyphenate("hyphenation", positions);
Assert.Equal<int>([2, 6], positions[..count]); // hy-phen-ation
```
<!-- endref -->

- [Hyphenate](cref:Meziantou.Framework.Hyphenator.Hyphenate) takes one word, in any case, and writes the indexes before which a hyphen can be inserted. It does not allocate: the working buffers of a word longer than 64 UTF-16 code units are rented from the shared array pool. Use [Unicode.EnumerateWordBoundaries](cref:Meziantou.Framework.Unicode.EnumerateWordBoundaries) to find the words of a text (see [Text segmentation](07-TextSegmentation.md#words)).
- A break is never inside a grapheme cluster.
- The patterns match code points: pass the word in the normalization form of the patterns, usually NFC (see [Normalization](06-Normalization.md)).
- A hyphenator is immutable and can be used by several threads at the same time: load it once per language and reuse it.

## Get patterns

No pattern is included in `Meziantou.Framework.Unicode` (see [Register the dictionaries of 46 languages](#register-the-dictionaries-of-46-languages)). The [hyph-utf8](https://ctan.org/pkg/hyph-utf8) project publishes patterns for many languages, each under its own license: use the plain text files (`hyph-<language>.pat.txt` and `hyph-<language>.hyp.txt`).

- [Load](cref:Meziantou.Framework.Hyphenator.Load) and [LoadAsync](cref:Meziantou.Framework.Hyphenator.LoadAsync) read UTF-8 files or streams; [Parse](cref:Meziantou.Framework.Hyphenator.Parse) reads text or UTF-8 bytes.
- The patterns are words with digits (`hy3ph`), separated by whitespace, optionally inside a `\patterns{...}` group; the exceptions are hyphenated words (`as-so-ciate`), in a separate file or in a `\hyphenation{...}` group. An exception without a hyphen is never broken, and `%` starts a comment.
- Only the plain text form is read. A file that uses TeX macros, `\lccode` or the `^^` notation is rejected with a `FormatException`.

## Options

[HyphenatorOptions](cref:Meziantou.Framework.HyphenatorOptions) is given when the patterns are loaded:

| Option | Default | Description |
| --- | --- | --- |
| [LeftHyphenMin](cref:Meziantou.Framework.HyphenatorOptions.LeftHyphenMin) | 2 | The smallest number of characters before the first break of a word |
| [RightHyphenMin](cref:Meziantou.Framework.HyphenatorOptions.RightHyphenMin) | 3 | The smallest number of characters after the last break of a word |
| [MaxWordLength](cref:Meziantou.Framework.HyphenatorOptions.MaxWordLength) | 255 | A longer word has no break |
| [HyphenatesCapitalizedWords](cref:Meziantou.Framework.HyphenatorOptions.HyphenatesCapitalizedWords) | `true` | Whether the words that start with an uppercase letter should be hyphenated, for the callers that keep proper nouns whole |
| [MaxPatternCount](cref:Meziantou.Framework.HyphenatorOptions.MaxPatternCount) | 250,000 | The greatest number of patterns, and of exceptions |
| [MaxPatternLength](cref:Meziantou.Framework.HyphenatorOptions.MaxPatternLength) | 64 | The greatest number of letters of a pattern or of an exception |
| [MaxInputLength](cref:Meziantou.Framework.HyphenatorOptions.MaxInputLength) | 8 MiB | The greatest length of the patterns, and of the exceptions |

- The right values of [LeftHyphenMin](cref:Meziantou.Framework.HyphenatorOptions.LeftHyphenMin) and [RightHyphenMin](cref:Meziantou.Framework.HyphenatorOptions.RightHyphenMin) depend on the language: they are the `\lefthyphenmin` and `\righthyphenmin` of TeX, and the files of hyph-utf8 give them. A character is a grapheme cluster.
- The limits protect you from pattern files from an untrusted source: a file that exceeds one is rejected with a `FormatException` before memory is allocated for it.

Hyphenation that changes the spelling of a word is not supported.

To hyphenate the paragraphs drawn on images, give any hyphenator, from your patterns or from a dictionary, to the text style of [Meziantou.Framework.Imaging](../Imaging/08-Text/04-TextLayout.md#hyphenation-and-scripts-without-spaces).

## Register the dictionaries of 46 languages

The `Meziantou.Framework.Unicode.Hyphenation` package comes with the hyphenation dictionaries of 46 languages, compiled from the patterns of the [hyph-utf8](https://ctan.org/pkg/hyph-utf8) project: no pattern file to find, read or parse.

```shell
dotnet add package Meziantou.Framework.Unicode.Hyphenation
```

Register them in a [HyphenatorRegistry](cref:Meziantou.Framework.HyphenatorRegistry), which finds the hyphenator of a language:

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

- [HyphenationDictionaries.Register](cref:Meziantou.Framework.HyphenationDictionaries.Register) uses the registry of the application, [HyphenatorRegistry.Default](cref:Meziantou.Framework.HyphenatorRegistry.Default), unless you give it another one. [SupportedLanguages](cref:Meziantou.Framework.HyphenationDictionaries.SupportedLanguages) lists the languages.
- A dictionary is read from the package the first time it is used, then shared: it is immutable and can be used by several threads at the same time.
- A word shorter than 5 or longer than 62 UTF-16 code units, or with a character that is not a letter of the patterns, has no break. A break is never before a combining mark or a joiner (U+200C and U+200D), so it does not split a letter from its accent or a conjunct of an Indic script from its joiner.
- [HyphenatesCapitalizedWords](cref:Meziantou.Framework.Hyphenator.HyphenatesCapitalizedWords) is `false` for English: hyphenate the words that start with an uppercase letter only when you know they are not proper nouns. `Hyphenate` does not check it.
- The patterns of the German orthography of 1901 are not included. `de-1901` has no hyphenator, but `de-DE-1901` and `de-AT-1901` use the dictionary of the 1996 orthography, whose breaks can be wrong for a text in the older orthography. Only Swiss German has a dictionary of 1901, `de-CH-1901`.
- The patterns keep the licenses of hyph-utf8, listed in the `hyphenation/LICENSES.txt` file of the package.

## Find the hyphenator of a language

[Get](cref:Meziantou.Framework.HyphenatorRegistry.Get) and [TryGet](cref:Meziantou.Framework.HyphenatorRegistry.TryGet) take a BCP 47 language tag, in any case. [ResolveLanguage](cref:Meziantou.Framework.HyphenatorRegistry.ResolveLanguage) gives the registered language that they use, without loading its hyphenator:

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

The first of these languages that is registered is used:

1. The tag itself.
2. The language that Chrome uses for the tag: `en` and `en-US` are American English (`en-us`), `en-AU` is British English (`en-gb`), `de-DE` is the German of the 1996 orthography (`de-1996`), `pt-BR` is Portuguese (`pt`).
3. The tag without its last subtags, from the longest to the shortest.

## Register your own language

[Register](cref:Meziantou.Framework.HyphenatorRegistry.Register) adds a language that the package does not have, or replaces the dictionary of a language:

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

- A factory is called once, the first time the language is used. When it throws, every use of the language throws the same exception.
- The PDF library and the browser of [Meziantou.Framework.WebPlatform](../WebPlatform/01-Introduction.md) already come with the dictionaries. They look for a language in [HyphenatorRegistry.Default](cref:Meziantou.Framework.HyphenatorRegistry.Default) first: the languages you register there are also hyphenated in PDF files (see [Hyphenate words](../Pdf/03-CreatingDocuments/03-Text.md#hyphenate-words)) and in web pages (`hyphens: auto`).

## Migrate from HyphenationDictionary

Version 2 of `Meziantou.Framework.Unicode.Hyphenation` only has the data: the hyphenators are the [Hyphenator](cref:Meziantou.Framework.Hyphenator) class of `Meziantou.Framework.Unicode`, version 3.

| Before | After |
| --- | --- |
| `HyphenationDictionary` | `Hyphenator` |
| `HyphenationDictionary.Get(language)`, `TryGet` | `HyphenationDictionaries.Register()` once, then `HyphenatorRegistry.Default.Get(language)`, `TryGet` |
| `HyphenationDictionary.SupportedLanguages` | `HyphenationDictionaries.SupportedLanguages` |
| `HyphenationDictionary.MaxWordLength` | `hyphenator.MaxWordLength` |
| `dictionary.Locale` | `registry.ResolveLanguage(language)` |
| `dictionary.Hyphenate(word, Span<bool>)` | `hyphenator.Hyphenate(word, Span<int>)`, which writes the positions |
| `PdfDictionaryHyphenator` | `PdfPatternHyphenator` |
