---
title: INI
description: Parse INI files in the dialect you choose, read values by section and key, set and remove them without reformatting the file.
---

`Meziantou.Framework.Language.Ini` parses INI files, such as `.editorconfig`, `.gitconfig` or a `setup.cfg`, into a tree that keeps every character. It reads values by section and key, and sets them by writing new lines like the ones around them.

<InstallNuGetPackage Id="Meziantou.Framework.Language.Ini" />

## Parse a file

<!-- ref:../../tests/Meziantou.Framework.Language.Ini.Tests/IniSyntaxTreeTests.cs;region=IniSyntaxTree_Overview;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = IniSyntaxTree.ParseText("""
; comment
[database]
server=localhost
port: 5432
""");

Assert.Empty(tree.GetDiagnostics());
Assert.Equal(tree.GetText().Text, tree.GetRoot().ToFullString());
```
<!-- endref -->

An [IniDocumentSyntax](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax) holds its [Entries](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.Entries) in the order of the text. An entry is an [IniSectionSyntax](cref:Meziantou.Framework.Language.Ini.IniSectionSyntax) (`[name]`), an [IniPropertySyntax](cref:Meziantou.Framework.Language.Ini.IniPropertySyntax) (`key=value`), or an [IniSkippedTextSyntax](cref:Meziantou.Framework.Language.Ini.IniSkippedTextSyntax) for a line the parser could not use. Each entry is one line, except a property whose value continues on the lines below it.

The entries are flat, as in the text: a section header is followed by its properties rather than being their parent. [IniSectionSyntax.Properties](cref:Meziantou.Framework.Language.Ini.IniSectionSyntax.Properties) and [IniDocumentSyntax.GlobalProperties](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.GlobalProperties), the properties before the first section, group them.

## Read values

[GetValue](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.GetValue) finds the value of a key, in a section or, with a `null` section, before the first one:

<!-- ref:../../tests/Meziantou.Framework.Language.Ini.Tests/IniSyntaxTreeTests.cs;region=IniSyntaxTree_GetValue;format=md-fenced-code-block;dedent=true -->
```csharp
var root = IniSyntaxTree.ParseText("[database]\nport=5432\n").GetRoot();

Assert.Equal("5432", root.GetValue("database", "port"));
```
<!-- endref -->

- Keys are compared with the [NameComparer](cref:Meziantou.Framework.Language.Ini.IniParseOptions.NameComparer) of the options, and section names with their [SectionNameComparer](cref:Meziantou.Framework.Language.Ini.IniParseOptions.SectionNameComparer), both case-insensitively by default, unless you pass a comparer.
- When a key is there more than once, [GetValue](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.GetValue) returns the last one, and [GetProperties](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.GetProperties) returns them all. [GetSections](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.GetSections) returns every section of a name.
- [IniPropertySyntax.Value](cref:Meziantou.Framework.Language.Ini.IniPropertySyntax.Value) is the value without its quotes; [Key](cref:Meziantou.Framework.Language.Ini.IniPropertySyntax.Key) and [IniSectionSyntax.Name](cref:Meziantou.Framework.Language.Ini.IniSectionSyntax.Name) are the names without the whitespace around them.

## What is read

INI has no specification. The parser reads what the common dialects agree on:

- section headers such as `[section]`, `[my section]`, or `[remote "origin"]`. The name ends at the first `]` that only whitespace or a comment follows, so `[[Mm]akefile]` is the section `[Mm]akefile`;
- `key=value` and `key: value`; a key runs up to the separator, so `my key` and `Name[fr]` are keys;
- comments on their own line, starting with `;` or `#`;
- values wholly in double or single quotes, such as `"a;b"`, where `;` and `#` do not start a comment. When something other than a comment follows the closing quote, as in `"a ;b" c`, the quotes are ordinary characters;
- whitespace around keys, section names and values, which is trivia.

## Choose a dialect

Where the dialects differ, [IniParseOptions](cref:Meziantou.Framework.Language.Ini.IniParseOptions) decides:

| Option | Default | Changes |
| --- | --- | --- |
| [Dialect](cref:Meziantou.Framework.Language.Ini.IniParseOptions.Dialect) | [Generic](cref:Meziantou.Framework.Language.Ini.IniDialect.Generic) | The family of syntax: the one of the table below, or the one of [git configuration files](#git-configuration-files) ([Git](cref:Meziantou.Framework.Language.Ini.IniDialect.Git)) |
| [InlineComments](cref:Meziantou.Framework.Language.Ini.IniParseOptions.InlineComments) | [AfterWhitespace](cref:Meziantou.Framework.Language.Ini.IniInlineCommentMode.AfterWhitespace) | Whether `;` and `#` start a comment after a key or a value: never ([None](cref:Meziantou.Framework.Language.Ini.IniInlineCommentMode.None)), when whitespace precedes them ([AfterWhitespace](cref:Meziantou.Framework.Language.Ini.IniInlineCommentMode.AfterWhitespace): `url=http://host/#top ; note` has the value `http://host/#top`), or anywhere ([Anywhere](cref:Meziantou.Framework.Language.Ini.IniInlineCommentMode.Anywhere): `password=abc#123` has the value `abc`) |
| [AllowKeysWithoutValue](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowKeysWithoutValue) | `false` | Whether a line with only a key, such as `skip-networking`, is a property rather than an error |
| [AllowMultilineValues](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowMultilineValues) | `false` | Whether the lines indented more than a key continue its value. Comment lines between them are skipped, and blank lines are empty lines of the value |
| [AllowQuotedValues](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowQuotedValues) | `true` | Whether a value wholly in quotes is read without them |
| [AllowEscapes](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowEscapes) | `false` | Whether a backslash escapes the character after it in a value: see [Escapes](#escapes) |
| [AllowColonSeparator](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowColonSeparator) | `true` | Whether `:` separates a key from its value, as `=` does. Turn it off for the formats that only have `=`, such as systemd units or desktop entries: `C:\path=1` then has the key `C:\path` rather than `C` |
| [ReportDuplicates](cref:Meziantou.Framework.Language.Ini.IniParseOptions.ReportDuplicates) | `false` | Whether a section or a key defined twice is reported as a warning |
| [NameComparer](cref:Meziantou.Framework.Language.Ini.IniParseOptions.NameComparer) | `OrdinalIgnoreCase` | How keys are compared, by the lookups and to find duplicates |
| [SectionNameComparer](cref:Meziantou.Framework.Language.Ini.IniParseOptions.SectionNameComparer) | [NameComparer](cref:Meziantou.Framework.Language.Ini.IniParseOptions.NameComparer) | How section names are compared. The git dialect compares subsections with case |

For example, the dialect of Python's `configparser` has whole-line comments only, no quoted values, and multi-line values. It compares section names with case, which `SectionNameComparer = StringComparer.Ordinal` does too:

<!-- ref:../../tests/Meziantou.Framework.Language.Ini.Tests/IniSyntaxTreeTests.cs;region=IniSyntaxTree_PythonOptions;format=md-fenced-code-block;dedent=true -->
```csharp
var python = new IniParseOptions
{
    InlineComments = IniInlineCommentMode.None,
    AllowQuotedValues = false,
    AllowMultilineValues = true,
};

var root = IniSyntaxTree.ParseText("[paths]\nhome = \"/home/user\" ; not a comment\nlist = a\n  b\n", python).GetRoot();
Assert.Equal("\"/home/user\" ; not a comment", root.GetValue("paths", "home"));
Assert.Equal("a\nb", root.GetValue("paths", "list"));
```
<!-- endref -->

An `.editorconfig` file has whole-line comments only, and its section names are globs, which are compared with case while its keys are not:

<!-- ref:../../tests/Meziantou.Framework.Language.Ini.Tests/IniSyntaxTreeTests.cs;region=IniSyntaxTree_EditorConfigOptions;format=md-fenced-code-block;dedent=true -->
```csharp
var editorConfig = new IniParseOptions
{
    InlineComments = IniInlineCommentMode.None,
    AllowQuotedValues = false,
    AllowColonSeparator = false,
    SectionNameComparer = StringComparer.Ordinal,
};

var root = IniSyntaxTree.ParseText("[[Mm]akefile]\nindent_style = tab\n", editorConfig).GetRoot();
Assert.Equal("tab", root.GetValue("[Mm]akefile", "Indent_Style"));
Assert.Null(root.GetValue("[mm]akefile", "indent_style"));
```
<!-- endref -->

A key without a value is an error unless you allow it:

<!-- ref:../../tests/Meziantou.Framework.Language.Ini.Tests/IniSyntaxTreeTests.cs;region=IniSyntaxTree_KeysWithoutValue;format=md-fenced-code-block;dedent=true -->
```csharp
var text = "[mysqld]\nskip-networking\n";
var tree = IniSyntaxTree.ParseText(text, new IniParseOptions { AllowKeysWithoutValue = true });

Assert.Empty(tree.GetDiagnostics());
```
<!-- endref -->

### Escapes

With [AllowEscapes](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowEscapes), a backslash escapes the character after it in a value, in quotes or not: `\\`, `\'`, `\"`, `\;`, `\#`, `\=`, `\:`, `\0`, `\a`, `\b`, `\t`, `\r` and `\n`. An escaped `;` or `#` does not start a comment, and an escaped quote does not close the value. A backslash in front of another character is an ordinary character, so `C:\path` reads as it is written. Keys and section names have no escapes.

<!-- ref:../../tests/Meziantou.Framework.Language.Ini.Tests/IniSyntaxTreeTests.cs;region=IniSyntaxTree_Escapes;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new IniParseOptions { AllowEscapes = true };
var root = IniSyntaxTree.ParseText("""
path = C:\\temp
quote = "say \"hi\""
hash = a \# b
""", options).GetRoot();

Assert.Equal("C:\\temp", root.GetValue(section: null, "path"));
Assert.Equal("say \"hi\"", root.GetValue(section: null, "quote"));
Assert.Equal("a # b", root.GetValue(section: null, "hash"));

root = root.SetValue(section: null, "lines", "one\ntwo");
Assert.EndsWith("lines = one\\ntwo\n", root.ToFullString());
```
<!-- endref -->

An edit writes every value so that it reads back exactly: a value with line breaks goes on one line, with `\r` and `\n`.

### Git configuration files

[IniParseOptions.Git](cref:Meziantou.Framework.Language.Ini.IniParseOptions.Git) reads `.gitconfig` and `.git/config` files as git does:

- `[remote "origin"]` is the section `remote.origin`, the name git gives it. The quotes may hold `]`, and a backslash escapes the character after it. The section name is compared ignoring case and the subsection with case, so `Remote.origin` finds it and `remote.Origin` does not. In the old form, `[remote.Origin]`, git reads the subsection as lower case: it is the section `remote.origin` too;
- double quotes can open and close anywhere in a value, and are left out of it: `x"y z"w` is `xy zw`;
- `;` and `#` start a comment anywhere outside quotes;
- `\"`, `\\`, `\n`, `\t` and `\b` are the escapes. Any other one is reported (`INI0009`), as git refuses the file;
- a line that ends with `\` continues the value on the next one. The token of the value holds the line breaks;
- a key without `=` is a property whose value is empty, which git reads as `true`. Only whitespace can follow it on its line, not a comment;
- only `=` separates a key from its value, and names are letters, digits and `-` (and `.` in a section name). Any other name is reported (`INI0011`, `INI0012`), as git refuses the file;
- whitespace is spaces, tabs and carriage returns: a line ends with `\n` or `\r\n`, and a `\r` on its own or a no-break space is part of the value.

The other options that choose a syntax, such as [InlineComments](cref:Meziantou.Framework.Language.Ini.IniParseOptions.InlineComments), do not apply to this dialect.

<!-- ref:../../tests/Meziantou.Framework.Language.Ini.Tests/IniSyntaxTreeTests.cs;region=IniSyntaxTree_GitConfig;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = IniSyntaxTree.ParseText("""
[core]
    bare = false
[remote "origin"]
    url = https://example.com/repo.git
    fetch = +refs/heads/*:refs/remotes/origin/* ; comment
[alias]
    lg = log --graph \
        --oneline
    say = "!echo \"hello\" # not a comment"
""", IniParseOptions.Git);

var root = tree.GetRoot();
Assert.Empty(tree.GetDiagnostics());
Assert.Equal("https://example.com/repo.git", root.GetValue("remote.origin", "url"));
Assert.Equal("log --graph         --oneline", root.GetValue("alias", "lg"));
Assert.Equal("!echo \"hello\" # not a comment", root.GetValue("alias", "say"));

root = root.SetValue("remote.upstream", "url", "C:\\repo;main");
Assert.EndsWith("[remote \"upstream\"]\nurl=\"C:\\\\repo;main\"\n", root.ToFullString());
```
<!-- endref -->

An edit writes values as `git config` does: with escapes, and in quotes when they have a space around them, or hold a `;`, a `#` or a `\r`. A new section named `remote.upstream` is written `[remote "upstream"]`.

The options travel with the document: [IniDocumentSyntax.Options](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.Options) is what it was parsed with, and every document an edit makes from it keeps them. `IniSyntaxTree.Create(root, options)` with other options parses the text of the root again, so it is read as those options say.

## Edit values

The document has methods for the common edits. They write new properties like the ones around them, with the same indentation and spacing:

<!-- ref:../../tests/Meziantou.Framework.Language.Ini.Tests/IniSyntaxTreeTests.cs;region=IniSyntaxTree_CommonEdits;format=md-fenced-code-block;dedent=true -->
```csharp
var root = IniSyntaxTree.ParseText("[database]\n  port = 5432\n[legacy]\nold = 1\n").GetRoot();

root = root.SetValue("database", "host", "localhost"); // adds "  host = localhost" under port
Assert.Equal("[database]\n  port = 5432\n  host = localhost\n[legacy]\nold = 1\n", root.ToFullString());

root = root.RemoveProperties("database", "port");      // removes every "port" in the section, and its comments
root = root.RemoveSections("legacy");                  // removes the headers and everything under them
Assert.Equal("[database]\n  host = localhost\n", root.ToFullString());
```
<!-- endref -->

- [SetValue](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.SetValue) changes the value of a key, or adds the property at the end of its section. A new section goes at the end of the document, after the comments that end it.
- [RemoveProperties](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.RemoveProperties) and [RemoveSections](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.RemoveSections) remove every match. The comment lines right above a removed entry go with it; comment lines that a blank line separates from it stay.
- Every edit rebuilds the document, so setting many properties one at a time costs as much as the document for each. [SetValues](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.SetValues) sets the properties the document already has in one edit, and adds the others in a second one:

<!-- ref:../../tests/Meziantou.Framework.Language.Ini.Tests/IniSyntaxTreeTests.cs;region=IniSyntaxTree_SetValues;format=md-fenced-code-block;dedent=true -->
```csharp
var root = IniSyntaxTree.ParseText("[database]\nhost = localhost\nport = 5432\n").GetRoot();

root = root.SetValues([("database", "host", "db1"), ("database", "port", "5433")]);
Assert.Equal("[database]\nhost = db1\nport = 5433\n", root.ToFullString());
```
<!-- endref -->

To edit a single property, replace it with [WithValue](cref:Meziantou.Framework.Language.Ini.IniPropertySyntax.WithValue), [WithKey](cref:Meziantou.Framework.Language.Ini.IniPropertySyntax.WithKey) or `WithName`:

<!-- ref:../../tests/Meziantou.Framework.Language.Ini.Tests/IniSyntaxTreeTests.cs;region=IniSyntaxTree_Editing;format=md-fenced-code-block;dedent=true -->
```csharp
var tree = IniSyntaxTree.ParseText("name=old");
var property = (IniPropertySyntax)tree.GetRoot().Entries[0];

IniDocumentSyntax updated = tree.GetRoot().ReplaceNode(property, property.WithValue("new"));

Assert.Equal("name=new", updated.ToFullString());
```
<!-- endref -->

### Values that read back

[WithValue](cref:Meziantou.Framework.Language.Ini.IniPropertySyntax.WithValue) and [SetValue](cref:Meziantou.Framework.Language.Ini.IniDocumentSyntax.SetValue) write a value so that the document reads it back as the same value with its own options:

- An edit returns a property or a section that keeps the options of the document it comes from, so edits can be chained: `property.WithKey("path").WithValue(@"C:\dir\")` writes for the dialect of the document.
- They quote the value only when the options require it: when a `;` or `#` would start a comment, when it has whitespace around it, or when it starts with a quote. With escapes, they escape a `;` or `#` rather than quote it.
- When [AllowQuotedValues](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowQuotedValues) is off, they never add quotes, and throw an `ArgumentException` instead.
- A value with line breaks continues on indented lines, which needs [AllowMultilineValues](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowMultilineValues), or is written with escapes on one line, with [AllowEscapes](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowEscapes) or the git dialect.

The [SyntaxFactory](cref:Meziantou.Framework.Language.Ini.SyntaxFactory) methods that take a key, a section name, or a value throw when the text would read back as something else, so an edit cannot create a new section or cut a value short. [SyntaxFacts.IsValidKey](cref:Meziantou.Framework.Language.Ini.SyntaxFacts.IsValidKey), [IsValidSectionName](cref:Meziantou.Framework.Language.Ini.SyntaxFacts.IsValidSectionName) and [IsValidValue](cref:Meziantou.Framework.Language.Ini.SyntaxFacts.IsValidValue) tell without throwing.

An entry you build with [SyntaxFactory](cref:Meziantou.Framework.Language.Ini.SyntaxFactory), or take from another document, is written again when it goes into a document whose options would read it as something else: `SyntaxFactory.IniProperty("dir", @"C:\tmp\")` becomes `dir=C:\\tmp\\` in a git configuration file. When that is not possible, the edit throws an `ArgumentException`. Entries that read back keep their text, and so does the text you write yourself with `WithValueToken` or `ReplaceToken` on an entry of the document. A document you build with [SyntaxFactory.IniDocument](cref:Meziantou.Framework.Language.Ini.SyntaxFactory.IniDocument) has no options until you give it some with [IniSyntaxTree.Create](cref:Meziantou.Framework.Language.Ini.IniSyntaxTree.Create), so its entries keep their text.

However you edit a document, with these methods, [ReplaceNode](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.ReplaceNode), [InsertNodesAfter](cref:Meziantou.Framework.Language.SyntaxNodeExtensions.InsertNodesAfter) or a rewriter, its entries stay on lines of their own: an entry that another one follows gets a line break if it has none. In the git dialect, a value that ends the text with `\` would continue on the entry that follows: a blank line goes after it to end it. A byte order mark stays at the start of the document, whatever you insert there.

## Diagnostics

| Id | Reported for |
| --- | --- |
| `INI0001` | A missing section name |
| `INI0002` | A missing `]` |
| `INI0003` | A missing key |
| `INI0004` | A missing `=` or `:`. In the git dialect, a missing `=`, only when a comment follows the key |
| `INI0005` | Text after a section header or a property, where only a comment may follow |
| `INI0006` | A section defined twice, with [ReportDuplicates](cref:Meziantou.Framework.Language.Ini.IniParseOptions.ReportDuplicates) (a warning) |
| `INI0007` | A key defined twice in a section, with [ReportDuplicates](cref:Meziantou.Framework.Language.Ini.IniParseOptions.ReportDuplicates) (a warning) |
| `INI0008` | A line indented under a key that has no value, with [AllowMultilineValues](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowMultilineValues) |
| `INI0009` | An escape git does not read, such as `\x`, in the git dialect |
| `INI0010` | A quote not closed before the end of the line, in the git dialect |
| `INI0011` | A key git does not allow, in the git dialect |
| `INI0012` | A section name git does not allow, in the git dialect |

`INI0006`, `INI0007` and `INI0008` depend on several entries. [IniSyntaxTree.GetDiagnostics](cref:Meziantou.Framework.Language.Ini.IniSyntaxTree.GetDiagnostics) reports them, but no node carries them, so `ContainsDiagnostics` does not tell about them.

The tree of an edited document, from [WithRoot](cref:Meziantou.Framework.Language.Ini.IniSyntaxTree.WithRoot) or [Create](cref:Meziantou.Framework.Language.Ini.IniSyntaxTree.Create), reports the diagnostics of the edited text, which it parses the first time you ask for them.

## Limitations

- Without escapes, a value that needs quotes and holds both kinds of quote, or a value with a line break without [AllowMultilineValues](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowMultilineValues), cannot be written.
- The git dialect reads `[section] key = value`, which git allows, as a header followed by skipped text.
- Keys are separated from values by `=` or `:` only, so a key cannot hold `=`, nor `:` unless [AllowColonSeparator](cref:Meziantou.Framework.Language.Ini.IniParseOptions.AllowColonSeparator) is off.
- A `\` at the end of a line continues a value in the git dialect only. In a systemd unit, `ExecStart=/bin/a \` has the value `/bin/a \`, and the line below it is read as another property, usually without a diagnostic.
- With [Anywhere](cref:Meziantou.Framework.Language.Ini.IniInlineCommentMode.Anywhere), `;` and `#` also start a comment in a name: `[C#]` is the section `C`, reported as not closed.
- [WithChanges](cref:Meziantou.Framework.Language.Ini.IniSyntaxTree.WithChanges) parses the whole text again.
