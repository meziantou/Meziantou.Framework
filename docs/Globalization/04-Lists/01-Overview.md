---
title: Lists
description: Join items into a list with the conjunctions and the punctuation of a language, as Intl.ListFormat does.
---

`Meziantou.Framework.Globalization.Lists` joins items into a list the way a language writes it: "apples, pears, and plums" in American English, "apples, pears and plums" in British English, "pommes, poires et prunes" in French. The words and the punctuation depend on the language, and sometimes on the items: Spanish writes "e" instead of "y" before a word that starts with an "i" sound.

<InstallNuGetPackage Id="Meziantou.Framework.Globalization.Lists" />

## Format a list

[ListFormatter.Get](cref:Meziantou.Framework.Globalization.ListFormatter.Get) gives the formatter of a locale, and [Format](cref:Meziantou.Framework.Globalization.ListFormatter.Format) joins the items:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Lists.Tests/ListFormatterTests.cs;region=ListFormatter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var formatter = ListFormatter.Get("en");
Assert.Equal("apples, pears, and plums", formatter.Format("apples", "pears", "plums"));

var french = ListFormatter.Get("fr", ListType.Disjunction);
Assert.Equal("pommes, poires ou prunes", french.Format("pommes", "poires", "prunes"));
```
<!-- endref -->

## Types and styles

The [ListType](cref:Meziantou.Framework.Globalization.ListType) selects the meaning of the list:

- `Conjunction`: all the items, "a, b, and c".
- `Disjunction`: one of the items, "a, b, or c".
- `Unit`: the parts of a measure, "5 lb, 12 oz".

The [ListStyle](cref:Meziantou.Framework.Globalization.ListStyle) selects its length:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Lists.Tests/ListFormatterTests.cs;region=ListFormatter_Styles;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal("a, b, and c", ListFormatter.Get("en", ListType.Conjunction, ListStyle.Long).Format("a", "b", "c"));
Assert.Equal("a, b, & c", ListFormatter.Get("en", ListType.Conjunction, ListStyle.Short).Format("a", "b", "c"));
Assert.Equal("a, b, c", ListFormatter.Get("en", ListType.Conjunction, ListStyle.Narrow).Format("a", "b", "c"));
Assert.Equal("5 lb, 12 oz", ListFormatter.Get("en", ListType.Unit).Format("5 lb", "12 oz"));
```
<!-- endref -->

## Style the items

[FormatToParts](cref:Meziantou.Framework.Globalization.ListFormatter.FormatToParts) returns the items and the texts between them separately, so you can render the items differently, for instance in bold:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Lists.Tests/ListFormatterTests.cs;region=ListFormatter_Parts;format=md-fenced-code-block;dedent=true -->
```csharp
var formatter = ListFormatter.Get("en");
var parts = formatter.FormatToParts("apples", "pears");

Assert.Equal(
    [
        new ListPart(ListPartKind.Element, "apples"),
        new ListPart(ListPartKind.Literal, " and "),
        new ListPart(ListPartKind.Element, "pears"),
    ],
    parts);
```
<!-- endref -->

The items are not translated or escaped: they are inserted as they are.

## Get the patterns

[Patterns](cref:Meziantou.Framework.Globalization.ListFormatter.Patterns) gives the texts that [Format](cref:Meziantou.Framework.Globalization.ListFormatter.Format) puts around the items, for the code that joins the items itself, such as a template or a script that runs in the browser:

<!-- ref:../../../tests/Meziantou.Framework.Globalization.Lists.Tests/ListFormatterTests.cs;region=ListFormatter_Patterns;format=md-fenced-code-block;dedent=true -->
```csharp
var patterns = ListFormatter.Get("en").Patterns;
Assert.Equal("{0} and {1}", patterns.Two);
Assert.Equal("{0}, {1}", patterns.Start);
Assert.Equal("{0}, {1}", patterns.Middle);
Assert.Equal("{0}, and {1}", patterns.End);
```
<!-- endref -->

A list of two items uses `Two`. A longer one uses `End` for its last two items, `Middle` for each item before them, and `Start` for the first one: `{0}` is the item, and `{1}` the rest of the list. In Spanish and Hebrew, `Format` changes `Two` and `End` before some items, such as "y" into "e" before "iglesia": the patterns are the ones of the other items, so prefer `Format` for these languages.
