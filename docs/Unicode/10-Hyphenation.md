---
title: Hyphenation
description: Find where a word can be hyphenated, from the hyphenation patterns of its language or from the bundled dictionaries of 46 languages.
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

No pattern is included in `Meziantou.Framework.Unicode` (see [the bundled dictionaries](#use-the-bundled-dictionaries)). The [hyph-utf8](https://ctan.org/pkg/hyph-utf8) project publishes patterns for many languages, each under its own license: use the plain text files (`hyph-<language>.pat.txt` and `hyph-<language>.hyp.txt`).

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
| [MaxPatternCount](cref:Meziantou.Framework.HyphenatorOptions.MaxPatternCount) | 250,000 | The greatest number of patterns, and of exceptions |
| [MaxPatternLength](cref:Meziantou.Framework.HyphenatorOptions.MaxPatternLength) | 64 | The greatest number of letters of a pattern or of an exception |
| [MaxInputLength](cref:Meziantou.Framework.HyphenatorOptions.MaxInputLength) | 8 MiB | The greatest length of the patterns, and of the exceptions |

- The right values of [LeftHyphenMin](cref:Meziantou.Framework.HyphenatorOptions.LeftHyphenMin) and [RightHyphenMin](cref:Meziantou.Framework.HyphenatorOptions.RightHyphenMin) depend on the language: they are the `\lefthyphenmin` and `\righthyphenmin` of TeX, and the files of hyph-utf8 give them. A character is a grapheme cluster.
- The limits protect you from pattern files from an untrusted source: a file that exceeds one is rejected with a `FormatException` before memory is allocated for it.

Hyphenation that changes the spelling of a word is not supported.

To hyphenate the paragraphs drawn on images, give the hyphenator to the text style of [Meziantou.Framework.Imaging](../Imaging/08-Text/04-TextLayout.md#hyphenation-and-scripts-without-spaces).

## Use the bundled dictionaries

The `Meziantou.Framework.Unicode.Hyphenation` package comes with the hyphenation dictionaries of 46 languages, compiled from the patterns of the [hyph-utf8](https://ctan.org/pkg/hyph-utf8) project: no pattern file to find, read or parse.

```shell
dotnet add package Meziantou.Framework.Unicode.Hyphenation
```

<!-- ref:../../tests/Meziantou.Framework.Unicode.Hyphenation.Tests/HyphenationDictionaryTests.cs;region=HyphenationDictionary_Hyphenate;format=md-fenced-code-block;dedent=true -->
```csharp
// The dictionary of a language: "en" is American English, "de-DE" is the German of the 1996 orthography
var dictionary = HyphenationDictionary.Get("en")!;

Span<int> positions = stackalloc int[HyphenationDictionary.MaxWordLength];
var count = dictionary.Hyphenate("hyphenation", positions);
Assert.Equal<int>([2, 6], positions[..count]); // hy-phen-ation
```
<!-- endref -->

[HyphenationDictionary.Get](cref:Meziantou.Framework.HyphenationDictionary.Get) takes a BCP 47 language tag, in any case, and finds the dictionary with the language fallbacks of Chrome: `en` and `en-US` are American English, `en-AU` is British English, `de-DE` is the German of the 1996 orthography, `pt-BR` is Portuguese. It returns `null` for a language without a dictionary:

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

- The patterns of the German orthography of 1901 are not included. `Get("de-1901")` returns `null`, but the language fallbacks give the dictionary of the 1996 orthography for `de-DE-1901` and `de-AT-1901`, whose breaks can be wrong for a text in the older orthography. Only Swiss German has a dictionary of 1901, `de-CH-1901`.
- [SupportedLanguages](cref:Meziantou.Framework.HyphenationDictionary.SupportedLanguages) lists the locales of the dictionaries.
- A dictionary is read from the package the first time it is used, then shared: it is immutable and can be used by several threads at the same time.
- [Hyphenate](cref:Meziantou.Framework.HyphenationDictionary.Hyphenate) writes the indexes before which a hyphen can be inserted, and does not allocate. A word shorter than 5 or longer than [MaxWordLength](cref:Meziantou.Framework.HyphenationDictionary.MaxWordLength) UTF-16 code units, or with a character that is not a letter of the patterns, has no break. A break is never before a combining mark or a joiner (U+200C and U+200D), so it does not split a letter from its accent or a conjunct of an Indic script from its joiner.
- [HyphenatesCapitalizedWords](cref:Meziantou.Framework.HyphenationDictionary.HyphenatesCapitalizedWords) is `false` for English: hyphenate the words that start with an uppercase letter only when you know they are not proper nouns.
- The patterns keep the licenses of hyph-utf8, listed in the `hyphenation/LICENSES.txt` file of the package.

The PDF library uses these dictionaries to hyphenate text boxes and flow documents: see [Hyphenate words](../Pdf/03-CreatingDocuments/03-Text.md#hyphenate-words).
