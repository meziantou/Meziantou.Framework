---
title: GitLab sections
description: Read the sections of a GitLab CODEOWNERS file, their default owners, their reviewer count and roles.
---

GitLab groups the entries of a CODEOWNERS file in sections. Parse the file with [CodeOwnersDialect.GitLab](cref:Meziantou.Framework.CodeOwners.CodeOwnersDialect.GitLab) to read them; with [CodeOwnersDialect.GitHub](cref:Meziantou.Framework.CodeOwners.CodeOwnersDialect.GitHub), a section header is a pattern.

## Read the sections

Each entry has the [Section](cref:Meziantou.Framework.CodeOwners.CodeOwnersEntry.Section) it belongs to, or `null` for the entries before the first section header:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_SectionDefaultOwners;format=md-fenced-code-block;dedent=true -->
```csharp
var file = CodeOwnersFile.Parse("""
    [Backend][2] @backend-team
    *.cs
    /src/Api/ @api-team

    ^[Docs] @@maintainers
    *.md
    """, CodeOwnersDialect.GitLab);

// A pattern without owners gets the default owners of its section
Assert.Equal("backend-team", file.Entries[0].Owners[0].Name);
Assert.Equal("api-team", file.Entries[1].Owners[0].Name);

CodeOwnersSection backend = file.Entries[0].Section!;
Assert.Equal("Backend", backend.Name);
Assert.Equal(2, backend.RequiredReviewerCount);
Assert.True(backend.IsMandatory);

// "^" makes the section optional
CodeOwnersEntry markdown = file.Entries[2];
Assert.True(markdown.IsOptional);
Assert.Equal(CodeOwnerType.Role, markdown.Owners[0].Type);
```
<!-- endref -->

The header of a section can hold:

| Syntax | Property |
| --- | --- |
| `[Name]` | `Name` |
| `^[Name]` | [IsOptional](cref:Meziantou.Framework.CodeOwners.CodeOwnersSection.IsOptional) is `true`, and [IsMandatory](cref:Meziantou.Framework.CodeOwners.CodeOwnersSection.IsMandatory) is `false`: the owners are asked for a review, but their approval is not required |
| `[Name][2]` | [RequiredReviewerCount](cref:Meziantou.Framework.CodeOwners.CodeOwnersSection.RequiredReviewerCount) is `2`. It is `1` when the header declares no count, or declares `0`: GitLab requires at least one approval |
| `[Name] @owner other@example.com` | [DefaultOwners](cref:Meziantou.Framework.CodeOwners.CodeOwnersSection.DefaultOwners), and [HasDefaultOwners](cref:Meziantou.Framework.CodeOwners.CodeOwnersSection.HasDefaultOwners) is `true` |

[CodeOwnersEntry.IsOptional](cref:Meziantou.Framework.CodeOwners.CodeOwnersEntry.IsOptional) is `true` when the entry is in an optional section. It takes the other sections with the same name into account: see [Sections with the same name](#sections-with-the-same-name). An optional section keeps the count written in its header, even though no approval is required.

## Default owners

The owners written after the name of a section are its default owners. An entry of the section with nothing after its pattern gets them, and an entry that declares owners keeps its own. An entry followed by a `#` does not get them: see [Inline comments](03-EntriesAndOwners.md#inline-comments). In the example, `*.cs` is owned by `backend-team`, and `/src/Api/` by `api-team` only.

The space before the default owners is optional: `[Docs]@docs-team` and `[Docs] @docs-team` are the same section. A token that starts with `[` or `#` ends the list. Any other token without an owner makes the file invalid. GitLab only reads ASCII letters, digits, `_`, `-`, `.`, `/` and `@` in the default owners, so an address such as `first+last@example.com` is an error in a header, but not after a pattern.

## Roles

In the GitLab dialect, an owner can be a role: `@@developer`, `@@maintainer` or `@@owner`, singular or plural. Its [Type](cref:Meziantou.Framework.CodeOwners.CodeOwner.Type) is [CodeOwnerType.Role](cref:Meziantou.Framework.CodeOwners.CodeOwnerType.Role), and its `Name` is the role as written, without `@@`:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_Role;format=md-fenced-code-block;dedent=true -->
```csharp
CodeOwnersFile file = CodeOwnersFile.Parse("*.md @@maintainers", CodeOwnersDialect.GitLab);
Assert.Equal(CodeOwnerType.Role, file.Entries[0].Owners[0].Type);
Assert.Equal("maintainers", file.Entries[0].Owners[0].Name);
```
<!-- endref -->

Any other word after `@@` makes the file invalid, and so does `@@` in the GitHub dialect.

## Sections with the same name

Each header creates its own [CodeOwnersSection](cref:Meziantou.Framework.CodeOwners.CodeOwnersSection), even when an earlier header has the same name, and the entries keep the section they were written in. Group the entries by `Section.Name` to see all the entries of a name together.

When it matches a path, GitLab merges the sections with the same name, ignoring case with the rules of Unicode (`[Straße]` and `[STRASSE]` are the same name), and so do [FindEntries](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile.FindEntries) and [GetOwners](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile.GetOwners). See [Sections](06-MatchingPaths.md#sections).

The merged section is optional only when all its entries are written under an optional header. If one of them is not, the approval is required, and [CodeOwnersEntry.IsOptional](cref:Meziantou.Framework.CodeOwners.CodeOwnersEntry.IsOptional) is `false` for all the entries of the section. [CodeOwnersSection.IsOptional](cref:Meziantou.Framework.CodeOwners.CodeOwnersSection.IsOptional) only describes the header:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_MergedOptionalSection;format=md-fenced-code-block;dedent=true -->
```csharp
var file = CodeOwnersFile.Parse("""
    [Docs]
    *.md @docs-team

    ^[Docs]
    /guides/ @writers
    """, CodeOwnersDialect.GitLab);

// The header of the entry is optional, but the merged section is required
CodeOwnersEntry entry = Assert.Single(file.FindEntries("guides/index.md"));
Assert.True(entry.Section!.IsOptional);
Assert.False(entry.IsOptional);
```
<!-- endref -->

A header without entries does not make the section required, and neither does an entry that a later entry with the same pattern [replaces](06-MatchingPaths.md#sections).
