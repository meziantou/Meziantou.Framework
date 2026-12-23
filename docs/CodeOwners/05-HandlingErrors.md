---
title: Handling errors
description: Catch or test for an invalid CODEOWNERS file, read the kind and the location of the error, and parse a span.
---

## Catch the exception

[Parse](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile.Parse) throws a [CodeOwnersParseException](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseException) when the file is invalid. Its [Error](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseException.Error) says what is wrong and where, and its message describes both:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_ParseException;format=md-fenced-code-block;dedent=true -->
```csharp
var ex = Assert.Throws<CodeOwnersParseException>(() => CodeOwnersFile.Parse("[Section\n* @user1", CodeOwnersDialect.GitLab));
Assert.Equal(CodeOwnersParseErrorKind.UnterminatedSectionHeader, ex.Error.Kind);
Assert.Equal(1, ex.Error.LineNumber);
Assert.Equal(1, ex.Error.LinePosition);
Assert.Equal("The CODEOWNERS file is invalid at line 1, position 1: the section header is not terminated by ']'", ex.Message);
```
<!-- endref -->

Parsing stops at the first error, so a file with several errors reports the first one. Fix it and parse again to find the next one.

## Test without throwing

Use [TryParse](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile.TryParse) when an invalid file is expected, for instance in a tool that checks pull requests. The overload with a [CodeOwnersParseError](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseError) reports the same error as the exception, without allocating one:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_TryParse;format=md-fenced-code-block;dedent=true -->
```csharp
var content = "[Section\n* @user1";
if (CodeOwnersFile.TryParse(content, CodeOwnersDialect.GitLab, out CodeOwnersFile? file, out CodeOwnersParseError error))
{
    Assert.Fail("The content is not a valid GitLab CODEOWNERS file");
}
else
{
    Assert.Null(file);
    Assert.Equal("line 1, position 1: the section header is not terminated by ']'", error.ToString());
}
```
<!-- endref -->

When [TryParse](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile.TryParse) returns `false`, the file is `null`: no method returns a partially parsed file. When it returns `true`, the error is `default`, whose [Kind](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseError.Kind) is [None](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseErrorKind.None).

## Read the error

[CodeOwnersParseError](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseError) has the [Kind](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseError.Kind) of the error and its location. [LineNumber](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseError.LineNumber) and [LinePosition](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseError.LinePosition) start at 1, and `ToString` returns them with a description:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_InvalidOwner;format=md-fenced-code-block;dedent=true -->
```csharp
var isValid = CodeOwnersFile.TryParse("*.md @docs-team docs-team", CodeOwnersDialect.GitHub, out _, out CodeOwnersParseError error);

// An owner must start with '@' or be an email address
Assert.False(isValid);
Assert.Equal(CodeOwnersParseErrorKind.InvalidOwner, error.Kind);
Assert.Equal(1, error.LineNumber);
Assert.Equal(17, error.LinePosition);
```
<!-- endref -->

| [CodeOwnersParseErrorKind](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseErrorKind) | Cause |
| --- | --- |
| [UnterminatedSectionHeader](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseErrorKind.UnterminatedSectionHeader) | A section header has no closing `]` on its line (GitLab only) |
| [UnterminatedRequiredReviewerCount](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseErrorKind.UnterminatedRequiredReviewerCount) | A required reviewer count, as in `[Name][2]`, has no closing `]` (GitLab only) |
| [InvalidRequiredReviewerCount](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseErrorKind.InvalidRequiredReviewerCount) | A required reviewer count is not a number (GitLab only) |
| [EmptyOwner](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseErrorKind.EmptyOwner) | An owner is a lone `@` |
| [InvalidOwner](cref:Meziantou.Framework.CodeOwners.CodeOwnersParseErrorKind.InvalidOwner) | An owner is neither `@name` nor an email address, a name is one that no user or team can have, such as `@-user`, or a role is unknown. With GitHub, a name followed by punctuation, such as `@user,`, is an error too: see [Owners with punctuation](03-EntriesAndOwners.md#owners-with-punctuation) |

The section errors only exist in the GitLab dialect: with [CodeOwnersDialect.GitHub](cref:Meziantou.Framework.CodeOwners.CodeOwnersDialect.GitHub), a line that starts with `[` is a pattern. The lines end with `\n` or `\r\n`, and the location counts both. With GitHub, a `\r` alone ends a line too. With GitLab, it is a space.

## Parse a span

[Parse](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile.Parse) and both [TryParse](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile.TryParse) overloads also accept a `ReadOnlySpan<char>`, so content read into a buffer does not have to be turned into a `string` first:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_ParseSpan;format=md-fenced-code-block;dedent=true -->
```csharp
var buffer = new char[4096];
using var reader = new StringReader("*.md @docs-team"); // For instance, File.OpenText("CODEOWNERS")
var length = reader.ReadBlock(buffer);

CodeOwnersFile file = CodeOwnersFile.Parse(buffer.AsSpan(0, length), CodeOwnersDialect.GitHub);
Assert.Equal("*.md", file.Entries[0].Pattern);
```
<!-- endref -->

The parsed [CodeOwnersFile](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile) never references the span: every value it exposes is copied out of it, so the buffer can be reused. Error positions are relative to the start of the span.
