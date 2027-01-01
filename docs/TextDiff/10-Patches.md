---
title: Patches
description: Read unified diffs, such as the output of git diff, and apply them to a text.
---

[UnifiedDiff](cref:Meziantou.Framework.UnifiedDiff) reads and applies diffs in the unified format, the format of `diff -u` and `git diff`. To write one, see [Write a unified diff](09-DisplayingADiff.md#write-a-unified-diff).

## Apply a patch

[UnifiedDiff.Apply](cref:Meziantou.Framework.UnifiedDiff.Apply) applies a patch of one file to a text and returns the patched text:

<!-- ref:../../tests/Meziantou.Framework.TextDiff.Tests/TextDiffTests.cs;region=TextDiff_ApplyPatch;format=md-fenced-code-block;dedent=true -->
```csharp
var patch = UnifiedDiff.Create("one\ntwo\nthree\n", "one\n2\nthree\n").ToString();

// A line was added at the start since the patch was made: the hunk still applies, one line further down
var patched = UnifiedDiff.Apply("zero\none\ntwo\nthree\n", patch);

Assert.Equal("zero\none\n2\nthree\n", patched);
```
<!-- endref -->

- The context and deleted lines of a hunk must match the text exactly, line terminators included.
- When a hunk does not match at the line its header gives, it is applied at the closest line where it matches, as `patch` does when lines were added or removed elsewhere. The hunks apply in order, each after the previous one.
- `\ No newline at end of file` is honored both ways: a marked context or deleted line matches only the last line of a text that has no line feed at its end, and a marked added line is written without a line feed.
- Two lines are never joined. A hunk whose last new line is marked applies only at the end of the text, and a hunk cannot add lines after a last line without a line feed: it fails like a hunk that does not match.
- A hunk without context and deleted lines has nothing to match, so it is not searched for: it applies at the line its header gives, and fails when the text ends before this line. When its last line is marked, this line must be the end of the text, so a patch that creates a file fails on a text that is not empty.
- The time to find a hunk grows linearly with the size of the text and of the hunk. To bound the time spent on the patches of your users, pass a `CancellationToken`.

When a hunk matches nowhere, [Apply](cref:Meziantou.Framework.UnifiedDiff.Apply) throws a [UnifiedDiffApplyException](cref:Meziantou.Framework.UnifiedDiffApplyException) whose [HunkIndex](cref:Meziantou.Framework.UnifiedDiffApplyException.HunkIndex) is the failing hunk; the text is not changed:

<!-- ref:../../tests/Meziantou.Framework.TextDiff.Tests/TextDiffTests.cs;region=TextDiff_ApplyPatchConflict;format=md-fenced-code-block;dedent=true -->
```csharp
var patch = UnifiedDiff.Create("one\ntwo\nthree\n", "one\n2\nthree\n").ToString();

// The line the hunk deletes changed: the hunk no longer matches
var exception = Assert.Throws<UnifiedDiffApplyException>(() => UnifiedDiff.Apply("one\nTWO\nthree\n", patch));

Assert.Equal(0, exception.HunkIndex);
```
<!-- endref -->

## Read a patch

[UnifiedDiff.Parse](cref:Meziantou.Framework.UnifiedDiff.Parse) reads every file of a patch. The lines outside the files, such as the `diff --git` and `index` lines of git, are skipped:

<!-- ref:../../tests/Meziantou.Framework.TextDiff.Tests/TextDiffTests.cs;region=TextDiff_ParsePatch;format=md-fenced-code-block;dedent=true -->
```csharp
var patch =
    "diff --git a/greeting.txt b/greeting.txt\n" +
    "index 3b18e51..a042389 100644\n" +
    "--- a/greeting.txt\n" +
    "+++ b/greeting.txt\n" +
    "@@ -1,2 +1,2 @@ Greetings\n" +
    " Hello\n" +
    "-World\n" +
    "+There\n";

var files = UnifiedDiff.Parse(patch);

var file = files[0];
Assert.Equal("a/greeting.txt", file.OldFileName);
Assert.Equal("b/greeting.txt", file.NewFileName);

var hunk = file.Hunks[0];
Assert.Equal(1, hunk.OldStart);
Assert.Equal(2, hunk.OldLineCount);
Assert.Equal("Greetings", hunk.SectionHeading);
Assert.Equal("@@ -1,2 +1,2 @@ Greetings", hunk.Header);
Assert.Equal([TextDiffOperation.Equal, TextDiffOperation.Delete, TextDiffOperation.Insert], hunk.Lines.Select(line => line.Operation));
Assert.Equal(["Hello\n", "World\n", "There\n"], hunk.Lines.Select(line => line.Text));

Assert.Equal("Hello\nThere\n", file.Apply("Hello\nWorld\n"));
```
<!-- endref -->

- A file starts at a `---` line followed by a `+++` line. The names exclude the timestamp `diff` writes after a tab. A name between quotes, as git writes the names with special characters (`"a/b\nc"`), is read without its quotes and its escapes, unless its bytes are not UTF-8: it is then kept as it is written. Match them against your files yourself: the `a/` and `b/` prefixes of git are kept.
- [UnifiedDiffFile.Apply](cref:Meziantou.Framework.UnifiedDiffFile.Apply) applies one file of a multi-file patch; [UnifiedDiff.Apply](cref:Meziantou.Framework.UnifiedDiff.Apply) throws an `ArgumentException` when the patch does not hold exactly one file.
- [OldStart](cref:Meziantou.Framework.UnifiedDiffHunk.OldStart) and [NewStart](cref:Meziantou.Framework.UnifiedDiffHunk.NewStart) are 1-based. For an empty range, they give the line before it, as in the `@@` line.
- Each [UnifiedDiffLine](cref:Meziantou.Framework.UnifiedDiffLine) has an [Operation](cref:Meziantou.Framework.UnifiedDiffLine.Operation) ([Equal](cref:Meziantou.Framework.TextDiffOperation.Equal) for context) and a [Text](cref:Meziantou.Framework.UnifiedDiffLine.Text) that ends with `\n`, unless it is marked `\ No newline at end of file`.
- [Header](cref:Meziantou.Framework.UnifiedDiffHunk.Header) is the `@@` line of a hunk, with its section heading. Use it to display the hunks in your own format.
- `ToString` writes a file or a hunk back in the unified format. A name that contains a control character, such as a tab or a line feed, or that would be read as a quoted name is written between quotes, so it is read back as it was.
- A malformed hunk throws a `FormatException` that gives the line number: an invalid `@@` line, a line with an unknown prefix, fewer lines than the header gives, an old or a new line after the one marked `\ No newline at end of file` as the last one of its text, or an empty line before the `@@` line. The combined diffs that git writes for merges, whose hunks start with `@@@`, are not supported and throw it too. A patch with CRLF line terminators is read: the `\r` belongs to the lines of the hunks, as in the files it patches.
