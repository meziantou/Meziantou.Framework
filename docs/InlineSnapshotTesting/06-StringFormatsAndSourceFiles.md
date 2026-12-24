---
title: String formats and source files
description: Choose the C# string literals the snapshots are written with, and how the source file is edited.
---

When the library writes a snapshot, it edits the source file of the test: it replaces the expected string of the call, or adds it when it is missing. These settings control how.

## String formats

[AllowedStringFormats](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotSettings.AllowedStringFormats) lists the C# string literals the library may write, as [CSharpStringFormats](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats) flags:

| Flag | Literal |
| --- | --- |
| [Quoted](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats.Quoted) | `"Name: meziantou"`, for a single line without escape sequences |
| [Verbatim](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats.Verbatim) | `@"..."`, for several lines, backslashes or quotes |
| [Raw](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats.Raw) | A raw string literal, `"""..."""`, indented like the calling code (C# 11 or later) |
| [LeftAlignedRaw](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats.LeftAlignedRaw) | A raw string literal whose content and closing quotes start at the first column of the file |
| [DetermineFeatureFromPdb](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats.DetermineFeatureFromPdb) | Reads the C# version of the project from the PDB, and does not use a literal it does not support. Requires a portable PDB |

The default, [CSharpStringFormats.Default](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats.Default), is `Quoted | Verbatim | Raw | DetermineFeatureFromPdb`: a quoted string for a simple single line, and for several lines a raw string when the project uses C# 11 or later, a verbatim string otherwise.

<!-- ref:../../tests/Meziantou.Framework.InlineSnapshotTesting.Tests/InlineSnapshotTests.cs;region=InlineSnapshot_AllowedStringFormats;format=md-fenced-code-block;dedent=true -->
```csharp
InlineSnapshot
    .WithSettings(settings => settings.AllowedStringFormats = CSharpStringFormats.Quoted | CSharpStringFormats.Verbatim | CSharpStringFormats.Raw)
    .Validate(new { Name = "meziantou" }, "Name: meziantou");
```
<!-- endref -->

With [Raw](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats.Raw) only, even a single line is written as a raw string:

<!-- ref:../../tests/Meziantou.Framework.InlineSnapshotTesting.Tests/InlineSnapshotTests.cs;region=InlineSnapshot_RawString;format=md-fenced-code-block;dedent=true -->
```csharp
InlineSnapshot
    .WithSettings(settings => settings.AllowedStringFormats = CSharpStringFormats.Raw)
    .Validate(new object(), """
        {}
        """);
```
<!-- endref -->

With [LeftAlignedRaw](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats.LeftAlignedRaw), the content and the closing quotes of the snapshot start at the first column of the file, whatever the indentation of the calling code:

<!-- ref:../../tests/Meziantou.Framework.InlineSnapshotTesting.Tests/InlineSnapshotTests.cs;region=InlineSnapshot_LeftAlignedRawString;format=md-fenced-code-block -->
```csharp
        InlineSnapshot
            .WithSettings(settings => settings.AllowedStringFormats = CSharpStringFormats.LeftAlignedRaw)
            .Validate(new object(), """
{}
""");
```
<!-- endref -->

### Values a format cannot write

Only a quoted string can escape characters. The library writes the value with the first allowed format that keeps it:

- **Invisible characters** (control and format characters, such as an ANSI escape sequence, a zero-width space or a tag character) and the Unicode newline characters (`\u0085`, `\u2028`, `\u2029`) are written as escape sequences in a quoted string when [Quoted](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats.Quoted) is allowed.
- **Unpaired UTF-16 surrogates** cannot be stored by any file encoding. Without [Quoted](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats.Quoted), the update fails with an [InlineSnapshotException](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotException) and the source file is not changed.
- **A raw string is not exact.** Its lines end with the line ending of the source file, and the library leaves the lines that contain only whitespace empty. The library uses a raw string only when the [SnapshotComparer](03-Settings.md#comparing-snapshots) considers its compiled value equal to the actual value. With [SnapshotComparer.Default](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotComparer.Default), which ignores these differences, a multi-line value is always a raw string. With [SnapshotComparer.Ordinal](cref:Meziantou.Framework.InlineSnapshotTesting.SnapshotComparer.Ordinal), a value with whitespace-only lines is written as a verbatim string, and a value whose line endings differ from the ones of the file (`\r\n` in a file that uses `\n`, or a lone `\r`) as a quoted string with escape sequences: git and editors may convert the line endings of the file, so a verbatim string cannot keep them. When none of the allowed formats can keep the value, the update fails and asks you to allow [Quoted](cref:Meziantou.Framework.InlineSnapshotTesting.CSharpStringFormats.Quoted).

## Indentation, line endings and encoding

By default, the indentation, the line endings and the encoding are detected from the source file, so an edit looks like the code around it. Set [Indentation](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotSettings.Indentation), [EndOfLine](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotSettings.EndOfLine) and [FileEncoding](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotSettings.FileEncoding) to choose them:

<!-- ref:../../tests/Meziantou.Framework.InlineSnapshotTesting.Tests/InlineSnapshotTests.cs;region=InlineSnapshot_FileFormat;format=md-fenced-code-block;dedent=true -->
```csharp
InlineSnapshot
    .WithSettings(settings =>
    {
        settings.Indentation = "    ";
        settings.EndOfLine = "\r\n";
        settings.FileEncoding = Encoding.UTF8;
    })
    .Validate(new { Name = "meziantou" }, "Name: meziantou");
```
<!-- endref -->

The indentation is the one of the first indented line of code: comments and the content of multi-line strings are ignored.

### Files that are not encoded in UTF-8

Without [FileEncoding](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotSettings.FileEncoding), a file is read with the encoding of its byte order mark, or as UTF-8 when it has none. The C# compiler accepts other encodings, such as Windows-1252, with the `<CodePage>` property of the project or from the settings of Windows. The library does not guess them: when a source file is not valid UTF-8, the update fails, and the file is not modified. Convert the file to UTF-8, or set the encoding:

<!-- ref:../../tests/Meziantou.Framework.InlineSnapshotTesting.Tests/InlineSnapshotTests.cs;region=InlineSnapshot_FileEncoding;format=md-fenced-code-block;dedent=true -->
```csharp
InlineSnapshot
    .WithSettings(settings => settings.FileEncoding = Encoding.Latin1)
    .Validate(new { Name = "meziantou" }, "Name: meziantou");
```
<!-- endref -->

The setting only applies to the files that have no byte order mark: a file keeps its encoding and its byte order mark when it is updated. The update also fails, without modifying the file, when the encoding cannot represent a character of the snapshot.

## How the call is found

The library finds the call to update from the `[CallerFilePath]` and `[CallerLineNumber]` that the compiler passes to [Validate](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshot.Validate), and parses the source file to find the expected argument of that call.

- **The source file must be on disk.** The tests must run where the source code is, from a build of that code. Otherwise, the update fails and the message gives the path of the missing file.
- **The PDB is used to check the location.** By default ([ValidateSourceFilePathUsingPdbInfoWhenAvailable](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotSettings.ValidateSourceFilePathUsingPdbInfoWhenAvailable)), the file is checked against the call stack read from the PDB, and the update fails when they differ, which may happen with a Release build. Set the property to `false` to skip the check. [ValidateLineNumberUsingPdbInfoWhenAvailable](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotSettings.ValidateLineNumberUsingPdbInfoWhenAvailable), disabled by default, also checks the line. The PDB gives the line where the expression starts, and `[CallerLineNumber]` the line of the call, which differ when the expression spans several lines.
- **Deterministic paths are mapped back to the disk.** See [Deterministic source paths](03-Settings.md#deterministic-source-paths).
- **The snapshot must be a literal.** Only a string literal or `null` can be updated. When the argument is another expression, such as a constant or a concatenation, the update fails and the message shows the expression.
- **The expected argument must still hold the old value.** If the source file changed since the build, so that the argument no longer contains the expected value the test ran with, the update fails instead of editing the wrong code.
- **The call must be in the member that made it.** A call on the recorded line is only updated when it is in the member, and the type, that made the call. The PDB contains the hash of the source files, so the library knows when the file changed since the build. It then searches the calling member for the old snapshot, whatever the line. When several calls may be the one to update, including the ones whose snapshot is not a literal, the update fails: rebuild the project and run the test again.
- **Several test processes can update the same file.** A test project that targets several frameworks runs one process per framework: the processes take turns to edit a file, and share the edits they make, so that each one knows where its calls moved. The value must be the same in every process: when a process already updated a call with a different value, the update fails.

When the call cannot be updated, or the file cannot be written, the test fails with the reason and the snapshot difference, so you can copy the value yourself.

The library keeps the locks, the recent edits and the temporary copies of the source files in a `Meziantou.Framework.InlineSnapshotTesting` folder of the temporary folder. On Linux and macOS, the name of the folder ends with the identifier of the user, and only this user can access it. The update fails when the folder belongs to another user.

A helper method that calls [Validate](cref:Meziantou.Framework.InlineSnapshotTesting.InlineSnapshot.Validate) must say which of its parameters holds the snapshot and forward the caller information. See [Helper methods](07-HelperMethods.md).
