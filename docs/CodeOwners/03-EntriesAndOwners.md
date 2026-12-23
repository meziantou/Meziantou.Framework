---
title: Entries and owners
description: Read the pattern and the owners of each entry, find the owners of a path, and write entries back.
---

## Read the owners of an entry

Each owner is a [CodeOwner](cref:Meziantou.Framework.CodeOwners.CodeOwner): its [Type](cref:Meziantou.Framework.CodeOwners.CodeOwner.Type) says how it is written, and its [Name](cref:Meziantou.Framework.CodeOwners.CodeOwner.Name) is the identifier without the leading `@`:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_Parse;format=md-fenced-code-block;dedent=true -->
```csharp
CodeOwnersFile file = CodeOwnersFile.Parse("* @user1 docs@example.com", CodeOwnersDialect.GitHub);
Assert.Equal("*", file.Entries[0].Pattern);
Assert.Equal(CodeOwnerType.Username, file.Entries[0].Owners[0].Type);
Assert.Equal("user1", file.Entries[0].Owners[0].Name);
Assert.Equal(CodeOwnerType.EmailAddress, file.Entries[0].Owners[1].Type);
Assert.Equal("docs@example.com", file.Entries[0].Owners[1].Name);
```
<!-- endref -->

| [CodeOwnerType](cref:Meziantou.Framework.CodeOwners.CodeOwnerType) | Written as | [Name](cref:Meziantou.Framework.CodeOwners.CodeOwner.Name) |
| --- | --- | --- |
| [Username](cref:Meziantou.Framework.CodeOwners.CodeOwnerType.Username) | `@user` or `@org/team` | `user`, `org/team` |
| [EmailAddress](cref:Meziantou.Framework.CodeOwners.CodeOwnerType.EmailAddress) | `user@example.com` | `user@example.com` |
| [Role](cref:Meziantou.Framework.CodeOwners.CodeOwnerType.Role) | `@@developer`, `@@maintainer`, `@@owner` (GitLab only) | `developer`, `maintainer`, `owner` |

The parser does not check that a user, a team or an address exists: it only checks the syntax. A token that is neither a username nor an email address makes the file invalid, and so does a name that no user or team can have: the names are made of ASCII letters, digits, `_`, `-` and `.`, and `/` separates their parts, which do not start with a `-`. For example, `@user1,` is an error, because owners are separated by spaces. GitLab ignores the punctuation after an email address and the `.` after a name, and so does the GitLab dialect: `docs@example.com,` is the address `docs@example.com`, and `@user1.` is the user `user1`. See [Handling errors](05-HandlingErrors.md).

## Find the owners of a path

Entries are in the order of the file, and CODEOWNERS resolution is last-match-wins: a path is owned by the last entry whose pattern matches it. [GetOwners](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile.GetOwners) returns the owners of a path, and [FindEntries](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile.FindEntries) the entries that own it:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_LastMatchWins;format=md-fenced-code-block;dedent=true -->
```csharp
var file = CodeOwnersFile.Parse("""
    * @user1
    *.md @docs-team
    CHANGELOG.md
    """, CodeOwnersDialect.GitHub);

Assert.Equal("user1", Assert.Single(file.GetOwners("src/Program.cs")).Name);
Assert.Equal("docs-team", Assert.Single(file.GetOwners("docs/README.md")).Name);

// The last matching entry wins: CHANGELOG.md matches the 3 patterns, and the last one has no owners
CodeOwnersEntry entry = Assert.Single(file.FindEntries("CHANGELOG.md"));
Assert.Equal("CHANGELOG.md", entry.Pattern);
Assert.Empty(file.GetOwners("CHANGELOG.md"));
```
<!-- endref -->

- The path is the path of a file, relative to the root of the repository, with `/` as the separator. A leading `/` is ignored, and the comparison is case-sensitive.
- The patterns are matched with the rules of the dialect the file was parsed with. With GitLab, a path can have an owning entry in each section. See [Matching paths](06-MatchingPaths.md).
- [GetOwners](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile.GetOwners) returns an empty list both when no entry matches the path and when the matching entry leaves it unowned. Use [FindEntries](cref:Meziantou.Framework.CodeOwners.CodeOwnersFile.FindEntries) to tell them apart.

## Patterns without owners

An entry without owners has an empty [Owners](cref:Meziantou.Framework.CodeOwners.CodeOwnersEntry.Owners) list: the entry explicitly leaves its pattern unowned. As resolution is last-match-wins, the paths it matches have no owners, even when a previous entry matches them too:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_UnownedPattern;format=md-fenced-code-block;dedent=true -->
```csharp
var file = CodeOwnersFile.Parse("""
    * @org/maintainers
    /generated/ # Nobody owns the generated files
    """, CodeOwnersDialect.GitHub);

CodeOwnersEntry generated = file.Entries[1];
Assert.Equal("/generated/", generated.Pattern);
Assert.Empty(generated.Owners);
```
<!-- endref -->

- A line that starts with `#` is a comment. With GitHub, a `#` after the pattern starts a comment too. With GitLab, the owners that follow the `#` are read: see [Inline comments](#inline-comments).
- In a GitLab section that has default owners, an entry without owners gets the default owners of the section instead. See [Default owners](04-GitLabSections.md#default-owners).

## Inline comments

GitHub ignores the text that follows a `#` after the pattern. GitLab does not support inline comments: it reads the owners in the text, and ignores the other words. The parser does the same for each dialect:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_InlineComments;format=md-fenced-code-block;dedent=true -->
```csharp
const string Content = """
    *.rb @ruby-team # approved by @alice
    """;

// GitHub ignores the comment
var github = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitHub);
Assert.Equal(["ruby-team"], github.GetOwners("app.rb").Select(owner => owner.Name));

// GitLab has no inline comments: it reads the owners after the '#'
var gitlab = CodeOwnersFile.Parse(Content, CodeOwnersDialect.GitLab);
Assert.Equal(["ruby-team", "alice"], gitlab.GetOwners("app.rb").Select(owner => owner.Name));
```
<!-- endref -->

- With GitLab, the words after the `#` never make the file invalid. The owners are found as in the rest of the line, so `# ask @alice, please` gives the owner `alice`: see [Owners with punctuation](#owners-with-punctuation).
- With GitLab, an entry whose comment has no owners, such as `*.md # nobody`, has no owners, even in a section that has default owners.
- The `#` must follow a space or a tab. With GitHub, `@user#1` is not a valid owner. With GitLab, it is the owner `user`.

## Owners with punctuation

GitHub and GitLab do not find the owners of a line the same way. With GitHub, each word is an owner, or an error. GitLab searches the owners in each word, and ignores the rest of the word:

| Text | GitHub | GitLab |
| --- | --- | --- |
| `@user,` | Error | `user` |
| `@org/` | Error | `org` |
| `docs@example.com,` | `docs@example.com,` | `docs@example.com` |
| `@user1,@user2` | Error | `user1`, `user1,@user2` and `user2` |
| `(@user)` | `(@user)` | `(@user` and `user` |
| `@user.git` | `user.git` | `user.gi` |

- As on GitLab, a `@` in the middle of a word can be both the start of a username and a part of an email address, so `@user1,@user2` also gives the address `user1,@user2`. Separate the owners with spaces.
- A word where GitLab finds no owner, such as `docs-team` or `@-user`, makes the file invalid, unless it follows a `#`.
- An owner that is written several times on a line is only once in the list with GitLab.

## Escaped patterns

A backslash escapes the next character of a pattern, so that a pattern can contain a space, start with `#` (GitLab only), or match a `*` literally. The [Pattern](cref:Meziantou.Framework.CodeOwners.CodeOwnersEntry.Pattern) property holds the pattern without the backslashes:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_EscapedPattern;format=md-fenced-code-block;dedent=true -->
```csharp
var file = CodeOwnersFile.Parse("""
    /docs/User\ Guide.md @docs-team
    \#notes.txt @user1
    """, CodeOwnersDialect.GitLab);

// The backslashes are removed from the pattern
Assert.Equal("/docs/User Guide.md", file.Entries[0].Pattern);
Assert.Equal("#notes.txt", file.Entries[1].Pattern);
```
<!-- endref -->

GitHub does not support a `\#` at the start of a pattern. The library reads it as a `#` with both dialects: see [Limitations](07-Limitations.md).

With GitLab, a space that follows a backslash is always a part of the pattern, even when this backslash is escaped: `a\\ @user1` is a pattern without owners.

A backslash at the end of a line does not join the next line: an entry never spans several lines. Matching uses the pattern as written, so `\*.md` only matches a file named `*.md`.

## Write entries back

`ToString` returns a value as written in a CODEOWNERS file of the dialect it was parsed with. The pattern keeps the backslashes it was written with, so the text can be parsed back to an entry that matches the same paths:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_ToString;format=md-fenced-code-block;dedent=true -->
```csharp
var file = CodeOwnersFile.Parse("""
    [Docs][2] @docs-team
    /docs/User\ Guide.md @writer docs@example.com
    """, CodeOwnersDialect.GitLab);

CodeOwnersEntry entry = file.Entries[0];
Assert.Equal("/docs/User Guide.md", entry.Pattern);

// ToString writes the values back in the CODEOWNERS syntax, escaping the pattern again
Assert.Equal("""/docs/User\ Guide.md @writer docs@example.com""", entry.ToString());
Assert.Equal("@writer", entry.Owners[0].ToString());
Assert.Equal("[Docs][2] @docs-team", entry.Section?.ToString());
```
<!-- endref -->

- [CodeOwnersEntry.ToString](cref:Meziantou.Framework.CodeOwners.CodeOwnersEntry.ToString) returns the pattern, as written in the file, and the owners. The section header is not part of the entry: write [CodeOwnersSection.ToString](cref:Meziantou.Framework.CodeOwners.CodeOwnersSection.ToString) on the line before.
- [CodeOwner.ToString](cref:Meziantou.Framework.CodeOwners.CodeOwner.ToString) returns `@user`, `@@role` or the email address.
- Comments are not kept, and an entry that got the default owners of its section writes them on its own line.
- With GitLab, an exclusion such as `!*.md` has no owners, and the text that follows it is not kept: see [Exclusions](06-MatchingPaths.md#exclusions).
- An entry without owners in a section that has default owners ends with a `#`, as in `*.md #`. Without it, the entry would get the default owners when the text is parsed.

## Compare entries

[CodeOwnersEntry](cref:Meziantou.Framework.CodeOwners.CodeOwnersEntry), [CodeOwner](cref:Meziantou.Framework.CodeOwners.CodeOwner) and [CodeOwnersSection](cref:Meziantou.Framework.CodeOwners.CodeOwnersSection) have value equality: two entries are equal when they have the same pattern, the same owners in the same order, equal sections, and the same dialect. The patterns are compared as written in the file, with their backslashes, so equal entries always match the same paths:

<!-- ref:../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs;region=CodeOwners_CompareEntries;format=md-fenced-code-block;dedent=true -->
```csharp
var file = CodeOwnersFile.Parse("""
    foo*bar @team
    foo\*bar @team
    foo*bar @team # comment
    """, CodeOwnersDialect.GitHub);

// The patterns only differ by a backslash, but they do not match the same paths
Assert.Equal(file.Entries[0].Pattern, file.Entries[1].Pattern);
Assert.NotEqual(file.Entries[0], file.Entries[1]);

Assert.Equal(file.Entries[0], file.Entries[2]);
```
<!-- endref -->

- Comments and the spacing between the pattern and the owners are not part of the entry.
- The dialect is compared because the same pattern can match other paths with the other dialect. See [GitLab](06-MatchingPaths.md#gitlab).
- The backslashes are compared even when they have no effect: `foo\bar` and `foobar` match the same paths, but are not equal.
- The `==` and `!=` operators compare the same way.
