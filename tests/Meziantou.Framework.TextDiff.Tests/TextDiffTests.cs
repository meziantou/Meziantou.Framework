extern alias TextDiffLib;
using System.Net;
using Meziantou.Xunit;
using Diff = TextDiffLib::Meziantou.Framework.TextDiff;
using TextDiffLib::Meziantou.Framework;

namespace Meziantou.Framework.Tests;

// The generated code of the test project declares the Meziantou.Framework.TextDiff.Tests namespace, which hides the
// TextDiff class from this namespace. An alias declared inside the namespace wins over it, so the readme examples can
// use the class name.
using TextDiff = TextDiffLib::Meziantou.Framework.TextDiff;

public sealed class TextDiffTests
{
    private static readonly IReadOnlyList<DiffCorpusCase> LineCorpus =
    [
        new("Identical text", JoinLines("alpha", "beta"), JoinLines("alpha", "beta"), HasDifferences: false),
        new("Insert in the middle", JoinLines("line1", "line3"), JoinLines("line1", "line2", "line3"), HasDifferences: true),
        new("Delete from the beginning", JoinLines("line1", "line2", "line3"), JoinLines("line3"), HasDifferences: true),
        new("Repeated anchors", JoinLines("A", "B", "A", "C"), JoinLines("A", "A", "B", "C"), HasDifferences: true),
        new("Different line endings", "line1\r\nline2\r\nline3", "line1\nline2\nline3", HasDifferences: true),
        new("GNU diffutils sample", JoinLines(
            "The Way that can be told of is not the eternal Way;",
            "The name that can be named is not the eternal name.",
            "The Nameless is the origin of Heaven and Earth;",
            "The Named is the mother of all things.",
            "Therefore let there always be non-being,",
            "  so we may see their subtlety,",
            "And let there always be being,",
            "  so we may see their outcome.",
            "The two are the same,",
            "But after they are produced,",
            "  they have different names."),
            JoinLines(
                "The Nameless is the origin of Heaven and Earth;",
                "The named is the mother of all things.",
                "",
                "Therefore let there always be non-being,",
                "  so we may see their subtlety,",
                "And let there always be being,",
                "  so we may see their outcome.",
                "The two are the same,",
                "But after they are produced,",
                "  they have different names.",
                "They both may be called deep and profound.",
                "Deeper and more profound,",
                "The door of all subtleties!"),
            HasDifferences: true),
    ];

    private static readonly IReadOnlyList<DiffCorpusCase> WordCorpus =
    [
        new("Insert adjective", "the quick fox", "the quick brown fox", HasDifferences: true),
        new("Delete word", "hello beautiful world", "hello world", HasDifferences: true),
        new("Identical", "same words", "same words", HasDifferences: false),
    ];

    private static readonly IReadOnlyList<DiffCorpusCase> CharacterCorpus =
    [
        new("Single character replacement", "abc", "adc", HasDifferences: true),
        new("Prefix insertion", "abc", "xabc", HasDifferences: true),
        new("Identical", "same", "same", HasDifferences: false),
    ];

    private static readonly IReadOnlyList<AlgorithmCase> AlgorithmSpecificCorpus =
    [
        new(
            "Myers repeated anchors",
            TextDiffAlgorithm.Myers,
            JoinLines("A", "B", "A", "C"),
            JoinLines("A", "A", "B", "C"),
            [
                new TextDiffEntry(TextDiffOperation.Equal, "A\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "A\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "B\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "A\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "C"),
            ]),
        new(
            "Patience repeated anchors",
            TextDiffAlgorithm.Patience,
            JoinLines("A", "B", "A", "C"),
            JoinLines("A", "A", "B", "C"),
            [
                new TextDiffEntry(TextDiffOperation.Equal, "A\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "B\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "A\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "B\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "C"),
            ]),
        new(
            "Histogram repeated anchors",
            TextDiffAlgorithm.Histogram,
            JoinLines("A", "B", "A", "C"),
            JoinLines("A", "A", "B", "C"),
            [
                new TextDiffEntry(TextDiffOperation.Equal, "A\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "B\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "A\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "B\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "C"),
            ]),
        new(
            "Hunt-Szymanski repeated anchors",
            TextDiffAlgorithm.HuntSzymanski,
            JoinLines("A", "B", "A", "C"),
            JoinLines("A", "A", "B", "C"),
            [
                new TextDiffEntry(TextDiffOperation.Equal, "A\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "B\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "A\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "B\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "C"),
            ]),
        new(
            "Myers swap middle lines",
            TextDiffAlgorithm.Myers,
            JoinLines("a", "b", "c", "d"),
            JoinLines("a", "c", "b", "d"),
            [
                new TextDiffEntry(TextDiffOperation.Equal, "a\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "c\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "b\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "c\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "d"),
            ]),
        new(
            "Patience swap middle lines",
            TextDiffAlgorithm.Patience,
            JoinLines("a", "b", "c", "d"),
            JoinLines("a", "c", "b", "d"),
            [
                new TextDiffEntry(TextDiffOperation.Equal, "a\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "b\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "c\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "b\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "d"),
            ]),
        new(
            "Histogram swap middle lines",
            TextDiffAlgorithm.Histogram,
            JoinLines("a", "b", "c", "d"),
            JoinLines("a", "c", "b", "d"),
            [
                new TextDiffEntry(TextDiffOperation.Equal, "a\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "b\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "c\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "b\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "d"),
            ]),
        new(
            "Hunt-Szymanski swap middle lines",
            TextDiffAlgorithm.HuntSzymanski,
            JoinLines("a", "b", "c", "d"),
            JoinLines("a", "c", "b", "d"),
            [
                new TextDiffEntry(TextDiffOperation.Equal, "a\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "b\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "c\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "b\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "d"),
            ]),
    ];

    public static IEnumerable<object[]> AllAlgorithms()
    {
        foreach (var algorithm in Enum.GetValues<TextDiffAlgorithm>())
        {
            yield return new object[] { algorithm };
        }
    }

    public static IEnumerable<object[]> AllAlgorithmsLineCorpus()
    {
        foreach (var algorithm in Enum.GetValues<TextDiffAlgorithm>())
        {
            foreach (var testCase in LineCorpus)
            {
                yield return new object[] { algorithm, testCase.Name, testCase.OldText, testCase.NewText, testCase.HasDifferences };
            }
        }
    }

    public static IEnumerable<object[]> AlgorithmSpecificCases()
    {
        foreach (var testCase in AlgorithmSpecificCorpus)
        {
            yield return new object[] { testCase.Algorithm, testCase.Name, testCase.OldText, testCase.NewText, testCase.ExpectedEntries };
        }
    }

    [Fact]
    public void ReadmeExample_BasicUsage()
    {
        #region TextDiff_BasicUsage
        var oldText = "line1\nline2\nline3";
        var newText = "line1\nline2 updated\nline3";

        var result = TextDiff.ComputeDiff(oldText, newText);

        Assert.True(result.HasDifferences);
        Assert.Equal(
            [
                new TextDiffEntry(TextDiffOperation.Equal, "line1\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "line2\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "line2 updated\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "line3"),
            ],
            result.Entries);
        #endregion
    }

    [Fact]
    public void ReadmeExample_RebuildSides()
    {
        #region TextDiff_RebuildSides
        var result = TextDiff.ComputeDiff("Hello\nWorld\n", "hello\nWORLD\nagain\n", new TextDiffOptions { IgnoreCase = true });

        var oldText = string.Concat(result.Entries
            .Where(e => e.Operation is TextDiffOperation.Equal or TextDiffOperation.Delete)
            .Select(e => e.OldText));

        var newText = string.Concat(result.Entries
            .Where(e => e.Operation is TextDiffOperation.Equal or TextDiffOperation.Insert)
            .Select(e => e.NewText));

        Assert.Equal("Hello\nWorld\n", oldText);
        Assert.Equal("hello\nWORLD\nagain\n", newText);
        #endregion
    }

    [Fact]
    public void ReadmeExample_ChunkingAndComparison()
    {
        #region TextDiff_ChunkingAndComparison
        var options = new TextDiffOptions
        {
            Chunker = TextChunker.Words,        // Lines (default), Words, Characters, or custom chunker
            IgnoreCase = true,
            IgnoreWhitespace = true,
            IgnoreEndOfLine = true,
        };

        var result = TextDiff.ComputeDiff("Hello   world\r\n", "hello world\n", options);
        Assert.False(result.HasDifferences);
        #endregion
    }

    [Fact]
    public void ReadmeExample_HierarchyDiff()
    {
        #region TextDiff_HierarchyDiff
        var result = TextDiff.ComputeHierarchyDiff(
            oldText: "line1\nhello world\nline3",
            newText: "line1\nhello brave world\nline3",
            chunkers: [TextChunker.Lines, TextChunker.Words, TextChunker.Characters]);

        // Only the second line changed. The Words chunker refines it into words, without going further
        // down to characters since every word is either equal or inserted.
        Assert.HasCount(3, result.Entries);
        var changedLine = result.Entries[1];
        Assert.Equal(TextDiffHierarchyOperation.Replace, changedLine.Operation);
        Assert.Equal("hello world\n", changedLine.OldText);
        Assert.Equal("hello brave world\n", changedLine.NewText);

        var insertedWords = changedLine.Children
            .Where(child => child.Operation is TextDiffHierarchyOperation.Insert)
            .Select(child => child.NewText)
            .ToArray();
        Assert.Equal(["brave", " "], insertedWords);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Algorithm()
    {
        #region TextDiff_Algorithm
        var options = new TextDiffOptions
        {
            Algorithm = TextDiffAlgorithm.Patience,
        };

        var result = TextDiff.ComputeDiff("A\nB\nA\nC", "A\nA\nB\nC", options);

        Assert.Equal(
            [
                new TextDiffEntry(TextDiffOperation.Equal, "A\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "B\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "A\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "B\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "C"),
            ],
            result.Entries);
        #endregion
    }

    [Fact]
    public void DocumentationExample_WordDiff()
    {
        #region TextDiff_WordDiff
        var options = new TextDiffOptions { Chunker = TextChunker.Words };

        var result = TextDiff.ComputeDiff("the quick fox", "the slow fox", options);

        Assert.Equal(
            [
                new TextDiffEntry(TextDiffOperation.Equal, "the"),
                new TextDiffEntry(TextDiffOperation.Equal, " "),
                new TextDiffEntry(TextDiffOperation.Delete, "quick"),
                new TextDiffEntry(TextDiffOperation.Insert, "slow"),
                new TextDiffEntry(TextDiffOperation.Equal, " "),
                new TextDiffEntry(TextDiffOperation.Equal, "fox"),
            ],
            result.Entries);
        #endregion
    }

    [Fact]
    public void DocumentationExample_LineChunks()
    {
        #region TextDiff_LineChunks
        var chunks = TextChunker.Lines.Chunk("first\r\nsecond\n");

        // Each line keeps its terminator, and the text ends with an empty chunk
        Assert.Equal(["first\r\n", "second\n", ""], chunks);
        #endregion
    }

    [Fact]
    public void DocumentationExample_CustomChunker()
    {
        #region TextDiff_CustomChunkerUsage
        var options = new TextDiffOptions { Chunker = new SentenceChunker() };

        var result = TextDiff.ComputeDiff("Hello world. Goodbye world.", "Hello world. Hi world.", options);

        Assert.Equal(
            [
                new TextDiffEntry(TextDiffOperation.Equal, "Hello world. "),
                new TextDiffEntry(TextDiffOperation.Delete, "Goodbye world."),
                new TextDiffEntry(TextDiffOperation.Insert, "Hi world."),
            ],
            result.Entries);
        #endregion
    }

    [Fact]
    public void DocumentationExample_IgnoreWhitespace()
    {
        #region TextDiff_IgnoreWhitespace
        var options = new TextDiffOptions { IgnoreWhitespace = true };

        // The whitespace at the edges of a line is ignored...
        Assert.False(TextDiff.ComputeDiff("    indented\n", "indented  \n", options).HasDifferences);

        // ...but not the whitespace inside it
        Assert.True(TextDiff.ComputeDiff("a  b\n", "a b\n", options).HasDifferences);
        #endregion
    }

    [Fact]
    public void DocumentationExample_IgnoreEndOfLine()
    {
        #region TextDiff_IgnoreEndOfLine
        var options = new TextDiffOptions { IgnoreEndOfLine = true };

        var result = TextDiff.ComputeDiff("one\r\ntwo\r\n", "one\ntwo\n", options);

        Assert.False(result.HasDifferences);

        // The entries hold the normalized text, not the original "\r\n"
        Assert.Equal(
            [
                new TextDiffEntry(TextDiffOperation.Equal, "one\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "two\n"),
                new TextDiffEntry(TextDiffOperation.Equal, ""),
            ],
            result.Entries);
        #endregion
    }

    [Fact]
    public void DocumentationExample_UnifiedDiff()
    {
        #region TextDiff_UnifiedDiffUsage
        var oldText = "a\nb\nc\nd\ne\nf\ng\nh\n";
        var newText = "a\nb\nC\nd\ne\nf\ng\nh\ni\n";

        var diff = UnifiedDiff.Create(oldText, newText, new UnifiedDiffOptions
        {
            OldFileName = "old.txt",
            NewFileName = "new.txt",
            ContextLines = 1,
        });

        Assert.Equal(
            "--- old.txt\n" +
            "+++ new.txt\n" +
            "@@ -2,3 +2,3 @@\n" +
            " b\n" +
            "-c\n" +
            "+C\n" +
            " d\n" +
            "@@ -8 +8,2 @@\n" +
            " h\n" +
            "+i\n",
            diff.ToString());
        #endregion
    }

    [Theory]
    [InlineData("", "", "")]
    [InlineData("", "a\n", "--- a\n+++ b\n@@ -0,0 +1 @@\n+a\n")]
    [InlineData("a\n", "", "--- a\n+++ b\n@@ -1 +0,0 @@\n-a\n")]
    [InlineData("a\nb\nc\nd\n", "x\na\nb\nc\nd\n", "--- a\n+++ b\n@@ -1,3 +1,4 @@\n+x\n a\n b\n c\n")]
    [InlineData("a\nb", "a\nc", "--- a\n+++ b\n@@ -1,2 +1,2 @@\n a\n-b\n\\ No newline at end of file\n+c\n\\ No newline at end of file\n")]
    [InlineData("a\nb\nc\nd\ne\nf\ng\nh\ni\nj\n", "A\nb\nc\nd\ne\nf\ng\nh\ni\nJ\n", "--- a\n+++ b\n@@ -1,4 +1,4 @@\n-a\n+A\n b\n c\n d\n@@ -7,4 +7,4 @@\n g\n h\n i\n-j\n+J\n")]
    [InlineData("a\nb\nc\nd\ne\nf\ng\nh\n", "A\nb\nc\nd\ne\nf\ng\nH\n", "--- a\n+++ b\n@@ -1,8 +1,8 @@\n-a\n+A\n b\n c\n d\n e\n f\n g\n-h\n+H\n")]
    [InlineData("a\r\nb\r\n", "a\r\nc\r\n", "--- a\n+++ b\n@@ -1,2 +1,2 @@\n a\r\n-b\r\n+c\r\n")]
    [InlineData("a\rb\n", "a\rc\n", "--- a\n+++ b\n@@ -1 +1 @@\n-a\rb\n+a\rc\n")]
    public void UnifiedDiff_Create_MatchesDiffUtils(string oldText, string newText, string expected)
    {
        var patch = UnifiedDiff.Create(oldText, newText).ToString();

        Assert.Equal(expected, patch);
        if (patch.Length > 0)
        {
            Assert.Equal(newText, UnifiedDiff.Apply(oldText, patch));
        }
    }

    [Fact]
    public void UnifiedDiff_Create_NoContext()
    {
        var diff = UnifiedDiff.Create("a\nb\nc\nd\n", "a\nB\nc\nd\nE\n", new UnifiedDiffOptions { ContextLines = 0 });

        Assert.Equal("--- a\n+++ b\n@@ -2 +2 @@\n-b\n+B\n@@ -4,0 +5 @@\n+E\n", diff.ToString());
        Assert.Equal("a\nB\nc\nd\nE\n", diff.Apply("a\nb\nc\nd\n"));
    }

    [Fact]
    public void UnifiedDiff_Create_IdenticalTexts_HasNoHunk()
    {
        var diff = UnifiedDiff.Create("a\nb\n", "a\nb\n");

        Assert.Empty(diff.Hunks);
        Assert.Equal("", diff.ToString());
        Assert.Equal("a\nb\n", diff.Apply("a\nb\n"));
    }

    [Fact]
    public void UnifiedDiff_Create_NegativeContextLines_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>("options", () => UnifiedDiff.Create("a", "b", new UnifiedDiffOptions { ContextLines = -1 }));
    }

    [Theory]
    [InlineData("src/file.txt", "src/file.txt")]
    [InlineData("src\\file name.txt", "src\\file name.txt")]
    [InlineData("caf\u00E9 \"1\"", "caf\u00E9 \"1\"")]
    [InlineData("", "")]
    [InlineData("a/b\nc", "\"a/b\\nc\"")]
    [InlineData("a\tb", "\"a\\tb\"")]
    [InlineData("a\r", "\"a\\r\"")]
    [InlineData("\"a\"", "\"\\\"a\\\"\"")]
    [InlineData("\"a\" b", "\"\\\"a\\\" b\"")]
    [InlineData("\"a", "\"a")]
    [InlineData("\"caf\\351.txt\"", "\"caf\\351.txt\"")]
    [InlineData("a\\\n\u00E9", "\"a\\\\\\n\u00E9\"")]
    [InlineData("\u0001\u0007\u0008\u000B\u000C\u001F\u007F", "\"\\001\\a\\b\\v\\f\\037\\177\"")]
    [InlineData("a\n+++ other\n@@ -1 +1 @@\n-x\n+z\n--- a", "\"a\\n+++ other\\n@@ -1 +1 @@\\n-x\\n+z\\n--- a\"")]
    public void UnifiedDiff_FileName_RoundTrips(string fileName, string written)
    {
        var patch = UnifiedDiff.Create("x\n", "y\n", new UnifiedDiffOptions { OldFileName = fileName, NewFileName = fileName }).ToString();

        Assert.Equal("--- " + written + "\n+++ " + written + "\n@@ -1 +1 @@\n-x\n+y\n", patch);
        var file = Assert.Single(UnifiedDiff.Parse(patch));
        Assert.Equal(fileName, file.OldFileName);
        Assert.Equal(fileName, file.NewFileName);
    }

    [Theory]
    [InlineData("\"a/caf\\303\\251\"", "a/caf\u00E9")]
    [InlineData("\"a/b\\tc\"\t2024-01-01 10:00:00", "a/b\tc")]
    [InlineData("\"a b\" 2024-01-01", "a b")]
    [InlineData("\"a", "\"a")]
    [InlineData("\"a\"b", "\"a\"b")]
    [InlineData("\"a\\", "\"a\\")]
    [InlineData("\"a\\x\"", "\"a\\x\"")]
    [InlineData("\"a\\400\"", "\"a\\400\"")]
    [InlineData("\"caf\\351.txt\"", "\"caf\\351.txt\"")]
    [InlineData("\"\\303\"", "\"\\303\"")]
    [InlineData("\"\\303\\n\\251\"", "\"\\303\\n\\251\"")]
    public void UnifiedDiff_Parse_QuotedFileName(string written, string expected)
    {
        var file = Assert.Single(UnifiedDiff.Parse("--- " + written + "\r\n+++ b\r\n"));

        Assert.Equal(expected, file.OldFileName);
        Assert.Equal("b", file.NewFileName);
    }

    [Fact]
    public void DocumentationExample_ParsePatch()
    {
        #region TextDiff_ParsePatch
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
        #endregion

        Assert.HasCount(1, files);
        Assert.Equal(patch[patch.IndexOf("---", StringComparison.Ordinal)..], file.ToString());
    }

    [Fact]
    public void DocumentationExample_FormatUnifiedDiff()
    {
        #region TextDiff_FormatUnifiedDiff
        var diff = UnifiedDiff.Create("a\nb\nc\n", "A\nb\nC\nd\n");

        var result = UnifiedDiffFormatter.Format(diff, new UnifiedDiffFormatOptions
        {
            Indentation = "  ",
            NewLine = "\n",
            IncludeFileNames = false,
            MaxLines = 5,
            MaxLineLength = 200,
            EscapeControlCharacters = true,
        });

        Assert.Equal(
            "  @@ -1,3 +1,4 @@\n" +
            "  -a\n" +
            "  +A\n" +
            "   b\n" +
            "  -c\n",
            result.Text);
        Assert.Equal(5, result.LineCount);
        Assert.Equal(2, result.HiddenChangeCount); // "+C" and "+d"
        #endregion
    }

    private static UnifiedDiffFormatResult Format(string oldText, string newText, UnifiedDiffFormatOptions options)
    {
        options.NewLine = "\n";
        return UnifiedDiffFormatter.Format(UnifiedDiff.Create(oldText, newText), options);
    }

    [Theory]
    [InlineData("a\nb\n", "a\nc\n")]
    [InlineData("a", "a\n")]
    [InlineData("a\r\n", "\0\r\n")]
    [InlineData("a", "a")]
    public void UnifiedDiffFormatter_WithoutLimit_GivesTheUnifiedDiff(string oldText, string newText)
    {
        var diff = UnifiedDiff.Create(oldText, newText, new UnifiedDiffOptions { OldFileName = "a\tb", NewFileName = "c" });

        var result = UnifiedDiffFormatter.Format(diff, new UnifiedDiffFormatOptions { NewLine = "\n" });

        Assert.Equal(diff.ToString(), result.Text);
        Assert.Equal(diff.ToString(), result.ToString());
        Assert.Equal(result.Text.Count(c => c is '\n'), result.LineCount);
        Assert.Equal(0, result.HiddenChangeCount);
        Assert.Equal(diff.ToString().Replace("\n", Environment.NewLine, StringComparison.Ordinal), UnifiedDiffFormatter.Format(diff).Text);
    }

    [Theory]
    [InlineData(0, "", 2)]
    [InlineData(3, "", 2)] // The file names and the header are not written alone
    [InlineData(4, "--- a|+++ b|@@ -1,2 +1,2 @@| x|", 2)]
    [InlineData(5, "--- a|+++ b|@@ -1,2 +1,2 @@| x|-y|", 1)]
    [InlineData(6, "--- a|+++ b|@@ -1,2 +1,2 @@| x|-y|+z|", 0)]
    public void UnifiedDiffFormatter_MaxLines(int maxLines, string expected, int hiddenChangeCount)
    {
        var result = Format("x\ny\n", "x\nz\n", new UnifiedDiffFormatOptions { MaxLines = maxLines });

        Assert.Equal(expected.Replace('|', '\n'), result.Text);
        Assert.Equal(expected.Count(c => c is '|'), result.LineCount);
        Assert.Equal(hiddenChangeCount, result.HiddenChangeCount);
    }

    [Fact]
    public void UnifiedDiffFormatter_MaxLines_OnlyContextIsMissing()
    {
        var result = Format("x\na\nb\n", "y\na\nb\n", new UnifiedDiffFormatOptions { MaxLines = 4, IncludeFileNames = false });

        Assert.Equal("@@ -1,3 +1,3 @@\n-x\n+y\n a\n", result.Text);
        Assert.Equal(0, result.HiddenChangeCount);
    }

    [Theory]
    [InlineData(2, "", 0, 2)]
    [InlineData(3, "@@ -1 +1 @@|-a|\\ No newline at end of file|", 3, 1)]
    public void UnifiedDiffFormatter_MaxLines_DoesNotSeparateALineFromItsMarker(int maxLines, string expected, int lineCount, int hiddenChangeCount)
    {
        var result = Format("a", "a\n", new UnifiedDiffFormatOptions { MaxLines = maxLines, IncludeFileNames = false });

        Assert.Equal(expected.Replace('|', '\n'), result.Text);
        Assert.Equal(lineCount, result.LineCount);
        Assert.Equal(hiddenChangeCount, result.HiddenChangeCount);
    }

    [Theory]
    [InlineData("0123456789abcdefghij", "0123456789abcdefghiX", "…hij", "…hiX")]
    [InlineData("0123456789abcdefghij", "0123X56789abcdefghij", "…23456789ab…", "…23X56789ab…")]
    [InlineData("0123456789abcdefghij", "X", "0123456789…", "X")]
    [InlineData("0123456789", "012345678X", "0123456789", "012345678X")]
    public void UnifiedDiffFormatter_MaxLineLength(string oldLine, string newLine, string expectedOldLine, string expectedNewLine)
    {
        var result = Format(oldLine + "\n", newLine + "\n", new UnifiedDiffFormatOptions { MaxLineLength = 10, IncludeFileNames = false });

        Assert.Equal($"@@ -1 +1 @@\n-{expectedOldLine}\n+{expectedNewLine}\n", result.Text);
    }

    [Fact]
    public void UnifiedDiffFormatter_MaxLineLength_DoesNotSplitTheSurrogatePairs()
    {
        // The length ends in the middle of the second pair
        var result = Format("a\n", "\U0001F600b\U0001F600c\n", new UnifiedDiffFormatOptions { MaxLineLength = 4, IncludeFileNames = false });
        Assert.Equal("@@ -1 +1 @@\n-a\n+\U0001F600b…\n", result.Text);

        // The pairs have the same first character, so the first difference is in the middle of the pair
        result = Format("aaaa\U0001F600\n", "aaaa\U0001F601\n", new UnifiedDiffFormatOptions { MaxLineLength = 3, IncludeFileNames = false });
        Assert.Equal("@@ -1 +1 @@\n-…\U0001F600\n+…\U0001F601\n", result.Text);
    }

    [Theory]
    [InlineData(null, 6)]
    [InlineData(5, 5)]
    public void UnifiedDiffFormatter_HunkWithoutLines(int? maxLines, int expectedLineCount)
    {
        var diff = Assert.Single(UnifiedDiff.Parse("--- a\n+++ b\n@@ -0,0 +0,0 @@\n@@ -1 +1 @@\n-a\n+b\n"));

        var result = UnifiedDiffFormatter.Format(diff, new UnifiedDiffFormatOptions { NewLine = "\n", MaxLines = maxLines });

        Assert.Equal(string.Concat(diff.ToString().Split('\n').Take(result.LineCount).Select(line => line + "\n")), result.Text);
        Assert.Equal(expectedLineCount, result.LineCount);
    }

    [Theory]
    [InlineData(false, "-\t\0\u001B\u007F\r\n")]
    [InlineData(true, "-\t\u2400\u241B\u2421\u240D\n")]
    public void UnifiedDiffFormatter_EscapeControlCharacters(bool escape, string expected)
    {
        var result = Format("\t\0\u001B\u007F\r\n", "", new UnifiedDiffFormatOptions { EscapeControlCharacters = escape, IncludeFileNames = false });

        Assert.Equal("@@ -1 +0,0 @@\n" + expected, result.Text);
    }

    [Fact]
    public void UnifiedDiffFormatter_EscapeControlCharacters_SectionHeading()
    {
        var diff = Assert.Single(UnifiedDiff.Parse("--- a\n+++ b\n@@ -1 +1 @@ \u001B[31m\n-a\n+b\n"));

        var result = UnifiedDiffFormatter.Format(diff, new UnifiedDiffFormatOptions { NewLine = "\n", EscapeControlCharacters = true, IncludeFileNames = false });

        Assert.Equal("@@ -1 +1 @@ \u241B[31m\n-a\n+b\n", result.Text);
    }

    [Theory]
    [InlineData("a\n", "a \n", null, true)]
    [InlineData("a\r\n", "a\n", null, true)]
    [InlineData("a\n", "b \n", null, false)]
    [InlineData("a", "a\n", null, false)]
    [InlineData("a\n", "a \n", 2, false)] // The inserted line is not visible
    public void UnifiedDiffFormatter_HasTrailingWhitespaceOnlyChanges(string oldText, string newText, int? maxLines, bool expected)
    {
        Assert.Equal(expected, Format(oldText, newText, new UnifiedDiffFormatOptions { MaxLines = maxLines, IncludeFileNames = false }).HasTrailingWhitespaceOnlyChanges);
    }

    [Fact]
    public void UnifiedDiffFormatter_InvalidOptions_Throws()
    {
        var diff = UnifiedDiff.Create("a", "b");

        Assert.Throws<ArgumentNullException>(() => UnifiedDiffFormatter.Format(null!));
        Assert.Throws<ArgumentNullException>(() => UnifiedDiffFormatter.Format(diff, new UnifiedDiffFormatOptions { Indentation = null! }));
        Assert.Throws<ArgumentNullException>(() => UnifiedDiffFormatter.Format(diff, new UnifiedDiffFormatOptions { NewLine = null! }));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnifiedDiffFormatter.Format(diff, new UnifiedDiffFormatOptions { MaxLines = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnifiedDiffFormatter.Format(diff, new UnifiedDiffFormatOptions { MaxLineLength = 0 }));
    }

    [Theory]
    [InlineData("a\n", "b\n", "@@ -1 +1 @@")]
    [InlineData("", "a\nb\n", "@@ -0,0 +1,2 @@")]
    [InlineData("a\nb\n", "", "@@ -1,2 +0,0 @@")]
    [InlineData("a\nb", "a\nc", "@@ -1,2 +1,2 @@")]
    public void UnifiedDiff_HunkHeader(string oldText, string newText, string expected)
    {
        var hunk = Assert.Single(UnifiedDiff.Create(oldText, newText).Hunks);

        Assert.Equal(expected, hunk.Header);
        Assert.StartsWith(expected + "\n", hunk.ToString());
    }

    [Fact]
    public void DocumentationExample_ApplyPatch()
    {
        #region TextDiff_ApplyPatch
        var patch = UnifiedDiff.Create("one\ntwo\nthree\n", "one\n2\nthree\n").ToString();

        // A line was added at the start since the patch was made: the hunk still applies, one line further down
        var patched = UnifiedDiff.Apply("zero\none\ntwo\nthree\n", patch);

        Assert.Equal("zero\none\n2\nthree\n", patched);
        #endregion
    }

    [Fact]
    public void DocumentationExample_ApplyPatchConflict()
    {
        #region TextDiff_ApplyPatchConflict
        var patch = UnifiedDiff.Create("one\ntwo\nthree\n", "one\n2\nthree\n").ToString();

        // The line the hunk deletes changed: the hunk no longer matches
        var exception = Assert.Throws<UnifiedDiffApplyException>(() => UnifiedDiff.Apply("one\nTWO\nthree\n", patch));

        Assert.Equal(0, exception.HunkIndex);
        #endregion
    }

    [Fact]
    public void UnifiedDiff_Apply_SeveralHunksWithOffsets()
    {
        var oldText = JoinLines("1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12") + "\n";
        var newText = JoinLines("1", "two", "3", "4", "5", "6", "7", "8", "9", "10", "eleven", "12") + "\n";
        var patch = UnifiedDiff.Create(oldText, newText, new UnifiedDiffOptions { ContextLines = 1 }).ToString();

        var shifted = "0\n" + JoinLines("1", "2", "3", "4", "5", "inserted", "6", "7", "8", "9", "10", "11", "12") + "\n";

        Assert.Equal("0\n" + JoinLines("1", "two", "3", "4", "5", "inserted", "6", "7", "8", "9", "10", "eleven", "12") + "\n", UnifiedDiff.Apply(shifted, patch));
    }

    [Fact]
    public void UnifiedDiff_Apply_NoNewLineAtEndMustMatch()
    {
        var patch = UnifiedDiff.Create("a\nb", "a\nc").ToString();

        Assert.Equal("a\nc", UnifiedDiff.Apply("a\nb", patch));
        Assert.Throws<UnifiedDiffApplyException>(() => UnifiedDiff.Apply("a\nb\n", patch));
    }

    [Theory]
    [InlineData("a\nz\n", "--- a\n+++ b\n@@ -1 +1,2 @@\n a\n+b\n\\ No newline at end of file\n")]
    [InlineData("a\nz", "--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n\\ No newline at end of file\n")]
    [InlineData("a", "--- a\n+++ b\n@@ -1,0 +2 @@\n+x\n")]
    [InlineData("a\nb", "--- a\n+++ b\n@@ -1 +0,0 @@\n-a\n@@ -2,0 +2 @@\n+x\n")]
    public void UnifiedDiff_Apply_WouldJoinTwoLines_Throws(string text, string patch)
    {
        Assert.Throws<UnifiedDiffApplyException>(() => UnifiedDiff.Apply(text, patch));
    }

    [Fact]
    public void UnifiedDiff_Apply_HunkAfterTheEndOfTheNewText_Throws()
    {
        var patch = "--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n\\ No newline at end of file\n@@ -1,0 +2 @@\n+c\n";

        var exception = Assert.Throws<UnifiedDiffApplyException>(() => UnifiedDiff.Apply("a\n", patch));

        Assert.Equal(1, exception.HunkIndex);
    }

    [Fact]
    public void UnifiedDiff_Apply_AddedLastLineWithoutLineFeed_MatchesAtTheEndOfTheText()
    {
        var patch = UnifiedDiff.Create("a\n", "a\nb").ToString();

        // The first "a" is where the header says, but the last one is the end of the text
        Assert.Equal("a\nz\na\nb", UnifiedDiff.Apply("a\nz\na\n", patch));
    }

    [Theory]
    [InlineData("a", "--- a\n+++ b\n@@ -1 +0,0 @@\n-a\n\\ No newline at end of file\n@@ -1,0 +1 @@\n+x\n", "x\n")]
    [InlineData("a\nb", "--- a\n+++ b\n@@ -2 +2 @@\n-b\n\\ No newline at end of file\n+b\n@@ -2,0 +3 @@\n+c\n\\ No newline at end of file\n", "a\nb\nc")]
    [InlineData("a\nb", "--- a\n+++ b\n@@ -1 +0,0 @@\n-a\n", "b")]
    public void UnifiedDiff_Apply_LastLineWithoutLineFeed(string text, string patch, string expected)
    {
        Assert.Equal(expected, UnifiedDiff.Apply(text, patch));
    }

    [Theory]
    [InlineData("z\n", "@@ -0,0 +1 @@")]
    [InlineData("a\nb\nc\n", "@@ -2,0 +3 @@")]
    public void UnifiedDiff_Apply_LastLineWithoutLineFeedAndWithoutOldLines_IsNotMoved(string text, string header)
    {
        var patch = "--- a\n+++ b\n" + header + "\n+x\n\\ No newline at end of file\n";

        Assert.Throws<UnifiedDiffApplyException>(() => UnifiedDiff.Apply(text, patch));
    }

    [Theory]
    [InlineData("", "@@ -0,0 +1 @@", "x")]
    [InlineData("a\nb\n", "@@ -2,0 +3 @@", "a\nb\nx")]
    [InlineData("a\n", "@@ -1 +1 @@\n-a\n+b\n@@ -0,0 +2 @@", "b\nx")]
    public void UnifiedDiff_Apply_LastLineWithoutLineFeedAndWithoutOldLines_AtTheEndOfTheText(string text, string header, string expected)
    {
        var patch = "--- a\n+++ b\n" + header + "\n+x\n\\ No newline at end of file\n";

        Assert.Equal(expected, UnifiedDiff.Apply(text, patch));
    }

    [Theory]
    [InlineData("--- a\n+++ b\n@@ -3,0 +4 @@\n+x\n", "a\n", 0)]
    [InlineData("--- a\n+++ b\n@@ -1,0 +2 @@\n+x\n", "", 0)]
    [InlineData("--- a\n+++ b\n@@ -3,0 +4 @@\n+x\n\\ No newline at end of file\n", "a\n", 0)]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n@@ -3,0 +4 @@\n+x\n", "a\nz\n", 1)]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n@@ -2,0 +3 @@\n+x\n", "z\na\n", 1)] // The first hunk moves the second one by 1 line
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n@@ -2147483647,0 +3 @@\n+x\n", "z\na\nc\n", 1)]
    public void UnifiedDiff_Apply_WithoutOldLines_AfterTheEndOfTheText_Throws(string patch, string text, int hunkIndex)
    {
        var exception = Assert.Throws<UnifiedDiffApplyException>(() => UnifiedDiff.Apply(text, patch));

        Assert.Equal(hunkIndex, exception.HunkIndex);
    }

    [Theory]
    [InlineData("--- a\n+++ b\n@@ -0,0 +1 @@\n+x\n", "", "x\n")]
    [InlineData("--- a\n+++ b\n@@ -3,0 +4 @@\n+x\n", "a\nb\nc\n", "a\nb\nc\nx\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n@@ -2,0 +3 @@\n+x\n", "z\na\nc\n", "z\nb\nc\nx\n")] // The first hunk moves the second one to the end
    [InlineData("--- a\n+++ b\n@@ -3 +3 @@\n-a\n+b\n@@ -4,0 +5 @@\n+x\n", "a\nc\n", "b\nc\nx\n")]
    public void UnifiedDiff_Apply_WithoutOldLines_AtTheEndOfTheText(string patch, string text, string expected)
    {
        Assert.Equal(expected, UnifiedDiff.Apply(text, patch));
    }

    [Theory]
    [InlineData(1234)]
    [InlineData(5678)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void UnifiedDiff_Apply_UsesTheClosestMatch(int seed)
    {
        var random = new Random(seed);
        for (var iteration = 0; iteration < 500; iteration++)
        {
            // Few distinct lines, so a hunk matches at several places, and more lines than the first window of the search
            var lines = new string[random.Next(1, 400)];
            for (var i = 0; i < lines.Length; i++)
            {
                lines[i] = random.Next(8) is 0 ? "b" : "a";
            }

            var patternStart = random.Next(lines.Length);
            var pattern = lines[patternStart..Math.Min(lines.Length, patternStart + random.Next(1, 12))];
            var header = random.Next(1, lines.Length + 20);
            var patch = string.Create(CultureInfo.InvariantCulture, $"--- a\n+++ b\n@@ -{header},{pattern.Length} +{header},{pattern.Length + 1} @@\n+new\n") + string.Concat(pattern.Select(line => " " + line + "\n"));

            var maximum = lines.Length - pattern.Length;
            var expected = Math.Clamp(header - 1, 0, maximum);
            var start = Enumerable.Range(0, maximum + 1)
                .Where(position => lines.AsSpan(position, pattern.Length).SequenceEqual(pattern))
                .OrderBy(position => Math.Abs(position - expected))
                .ThenByDescending(position => position)
                .First();

            Assert.Equal(string.Join('\n', [.. lines[..start], "new", .. lines[start..], ""]), UnifiedDiff.Apply(string.Join('\n', [.. lines, ""]), patch));
        }
    }

    [Fact]
    public void UnifiedDiff_Apply_RepetitiveText_IsNotQuadratic()
    {
        const int LineCount = 400_000;
        var text = string.Concat(Enumerable.Repeat("a\n", LineCount));
        var patch = string.Create(CultureInfo.InvariantCulture, $"--- a\n+++ b\n@@ -1,{(LineCount / 2) + 1} +1,{LineCount / 2} @@\n") + string.Concat(Enumerable.Repeat(" a\n", LineCount / 2)) + "-b\n";

        // The quadratic search takes minutes
        using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Assert.Throws<UnifiedDiffApplyException>(() => UnifiedDiff.Apply(text, patch, cancellationTokenSource.Token));
    }

    [Fact]
    public void UnifiedDiff_Apply_CanceledToken_Throws()
    {
        var diff = UnifiedDiff.Create("a\n", "b\n");
        var cancellationToken = new CancellationToken(canceled: true);

        Assert.Throws<OperationCanceledException>(() => diff.Apply("a\n", cancellationToken));
        Assert.Throws<OperationCanceledException>(() => UnifiedDiff.Apply("a\n", diff.ToString(), cancellationToken));
    }

    [Fact]
    public void UnifiedDiff_Apply_SeveralFiles_Throws()
    {
        var patch = UnifiedDiff.Create("a\n", "b\n").ToString() + UnifiedDiff.Create("c\n", "d\n").ToString();

        Assert.Throws<ArgumentException>("patch", () => UnifiedDiff.Apply("a\n", patch));
    }

    [Fact]
    public void UnifiedDiff_Parse_SeveralFiles()
    {
        var patch =
            UnifiedDiff.Create("a\n", "b\n", new UnifiedDiffOptions { OldFileName = "a/one.txt", NewFileName = "b/one.txt" }).ToString() +
            "diff --git a/two.txt b/two.txt\n" +
            UnifiedDiff.Create("c\n", "d\n", new UnifiedDiffOptions { OldFileName = "a/two.txt", NewFileName = "b/two.txt" }).ToString();

        var files = UnifiedDiff.Parse(patch);

        Assert.Equal(["a/one.txt", "a/two.txt"], files.Select(file => file.OldFileName));
        Assert.Equal("b\n", files[0].Apply("a\n"));
        Assert.Equal("d\n", files[1].Apply("c\n"));
    }

    [Fact]
    public void UnifiedDiff_Parse_TimestampsAndCrLf()
    {
        var patch = "--- a.txt\t2024-01-01 10:00:00\r\n+++ b.txt\t2024-01-02 10:00:00\r\n@@ -1 +1 @@\r\n-a\r\n+b\r\n";

        var file = UnifiedDiff.Parse(patch)[0];

        Assert.Equal("a.txt", file.OldFileName);
        Assert.Equal("b.txt", file.NewFileName);
        Assert.Equal("b\r\n", file.Apply("a\r\n"));
    }

    [Fact]
    public void UnifiedDiff_Parse_EmptyContextLineWithoutItsSpace()
    {
        var patch = "--- a\n+++ b\n@@ -1,2 +1,2 @@\n\n-a\n+b\n";

        Assert.Equal("\nb\n", UnifiedDiff.Apply("\na\n", patch));
    }

    [Fact]
    public void UnifiedDiff_Parse_MissingFinalLineFeed_EndsTheLine()
    {
        Assert.Equal("b\n", UnifiedDiff.Apply("a\n", "--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b"));
    }

    // The outputs of git diff -U0 and of git diff -U1, without the section headings
    [Theory]
    [InlineData("--- a/f\n+++ b/f\n@@ -1 +0,0 @@\n-@@ -1 +1 @@\n@@ -4 +3 @@\n-c\n+C\n@@ -6,2 +5,3 @@\n-@@\n-e\n\\ No newline at end of file\n+@@ x\n+e\n+f\n\\ No newline at end of file\n")]
    [InlineData("--- a/f\n+++ b/f\n@@ -1,7 +1,7 @@\n-@@ -1 +1 @@\n a\n b\n-c\n+C\n d\n-@@\n-e\n\\ No newline at end of file\n+@@ x\n+e\n+f\n\\ No newline at end of file\n")]
    public void UnifiedDiff_Apply_LinesThatStartWithAtSigns(string patch)
    {
        Assert.Equal("a\nb\nC\nd\n@@ x\ne\nf", UnifiedDiff.Apply("@@ -1 +1 @@\na\nb\nc\nd\n@@\ne", patch));
    }

    [Theory]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n")]
    [InlineData("--- a\n+++ b\n@@ -x +1 @@\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1\n")]
    [InlineData("--- a\n+++ b\n@@ -1,1 +1,99999999999 @@\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n*a\n+b\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n-b\n")]
    [InlineData("--- a\n+++ b\n@@ -0,0 +1 @@\n\\ No newline at end of file\n+a\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n\\ No newline at end of file\n\\ No newline at end of file\n+b\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n+c\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1,2 @@\n-a\n+b\n\\ No newline at end of file\n+c\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1,2 @@\n a\n\\ No newline at end of file\n+c\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n c\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n-c\n")]
    [InlineData("--- a\n+++ b\n@@-1 +1 @@\n-a\n+b\n")]
    [InlineData("--- a\n+++ b\n@@broken@@\n-a\n+b\n")]
    [InlineData("--- a\n+++ b\n@@\n-a\n+b\n")]
    [InlineData("--- a\n+++ b\n@@")]
    [InlineData("--- a\r\n+++ b\r\n@@\r\n-a\r\n+b\r\n")]
    [InlineData("--- a\n+++ b\n@@\t-1 +1 @@\n-a\n+b\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n@@-3 +3 @@\n-c\n+d\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n@@\n-c\n+d\n")]
    [InlineData("diff --cc f\n--- a/f\n+++ b/f\n@@@ -1 -1 +1 @@@\n- a\n -b\n++c\n")]
    [InlineData("--- a\n+++ b\n@@ -1,2 +1 @@\n-a\n\\ No newline at end of file\n-c\n+b\n")]
    [InlineData("--- a\n+++ b\n@@ -1,2 +1 @@\n-a\n\\ No newline at end of file\n c\n")]
    [InlineData("--- a\n+++ b\n@@ -1,2 +1 @@\n a\n\\ No newline at end of file\n-c\n")]
    [InlineData("--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n\n@@ -3 +3 @@\n-c\n+d\n")]
    [InlineData("--- a\r\n+++ b\r\n@@ -1 +1 @@\r\n-a\r\n+b\r\n\r\n\r\n@@ -3 +3 @@\r\n-c\r\n+d\r\n")]
    [InlineData("--- a\n+++ b\n\n@@ -1 +1 @@\n-a\n+b\n")]
    public void UnifiedDiff_Parse_MalformedHunk_Throws(string patch)
    {
        Assert.Throws<FormatException>(() => UnifiedDiff.Parse(patch));
    }

    [Fact]
    public void UnifiedDiff_Parse_EmptyLinesAfterTheHunks()
    {
        var patch = "--- a\n+++ b\n@@ -1 +1 @@\n-a\n+b\n\n\n--- c\n+++ d\n@@ -1 +1 @@\n-c\n+d\n\n";

        var files = UnifiedDiff.Parse(patch);

        Assert.Equal(2, files.Count);
        Assert.Equal("b\n", files[0].Apply("a\n"));
        Assert.Equal("d\n", files[1].Apply("c\n"));
    }

    // The message of the second patch of a git format-patch series can quote the header of a hunk
    [Fact]
    public void UnifiedDiff_Parse_HunkHeaderInAMessageBetweenFiles()
    {
        var patch = "--- a/f\n+++ b/f\n@@ -1 +1 @@\n-a\n+b\n-- \n2.47.0\n\nSubject: [PATCH 2/2] x\n\n@@ -1 +1 @@ was wrong\n\n--- a/g\n+++ b/g\n@@ -1 +1 @@\n-c\n+d\n";

        Assert.Equal(["b/f", "b/g"], UnifiedDiff.Parse(patch).Select(file => file.NewFileName));
    }

    [Fact]
    public void UnifiedDiff_Parse_FormatPatchSignatureAfterTheLastHunk()
    {
        var patch = "--- a/f\n+++ b/f\n@@ -1 +1 @@\n-a\n+b\n-- \n2.47.0\n\n";

        Assert.Equal("b\n", UnifiedDiff.Apply("a\n", patch));
    }

    [Fact]
    public void UnifiedDiff_Parse_NoFile()
    {
        Assert.Empty(UnifiedDiff.Parse("not a patch\n--- a\n"));
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void UnifiedDiff_AllAlgorithms_RandomizedInputs_RoundTrip(TextDiffAlgorithm algorithm)
    {
        var random = new Random(1234);
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var oldText = string.Join('\n', CreateRandomLines(random, alphabet: 5)) + (random.Next(2) is 0 ? "\n" : "");
            var newText = string.Join('\n', CreateRandomLines(random, alphabet: 5)) + (random.Next(2) is 0 ? "\n" : "");
            var options = new UnifiedDiffOptions { Algorithm = algorithm, ContextLines = random.Next(0, 4) };

            var patch = UnifiedDiff.Create(oldText, newText, options).ToString();
            var files = UnifiedDiff.Parse(patch);

            if (string.Equals(oldText, newText, StringComparison.Ordinal))
            {
                Assert.Empty(files);
                continue;
            }

            Assert.HasCount(1, files);
            Assert.Equal(patch, files[0].ToString());
            Assert.Equal(newText, files[0].Apply(oldText));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Myers_MatchesReferenceSearch()
    {
        var random = new Random(20261230);
        for (var iteration = 0; iteration < 4000; iteration++)
        {
            // Long texts and small alphabets reach the vectorized parts of the search, and texts of different lengths the
            // diagonals that do not cross the region
            var maxLength = random.Next(8) is 0 ? 300 : 30;
            var alphabet = random.Next(4) is 0 ? 200 : random.Next(1, 8);
            var left = CreateCodes(random, random.Next(maxLength), firstCode: 1, alphabet);
            var right = random.Next(4) switch
            {
                0 => CreateCodes(random, random.Next(maxLength), firstCode: 1, alphabet),
                1 => CreateCodes(random, random.Next(maxLength), firstCode: random.Next(1, alphabet + 2), alphabet), // Some codes are only on one side
                2 => [.. left.AsSpan(left.Length / 3), .. left.AsSpan(0, left.Length / 3)],
                _ => left.Select(code => random.Next(4) is 0 ? random.Next(1, alphabet + 10) : code).ToArray(),
            };

            AssertMyersMatchesReference(left, right, maxEditCost: null);
            AssertMyersMatchesReference(left, right, maxEditCost: random.Next(40));
        }

        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
        static int[] CreateCodes(Random random, int length, int firstCode, int alphabet)
        {
            var codes = new int[length];
            for (var i = 0; i < codes.Length; i++)
            {
                codes[i] = i > 0 && random.Next(3) is 0 ? codes[i - 1] : firstCode + random.Next(alphabet);
            }

            return codes;
        }
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_LargeTextsWithoutCommonLine_IsNotQuadratic(TextDiffAlgorithm algorithm)
    {
        // Searching these texts takes billions of steps
        const int Count = 100_000;
        var oldText = JoinLines(Enumerable.Range(0, Count).Select(i => "old " + (i % 1000).ToString(CultureInfo.InvariantCulture)).ToArray());
        var newText = JoinLines(Enumerable.Range(0, Count).Select(i => "new " + (i % 1000).ToString(CultureInfo.InvariantCulture)).ToArray());
        using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var result = Diff.ComputeDiff(oldText, newText, new TextDiffOptions { Algorithm = algorithm }, cancellationTokenSource.Token);

        Assert.Equal(oldText, ReconstructOldText(result));
        Assert.Equal(newText, ReconstructNewText(result));
    }

    private static void AssertMyersMatchesReference(int[] left, int[] right, int? maxEditCost)
    {
        var expectedLeftModified = new bool[left.Length];
        var expectedRightModified = new bool[right.Length];
        ReferenceMyers(left, 0, left.Length, right, 0, right.Length, maxEditCost ?? int.MaxValue, expectedLeftModified, expectedRightModified);

        var budget = DiffBudget.Create(new TextDiffOptions { MaxEditCost = maxEditCost }, CancellationToken.None);
        var leftModified = new bool[left.Length];
        var rightModified = new bool[right.Length];
        MyersDiff.FindModified(left, right, budget, leftModified, rightModified);
        Assert.Equal(expectedLeftModified, leftModified);
        Assert.Equal(expectedRightModified, rightModified);

        var codeCount = left.Concat(right).DefaultIfEmpty().Max();
        if (MyersDiff.TryFindModifiedWithoutSearch(left, right, codeCount, budget, leftModified, rightModified))
        {
            Assert.Null(maxEditCost);
            Assert.Equal(expectedLeftModified, leftModified);
            Assert.Equal(expectedRightModified, rightModified);
        }
    }

    // The Myers search as it was written before it was vectorized: it moves the points one by one, on all the diagonals,
    // including the ones that do not cross the region. Several diffs can be minimal: the search must choose the same one.
    private static void ReferenceMyers(int[] left, int leftStart, int leftEnd, int[] right, int rightStart, int rightEnd, int maxEditCost, bool[] leftModified, bool[] rightModified)
    {
        while (leftStart < leftEnd && rightStart < rightEnd && left[leftStart] == right[rightStart])
        {
            leftStart++;
            rightStart++;
        }

        while (leftStart < leftEnd && rightStart < rightEnd && left[leftEnd - 1] == right[rightEnd - 1])
        {
            leftEnd--;
            rightEnd--;
        }

        if (leftStart == leftEnd || rightStart == rightEnd || FindSplit() is not { } split)
        {
            leftModified.AsSpan(leftStart..leftEnd).Fill(true);
            rightModified.AsSpan(rightStart..rightEnd).Fill(true);
            return;
        }

        ReferenceMyers(left, leftStart, split.X, right, rightStart, split.Y, maxEditCost, leftModified, rightModified);
        ReferenceMyers(left, split.X, leftEnd, right, split.Y, rightEnd, maxEditCost, leftModified, rightModified);

        (int X, int Y)? FindSplit()
        {
            // The furthest x reached on each diagonal x - y
            var downK = leftStart - rightStart;
            var upK = leftEnd - rightEnd;
            var isOdd = ((upK - downK) & 1) is not 0;
            var down = new Dictionary<int, int> { [downK + 1] = leftStart };
            var up = new Dictionary<int, int> { [upK - 1] = leftEnd };
            for (var d = 0; ; d++)
            {
                if ((2L * d) - 1 > maxEditCost)
                    return FindFurthestPoint(d - 1);

                for (var k = downK - d; k <= downK + d; k += 2)
                {
                    var x = k == downK - d ? down[k + 1] : k == downK + d ? down[k - 1] + 1 : Math.Max(down[k - 1] + 1, down[k + 1]);
                    while (x < leftEnd && x - k < rightEnd && left[x] == right[x - k])
                    {
                        x++;
                    }

                    down[k] = x;
                    if (isOdd && upK - d < k && k < upK + d && up[k] <= x)
                        return (x, x - k);
                }

                for (var k = upK - d; k <= upK + d; k += 2)
                {
                    var x = k == upK + d ? up[k - 1] : k == upK - d ? up[k + 1] - 1 : Math.Min(up[k + 1] - 1, up[k - 1]);
                    while (x > leftStart && x - k > rightStart && left[x - 1] == right[x - k - 1])
                    {
                        x--;
                    }

                    up[k] = x;
                    if (!isOdd && downK - d <= k && k <= downK + d && x <= down[k])
                        return (down[k], down[k] - k);
                }
            }

            (int X, int Y)? FindFurthestPoint(int d)
            {
                var candidates = new List<(int X, int Y, int Progress)>();
                for (var k = downK - d; k <= downK + d; k += 2)
                {
                    candidates.Add((down[k], down[k] - k, down[k] - leftStart + down[k] - k - rightStart));
                }

                for (var k = upK - d; k <= upK + d; k += 2)
                {
                    candidates.Add((up[k], up[k] - k, leftEnd - up[k] + rightEnd - (up[k] - k)));
                }

                (int X, int Y)? result = null;
                var bestProgress = 0;
                foreach (var (x, y, progress) in candidates)
                {
                    if (x >= leftStart && x <= leftEnd && y >= rightStart && y <= rightEnd && progress > bestProgress && progress < leftEnd - leftStart + rightEnd - rightStart)
                    {
                        bestProgress = progress;
                        result = (x, y);
                    }
                }

                return result;
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void HuntSzymanski_MatchesBinarySearchReference()
    {
        string[] same = ["a", " ", "b", " ", "a"];
        AssertHuntSzymanskiMatchesReference([], []);
        AssertHuntSzymanskiMatchesReference(["a"], []);
        AssertHuntSzymanskiMatchesReference([], ["a"]);
        AssertHuntSzymanskiMatchesReference(same, same);
        AssertHuntSzymanskiMatchesReference(["a", "a", "a"], ["a", "a", "a", "a", "a"]);
        AssertHuntSzymanskiMatchesReference(["a", "b", "a", "b"], ["b", "a", "b", "a"]);

        var random = new Random(20261209);
        for (var iteration = 0; iteration < 300; iteration++)
        {
            // Small alphabets repeat each chunk many times, so a row has many candidates and the threshold list is long
            var alphabet = random.Next(1, 8);
            var lineCount = random.Next(0, 3) is 0 ? 400 : 40;
            var oldLines = CreateRepeatedChunks(random, "line", alphabet, lineCount);
            var newLines = random.Next(4) is 0 ? oldLines : CreateRepeatedChunks(random, "line", alphabet, lineCount);
            AssertHuntSzymanskiMatchesReference([.. TextChunker.Lines.Chunk(string.Join('\n', oldLines))], [.. TextChunker.Lines.Chunk(string.Join('\n', newLines))]);

            // Words are separated by spaces, the most repeated chunk of a text
            var oldWords = CreateRepeatedChunks(random, "word", alphabet + 4, lineCount);
            var newWords = random.Next(4) is 0 ? oldWords : CreateRepeatedChunks(random, "word", alphabet + 4, lineCount);
            AssertHuntSzymanskiMatchesReference([.. TextChunker.Words.Chunk(string.Join(' ', oldWords))], [.. TextChunker.Words.Chunk(string.Join(' ', newWords))]);
        }

        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
        static string[] CreateRepeatedChunks(Random random, string prefix, int alphabet, int maxCount)
        {
            var chunks = new string[random.Next(0, maxCount)];
            for (var i = 0; i < chunks.Length; i++)
            {
                chunks[i] = prefix + random.Next(alphabet).ToString(CultureInfo.InvariantCulture);
            }

            return chunks;
        }
    }

    private static void AssertHuntSzymanskiMatchesReference(string[] left, string[] right)
    {
        var codes = new Dictionary<string, int>(StringComparer.Ordinal);
        var leftCodes = left.Select(GetCode).ToArray();
        var rightCodes = right.Select(GetCode).ToArray();

        var leftModified = new bool[left.Length];
        var rightModified = new bool[right.Length];
        HuntSzymanskiDiff.Compute(leftCodes, rightCodes, codes.Count, DiffBudget.Create(new TextDiffOptions(), CancellationToken.None), leftModified, rightModified);

        var (expectedLeftModified, expectedRightModified) = ReferenceHuntSzymanski(leftCodes, rightCodes);
        Assert.Equal(expectedLeftModified, leftModified);
        Assert.Equal(expectedRightModified, rightModified);

        int GetCode(string chunk)
        {
            if (!codes.TryGetValue(chunk, out var code))
            {
                code = codes.Count + 1;
                codes.Add(chunk, code);
            }

            return code;
        }
    }

    // Hunt-Szymanski as it was written before the search of the threshold list started from the previous position of
    // the row: each candidate searches the whole list by halves. The diff must be the same.
    private static (bool[] LeftModified, bool[] RightModified) ReferenceHuntSzymanski(int[] left, int[] right)
    {
        var leftModified = Enumerable.Repeat(true, left.Length).ToArray();
        var rightModified = Enumerable.Repeat(true, right.Length).ToArray();

        var leftStart = 0;
        var leftEnd = left.Length;
        var rightStart = 0;
        var rightEnd = right.Length;
        while (leftStart < leftEnd && rightStart < rightEnd && left[leftStart] == right[rightStart])
        {
            leftModified[leftStart++] = false;
            rightModified[rightStart++] = false;
        }

        while (leftStart < leftEnd && rightStart < rightEnd && left[leftEnd - 1] == right[rightEnd - 1])
        {
            leftModified[--leftEnd] = false;
            rightModified[--rightEnd] = false;
        }

        var positions = new Dictionary<int, List<int>>();
        for (var i = rightEnd - 1; i >= rightStart; i--)
        {
            if (!positions.TryGetValue(right[i], out var list))
            {
                list = [];
                positions.Add(right[i], list);
            }

            list.Add(i);
        }

        var nodes = new List<(int LeftIndex, int RightIndex, int Previous)>();
        var thresholds = new List<int>();
        var links = new List<int>();
        for (var leftIndex = leftStart; leftIndex < leftEnd; leftIndex++)
        {
            if (!positions.TryGetValue(left[leftIndex], out var rightIndexes))
                continue;

            foreach (var rightIndex in rightIndexes)
            {
                var position = thresholds.BinarySearch(rightIndex);
                if (position < 0)
                {
                    position = ~position;
                }

                if (position == thresholds.Count)
                {
                    thresholds.Add(rightIndex);
                    nodes.Add((leftIndex, rightIndex, position > 0 ? links[position - 1] : -1));
                    links.Add(nodes.Count - 1);
                }
                else if (rightIndex < thresholds[position])
                {
                    thresholds[position] = rightIndex;
                    nodes.Add((leftIndex, rightIndex, position > 0 ? links[position - 1] : -1));
                    links[position] = nodes.Count - 1;
                }
            }
        }

        for (var current = links.Count is 0 ? -1 : links[^1]; current >= 0; current = nodes[current].Previous)
        {
            leftModified[nodes[current].LeftIndex] = false;
            rightModified[nodes[current].RightIndex] = false;
        }

        return (leftModified, rightModified);
    }

    [Fact]
    public void DocumentationExample_HighlightChangedWords()
    {
        #region TextDiff_HighlightChangedWordsUsage
        var html = HighlightChangedWords(
            "The quick fox\njumps over\nthe dog\n",
            "The slow fox\njumps over\nthe lazy dog & cat\n");

        Assert.Equal(
            "The <del>quick</del><ins>slow</ins> fox\n" +
            "jumps over\n" +
            "the <ins>lazy </ins>dog<ins> &amp; cat</ins>\n",
            html);
        #endregion
    }

    #region TextDiff_HighlightChangedWords
    public static string HighlightChangedWords(string oldText, string newText)
    {
        var result = TextDiff.ComputeHierarchyDiff(oldText, newText, [TextChunker.Lines, TextChunker.Words]);

        var output = new StringBuilder();
        Append(result.Entries);
        return output.ToString();

        void Append(IReadOnlyList<TextDiffHierarchyEntry> entries)
        {
            var index = 0;
            while (index < entries.Count)
            {
                var entry = entries[index];
                switch (entry.Operation)
                {
                    case TextDiffHierarchyOperation.Equal:
                        output.Append(WebUtility.HtmlEncode(entry.NewText));
                        index++;
                        break;

                    case TextDiffHierarchyOperation.Replace:
                        Append(entry.Children); // The word diff of the two lines
                        index++;
                        break;

                    default:
                        // Consecutive deleted (or inserted) chunks share one element
                        var tag = entry.Operation is TextDiffHierarchyOperation.Delete ? "del" : "ins";
                        output.Append('<').Append(tag).Append('>');
                        while (index < entries.Count && entries[index].Operation == entry.Operation)
                        {
                            output.Append(WebUtility.HtmlEncode(entries[index].OldText ?? entries[index].NewText));
                            index++;
                        }

                        output.Append("</").Append(tag).Append('>');
                        break;
                }
            }
        }
    }
    #endregion

    [Fact]
    public void ComputeDiff_IdenticalTexts_NoDifferences()
    {
        var result = Diff.ComputeDiff("hello\nworld", "hello\nworld");

        Assert.False(result.HasDifferences);
        Assert.All(result.Entries, e => Assert.Equal(TextDiffOperation.Equal, e.Operation));
    }

    [Fact]
    public void ComputeDiff_EmptyTexts_NoDifferences()
    {
        var result = Diff.ComputeDiff("", "");

        Assert.False(result.HasDifferences);
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_IdenticalTexts_NoDifferences(TextDiffAlgorithm algorithm)
    {
        var options = new TextDiffOptions { Algorithm = algorithm };
        var result = Diff.ComputeDiff("hello\nworld", "hello\nworld", options);

        Assert.False(result.HasDifferences);
        Assert.All(result.Entries, e => Assert.Equal(TextDiffOperation.Equal, e.Operation));
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_InsertLine(TextDiffAlgorithm algorithm)
    {
        var options = new TextDiffOptions { Algorithm = algorithm };
        var result = Diff.ComputeDiff("line1\nline3", "line1\nline2\nline3", options);

        Assert.True(result.HasDifferences);
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Insert && e.Text.Equals("line2\n", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_IgnoreOptions_NoDifferences(TextDiffAlgorithm algorithm)
    {
        var options = new TextDiffOptions
        {
            Algorithm = algorithm,
            IgnoreCase = true,
            IgnoreWhitespace = true,
            IgnoreEndOfLine = true,
        };

        var result = Diff.ComputeDiff("  HELLO  \r\n  WORLD  ", "hello\nworld", options);

        Assert.False(result.HasDifferences);
    }

    [Theory]
    [MemberData(nameof(AllAlgorithmsLineCorpus))]
    public void ComputeDiff_AllAlgorithms_LineCorpus_ReconstructsOldAndNewText(TextDiffAlgorithm algorithm, string _, string oldText, string newText, bool hasDifferences)
    {
        var options = new TextDiffOptions { Algorithm = algorithm };
        var result = Diff.ComputeDiff(oldText, newText, options);

        Assert.Equal(hasDifferences, result.HasDifferences);
        Assert.Equal(oldText, ReconstructOldText(result));
        Assert.Equal(newText, ReconstructNewText(result));
    }

    [Theory]
    [MemberData(nameof(AlgorithmSpecificCases))]
    public void ComputeDiff_AlgorithmSpecificCases_ProducesExpectedEntries(TextDiffAlgorithm algorithm, string _, string oldText, string newText, TextDiffEntry[] expectedEntries)
    {
        var options = new TextDiffOptions { Algorithm = algorithm };
        var result = Diff.ComputeDiff(oldText, newText, options);

        Assert.Equal(expectedEntries, result.Entries);
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_WordCorpus_ReconstructsOldAndNewText(TextDiffAlgorithm algorithm)
    {
        foreach (var testCase in WordCorpus)
        {
            var options = new TextDiffOptions { Algorithm = algorithm, Chunker = TextChunker.Words };
            var result = Diff.ComputeDiff(testCase.OldText, testCase.NewText, options);

            Assert.Equal(testCase.HasDifferences, result.HasDifferences);
            Assert.Equal(testCase.OldText, ReconstructOldText(result));
            Assert.Equal(testCase.NewText, ReconstructNewText(result));
        }
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_CharacterCorpus_ReconstructsOldAndNewText(TextDiffAlgorithm algorithm)
    {
        foreach (var testCase in CharacterCorpus)
        {
            var options = new TextDiffOptions { Algorithm = algorithm, Chunker = TextChunker.Characters };
            var result = Diff.ComputeDiff(testCase.OldText, testCase.NewText, options);

            Assert.Equal(testCase.HasDifferences, result.HasDifferences);
            Assert.Equal(testCase.OldText, ReconstructOldText(result));
            Assert.Equal(testCase.NewText, ReconstructNewText(result));
        }
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_GnuDiffCorpus_ContainsExpectedChanges(TextDiffAlgorithm algorithm)
    {
        var testCase = LineCorpus.Single(c => c.Name == "GNU diffutils sample");
        var options = new TextDiffOptions { Algorithm = algorithm };
        var result = Diff.ComputeDiff(testCase.OldText, testCase.NewText, options);

        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Delete && e.Text.Equals("The Way that can be told of is not the eternal Way;\n", StringComparison.Ordinal));
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Delete && e.Text.Equals("The name that can be named is not the eternal name.\n", StringComparison.Ordinal));
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Insert && e.Text.Equals("The named is the mother of all things.\n", StringComparison.Ordinal));
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Insert && e.Text.Equals("The door of all subtleties!", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void ComputeDiff_AllAlgorithms_RandomizedInputs_ReconstructsOldAndNewText(TextDiffAlgorithm algorithm)
    {
        var random = new Random(20250820);
        var options = new TextDiffOptions { Algorithm = algorithm };

        for (var iteration = 0; iteration < 200; iteration++)
        {
            var alphabet = random.Next(1, 6);
            var oldText = JoinLines(CreateRandomLines(random, alphabet));
            var newText = JoinLines(CreateRandomLines(random, alphabet));

            var result = Diff.ComputeDiff(oldText, newText, options);

            Assert.Equal(oldText, ReconstructOldText(result));
            Assert.Equal(newText, ReconstructNewText(result));
            Assert.Equal(!string.Equals(oldText, newText, StringComparison.Ordinal), result.HasDifferences);
        }
    }

    [Fact]
    public void ComputeDiff_Myers_ModifiedRunSlidingOverUniformRegion_ReconstructsOldAndNewText()
    {
        // A run of modified chunks sliding across a long uniform region used to be re-scanned from its
        // start on every step, which made the post-processing pass quadratic in the size of the region.
        const int Count = 20_000;
        var oldText = JoinLines([.. Enumerable.Repeat("a", Count).Prepend("HEAD")]);
        var newText = JoinLines([.. Enumerable.Repeat("a", Count + (Count / 2))]);

        var result = Diff.ComputeDiff(oldText, newText, new TextDiffOptions { Algorithm = TextDiffAlgorithm.Myers });

        Assert.True(result.HasDifferences);
        Assert.Equal(oldText, ReconstructOldText(result));
        Assert.Equal(newText, ReconstructNewText(result));
    }

    [Fact]
    public void ComputeDiff_Histogram_ManyAnchors_DoesNotOverflowTheStack()
    {
        // Every second line differs, so each level of the histogram recursion consumes a single anchor.
        // Recursing on both sides of the anchor made the depth proportional to the number of anchors.
        const int Count = 3_000;
        var oldLines = new string[Count];
        var newLines = new string[Count];
        for (var i = 0; i < Count; i++)
        {
            var suffix = i.ToString(CultureInfo.InvariantCulture);
            oldLines[i] = "u" + suffix;
            newLines[i] = (i % 2 is 0 ? "u" : "v") + suffix;
        }

        var oldText = JoinLines(oldLines);
        var newText = JoinLines(newLines);

        // A dedicated thread with an explicit stack size keeps the guard meaningful whatever the test host uses.
        TextDiffResult? result = null;
        var thread = new Thread(
            () => result = Diff.ComputeDiff(oldText, newText, new TextDiffOptions { Algorithm = TextDiffAlgorithm.Histogram }),
            maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();

        Assert.NotNull(result);
        Assert.Equal(oldText, ReconstructOldText(result));
        Assert.Equal(newText, ReconstructNewText(result));
    }

    [Theory]
    [InlineData(TextDiffAlgorithm.Patience)]
    [InlineData(TextDiffAlgorithm.Histogram)]
    public void ComputeDiff_NestedAnchors_DoesNotOverflowTheStack(TextDiffAlgorithm algorithm)
    {
        // Each region holds a single anchor, and the region before it holds the next one, so recursing on the regions
        // around the anchors went one level deeper every 4 lines.
        const int Depth = 5_000;
        var oldText = JoinLines(CreateNestedAnchorLines(Depth, "old"));
        var newText = JoinLines(CreateNestedAnchorLines(Depth, "new"));

        TextDiffResult? result = null;
        var thread = new Thread(
            () => result = Diff.ComputeDiff(oldText, newText, new TextDiffOptions { Algorithm = algorithm }),
            maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();

        Assert.NotNull(result);
        Assert.Equal(oldText, ReconstructOldText(result));
        Assert.Equal(newText, ReconstructNewText(result));

        // Every line the two sides share is matched
        Assert.Equal((2 * Depth) + 1, result.Entries.Count(entry => entry.Operation is TextDiffOperation.Equal));
    }

    [Fact]
    public void ComputeDiff_Histogram_ManyAnchors_IsNotQuadraticInTheAnchorCount()
    {
        // Rebuilding the occurrence table to consume a single anchor made this input cost O(n * anchors):
        // it took over 30s at this size and ~11.6s at 20k lines. Collecting every anchor from one pass
        // brings it to a few tens of milliseconds, so the budget below only trips on a real regression.
        const int Count = 50_000;
        var oldLines = new string[Count];
        var newLines = new string[Count];
        for (var i = 0; i < Count; i++)
        {
            var suffix = i.ToString(CultureInfo.InvariantCulture);
            oldLines[i] = "u" + suffix;
            newLines[i] = (i % 2 is 0 ? "u" : "v") + suffix;
        }

        var oldText = JoinLines(oldLines);
        var newText = JoinLines(newLines);

        TextDiffResult? result = null;
        var thread = new Thread(() => result = Diff.ComputeDiff(oldText, newText, new TextDiffOptions { Algorithm = TextDiffAlgorithm.Histogram }));
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "The histogram anchor search did not complete in 20s.");
        Assert.NotNull(result);
        Assert.Equal(oldText, ReconstructOldText(result));
        Assert.Equal(newText, ReconstructNewText(result));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void ComputeDiff_Histogram_HighlyRepetitiveInput_FallsBackToMyers()
    {
        // Every token occurs hundreds of times on each side, so the best anchor scores far above
        // MaxAnchorScore and the region is handed to the fallback algorithm instead of being anchored
        // on a token that appears everywhere.
        const int Count = 2_000;
        var random = new Random(20260827);
        var oldLines = new string[Count];
        var newLines = new string[Count];
        for (var i = 0; i < Count; i++)
        {
            oldLines[i] = "line" + random.Next(3).ToString(CultureInfo.InvariantCulture);
            newLines[i] = "line" + random.Next(3).ToString(CultureInfo.InvariantCulture);
        }

        var oldText = JoinLines(oldLines);
        var newText = JoinLines(newLines);

        var result = Diff.ComputeDiff(oldText, newText, new TextDiffOptions { Algorithm = TextDiffAlgorithm.Histogram });

        Assert.True(result.HasDifferences);
        Assert.Equal(oldText, ReconstructOldText(result));
        Assert.Equal(newText, ReconstructNewText(result));
    }

    [Fact]
    public void DocumentationExample_WorkLimit()
    {
        #region TextDiff_WorkLimit
        using var cancellationTokenSource = new CancellationTokenSource();
        var options = new TextDiffOptions
        {
            Timeout = TimeSpan.FromSeconds(1),  // Past this time, the remaining regions are reported as replaced
            MaxEditCost = 1000,                 // Past this many edits in a region, Myers settles for a non-minimal diff
        };

        var result = TextDiff.ComputeDiff("one\ntwo\n", "one\n2\n", options, cancellationTokenSource.Token);
        Assert.True(result.HasDifferences);
        #endregion
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_TimeoutReached_ReplacesTheRemainingRegion(TextDiffAlgorithm algorithm)
    {
        var options = new TextDiffOptions { Algorithm = algorithm, Timeout = TimeSpan.Zero };

        var result = Diff.ComputeDiff(JoinLines("1", "2", "3", "4", "5"), JoinLines("1", "X", "3", "Y", "5"), options);

        // The common start and end are still matched, but the "3" in the middle is not
        Assert.Equal(
            [
                new TextDiffEntry(TextDiffOperation.Equal, "1\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "2\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "3\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "4\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "X\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "3\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "Y\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "5"),
            ],
            result.Entries);
    }

    [Fact]
    public void ComputeDiff_Myers_MaxEditCostZero_ReplacesTheChangedRegion()
    {
        var options = new TextDiffOptions { MaxEditCost = 0 };

        var result = Diff.ComputeDiff(JoinLines("1", "2", "3", "4", "5"), JoinLines("1", "X", "3", "Y", "5"), options);

        Assert.Equal(
            [
                new TextDiffEntry(TextDiffOperation.Equal, "1\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "2\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "3\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "4\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "X\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "3\n"),
                new TextDiffEntry(TextDiffOperation.Insert, "Y\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "5"),
            ],
            result.Entries);
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void ComputeDiff_AllAlgorithms_MaxEditCost_ReconstructsOldAndNewText(TextDiffAlgorithm algorithm)
    {
        var random = new Random(20261108);
        for (var iteration = 0; iteration < 300; iteration++)
        {
            var alphabet = random.Next(1, 8);
            var oldText = JoinLines(CreateRandomLines(random, alphabet));
            var newText = JoinLines(CreateRandomLines(random, alphabet));
            var minimal = Diff.ComputeDiff(oldText, newText, new TextDiffOptions { Algorithm = algorithm });
            var limited = Diff.ComputeDiff(oldText, newText, new TextDiffOptions { Algorithm = algorithm, MaxEditCost = random.Next(0, 10) });

            Assert.Equal(oldText, ReconstructOldText(limited));
            Assert.Equal(newText, ReconstructNewText(limited));
            Assert.Equal(minimal.HasDifferences, limited.HasDifferences);
            Assert.True(CountEdits(limited) >= CountEdits(minimal) || algorithm is not TextDiffAlgorithm.Myers);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void ComputeDiff_Myers_MaxEditCostAboveTheEditDistance_IsMinimal()
    {
        var random = new Random(20261109);
        for (var iteration = 0; iteration < 300; iteration++)
        {
            var alphabet = random.Next(1, 8);
            var oldText = JoinLines(CreateRandomLines(random, alphabet));
            var newText = JoinLines(CreateRandomLines(random, alphabet));
            var minimal = Diff.ComputeDiff(oldText, newText);
            var limited = Diff.ComputeDiff(oldText, newText, new TextDiffOptions { MaxEditCost = CountEdits(minimal) });

            Assert.Equal(minimal.Entries, limited.Entries);
        }
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_LargeUnrelatedTexts_StopsAtTheTimeout(TextDiffAlgorithm algorithm)
    {
        // Without a limit, a character diff of these texts takes far longer than the timeout with every algorithm
        var oldText = CreateLargeUnrelatedText(seed: 1);
        var newText = CreateLargeUnrelatedText(seed: 2);
        var options = new TextDiffOptions { Algorithm = algorithm, Chunker = TextChunker.Characters, Timeout = TimeSpan.FromMilliseconds(100) };

        TextDiffResult? result = null;
        var thread = new Thread(() => result = Diff.ComputeDiff(oldText, newText, options));
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The diff did not stop at its timeout.");
        Assert.NotNull(result);
        Assert.Equal(oldText, ReconstructOldText(result));
        Assert.Equal(newText, ReconstructNewText(result));
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_LargeUnrelatedTexts_StopsWhenCanceled(TextDiffAlgorithm algorithm)
    {
        var oldText = CreateLargeUnrelatedText(seed: 1);
        var newText = CreateLargeUnrelatedText(seed: 2);
        var options = new TextDiffOptions { Algorithm = algorithm, Chunker = TextChunker.Characters };
        using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        Exception? exception = null;
        var thread = new Thread(() => exception = Record.Exception(() => Diff.ComputeDiff(oldText, newText, options, cancellationTokenSource.Token)));
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The diff did not stop when canceled.");
        Assert.IsType<OperationCanceledException>(exception);
    }

    [Fact]
    public void ComputeDiff_Myers_LargeUnrelatedTexts_MaxEditCostBoundsTheWork()
    {
        // The edit distance is in the tens of thousands, which makes the search slow without the limit. A small
        // limit splits the regions close to their corners, so this also checks the recursion depth stays bounded.
        var oldText = CreateLargeUnrelatedText(seed: 1);
        var newText = CreateLargeUnrelatedText(seed: 2);
        foreach (var maxEditCost in (int[])[1, 64])
        {
            var options = new TextDiffOptions { Chunker = TextChunker.Characters, MaxEditCost = maxEditCost };

            TextDiffResult? result = null;
            var thread = new Thread(() => result = Diff.ComputeDiff(oldText, newText, options), maxStackSize: 512 * 1024);
            thread.Start();

            Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The diff did not stop at its edit cost limit.");
            Assert.NotNull(result);
            Assert.Equal(oldText, ReconstructOldText(result));
            Assert.Equal(newText, ReconstructNewText(result));
        }
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_CanceledToken_Throws(TextDiffAlgorithm algorithm)
    {
        var options = new TextDiffOptions { Algorithm = algorithm };

        Assert.Throws<OperationCanceledException>(() => Diff.ComputeDiff("a", "a", options, new CancellationToken(canceled: true)));
        Assert.Throws<OperationCanceledException>(() => Diff.ComputeDiff("a", "b", options, new CancellationToken(canceled: true)));
        Assert.Throws<OperationCanceledException>(() => Diff.ComputeHierarchyDiff("a b", "a c", [TextChunker.Words, TextChunker.Characters], options, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void ComputeHierarchyDiff_TimeoutReached_ReplacesTheRemainingRegions()
    {
        var options = new TextDiffOptions { Timeout = TimeSpan.Zero };

        var result = Diff.ComputeHierarchyDiff("same\nab\n", "same\naX\n", [TextChunker.Lines, TextChunker.Characters], options);

        Assert.Equal("same\nab\n", ReconstructHierarchyOldText(result));
        Assert.Equal("same\naX\n", ReconstructHierarchyNewText(result));
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(-1000)]
    public void ComputeDiff_NegativeTimeout_Throws(int milliseconds)
    {
        var options = new TextDiffOptions { Timeout = TimeSpan.FromMilliseconds(milliseconds) };

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => Diff.ComputeDiff("a", "b", options));
        Assert.Equal("options", exception.ParamName);
    }

    [Fact]
    public void ComputeDiff_InfiniteTimeout_DoesNotThrow()
    {
        var options = new TextDiffOptions { Timeout = Timeout.InfiniteTimeSpan };

        Assert.True(Diff.ComputeDiff("a", "b", options).HasDifferences);
    }

    [Fact]
    public void ComputeDiff_NegativeMaxEditCost_Throws()
    {
        var options = new TextDiffOptions { MaxEditCost = -1 };

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => Diff.ComputeDiff("a", "b", options));
        Assert.Equal("options", exception.ParamName);
    }

    [Fact]
    public void ComputeDiff_InsertLine()
    {
        var result = Diff.ComputeDiff("line1\nline3", "line1\nline2\nline3");

        Assert.True(result.HasDifferences);
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Insert && e.Text.Equals("line2\n", StringComparison.Ordinal));
    }

    [Fact]
    public void ComputeDiff_DeleteLine()
    {
        var result = Diff.ComputeDiff("line1\nline2\nline3", "line1\nline3");

        Assert.True(result.HasDifferences);
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Delete && e.Text.Equals("line2\n", StringComparison.Ordinal));
    }

    [Fact]
    public void ComputeDiff_ModifyLine()
    {
        var result = Diff.ComputeDiff("line1\noriginal\nline3", "line1\nmodified\nline3");

        Assert.True(result.HasDifferences);
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Delete && e.Text.Equals("original\n", StringComparison.Ordinal));
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Insert && e.Text.Equals("modified\n", StringComparison.Ordinal));
    }

    [Fact]
    public void ComputeDiff_CompletelyDifferent()
    {
        var result = Diff.ComputeDiff("aaa", "bbb");

        Assert.True(result.HasDifferences);
    }

    [Fact]
    public void ComputeDiff_OldEmpty_AllInserts()
    {
        var result = Diff.ComputeDiff("", "line1\nline2");

        Assert.True(result.HasDifferences);
        // The empty old text produces one empty chunk; new text produces inserts
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Insert);
    }

    [Fact]
    public void ComputeDiff_NewEmpty_AllDeletes()
    {
        var result = Diff.ComputeDiff("line1\nline2", "");

        Assert.True(result.HasDifferences);
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Delete);
    }

    // Word-level tests
    [Fact]
    public void ComputeDiff_WordLevel_InsertWord()
    {
        var options = new TextDiffOptions { Chunker = TextChunker.Words };
        var result = Diff.ComputeDiff("hello world", "hello beautiful world", options);

        Assert.True(result.HasDifferences);
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Insert && e.Text.Equals("beautiful", StringComparison.Ordinal));
    }

    [Fact]
    public void ComputeDiff_WordLevel_DeleteWord()
    {
        var options = new TextDiffOptions { Chunker = TextChunker.Words };
        var result = Diff.ComputeDiff("hello beautiful world", "hello world", options);

        Assert.True(result.HasDifferences);
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Delete && e.Text.Equals("beautiful", StringComparison.Ordinal));
    }

    // Character-level tests
    [Fact]
    public void ComputeDiff_CharacterLevel_SingleChange()
    {
        var options = new TextDiffOptions { Chunker = TextChunker.Characters };
        var result = Diff.ComputeDiff("abc", "adc", options);

        Assert.True(result.HasDifferences);
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Delete && e.Text.Equals("b", StringComparison.Ordinal));
        Assert.Contains(result.Entries, e => e.Operation == TextDiffOperation.Insert && e.Text.Equals("d", StringComparison.Ordinal));
    }

    [Fact]
    public void ComputeDiff_CharacterLevel_IdenticalTexts()
    {
        var options = new TextDiffOptions { Chunker = TextChunker.Characters };
        var result = Diff.ComputeDiff("abc", "abc", options);

        Assert.False(result.HasDifferences);
    }

    // IgnoreCase tests
    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_IgnoreOptions_ReconstructsOldAndNewText(TextDiffAlgorithm algorithm)
    {
        var random = new Random(20260827);

        foreach (var chunker in new[] { TextChunker.Lines, TextChunker.Words, TextChunker.Characters })
        {
            foreach (var ignoreCase in new[] { false, true })
            {
                foreach (var ignoreWhitespace in new[] { false, true })
                {
                    foreach (var ignoreEndOfLine in new[] { false, true })
                    {
                        var options = new TextDiffOptions
                        {
                            Algorithm = algorithm,
                            Chunker = chunker,
                            IgnoreCase = ignoreCase,
                            IgnoreWhitespace = ignoreWhitespace,
                            IgnoreEndOfLine = ignoreEndOfLine,
                        };

                        for (var iteration = 0; iteration < 10; iteration++)
                        {
                            var oldText = CreateNoisyText(random);
                            var newText = CreateNoisyText(random);

                            var result = Diff.ComputeDiff(oldText, newText, options);

                            // IgnoreEndOfLine normalizes the input before chunking, so that is what the entries carry.
                            var expectedOld = ignoreEndOfLine ? oldText.ReplaceLineEndings("\n") : oldText;
                            var expectedNew = ignoreEndOfLine ? newText.ReplaceLineEndings("\n") : newText;

                            Assert.Equal(expectedOld, ReconstructOldText(result));
                            Assert.Equal(expectedNew, ReconstructNewText(result));
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void ComputeDiff_IgnoreCase_EqualEntryKeepsBothSides()
    {
        var result = Diff.ComputeDiff("Hello\nWORLD", "hello\nworld", new TextDiffOptions { IgnoreCase = true });

        Assert.False(result.HasDifferences);
        Assert.Collection(
            result.Entries,
            entry =>
            {
                Assert.Equal(TextDiffOperation.Equal, entry.Operation);
                Assert.Equal("Hello\n", entry.OldText);
                Assert.Equal("hello\n", entry.NewText);
                Assert.Equal("Hello\n", entry.Text);
            },
            entry =>
            {
                Assert.Equal(TextDiffOperation.Equal, entry.Operation);
                Assert.Equal("WORLD", entry.OldText);
                Assert.Equal("world", entry.NewText);
                Assert.Equal("WORLD", entry.Text);
            });
    }

    [Fact]
    public void TextDiffEntry_DeleteAndInsert_ExposeOnlyTheirOwnSide()
    {
        var result = Diff.ComputeDiff("removed\ncommon", "added\ncommon");

        var deleted = Assert.Single(result.Entries, e => e.Operation == TextDiffOperation.Delete);
        Assert.Equal("removed\n", deleted.OldText);
        Assert.Null(deleted.NewText);
        Assert.Equal("removed\n", deleted.Text);

        var inserted = Assert.Single(result.Entries, e => e.Operation == TextDiffOperation.Insert);
        Assert.Null(inserted.OldText);
        Assert.Equal("added\n", inserted.NewText);
        Assert.Equal("added\n", inserted.Text);
    }

    [Fact]
    public void TextDiffEntry_EqualityDistinguishesTheNewSide()
    {
        var a = new TextDiffEntry(TextDiffOperation.Equal, "Hello", "hello");
        var b = new TextDiffEntry(TextDiffOperation.Equal, "Hello", "hello");
        var c = new TextDiffEntry(TextDiffOperation.Equal, "Hello", "Hello");

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
        Assert.True(a != c);
    }

    [Fact]
    public void ComputeDiff_IgnoreCase_NoDifferences()
    {
        var options = new TextDiffOptions { IgnoreCase = true };
        var result = Diff.ComputeDiff("Hello\nWorld", "hello\nworld", options);

        Assert.False(result.HasDifferences);
    }

    [Fact]
    public void ComputeDiff_CaseSensitive_HasDifferences()
    {
        var result = Diff.ComputeDiff("Hello\nWorld", "hello\nworld");

        Assert.True(result.HasDifferences);
    }

    // IgnoreWhitespace tests
    [Fact]
    public void ComputeDiff_IgnoreWhitespace_NoDifferences()
    {
        var options = new TextDiffOptions { IgnoreWhitespace = true };
        var result = Diff.ComputeDiff("  hello  \n  world  ", "hello\nworld", options);

        Assert.False(result.HasDifferences);
    }

    [Fact]
    public void ComputeDiff_WhitespaceSensitive_HasDifferences()
    {
        var result = Diff.ComputeDiff("  hello  \n  world  ", "hello\nworld");

        Assert.True(result.HasDifferences);
    }

    // IgnoreEndOfLine tests
    [Fact]
    public void ComputeDiff_IgnoreEndOfLine_CrLfVsLf()
    {
        var options = new TextDiffOptions { IgnoreEndOfLine = true };
        var result = Diff.ComputeDiff("line1\r\nline2", "line1\nline2", options);

        Assert.False(result.HasDifferences);
    }

    [Fact]
    public void ComputeDiff_IgnoreEndOfLine_CrVsLf()
    {
        var options = new TextDiffOptions { IgnoreEndOfLine = true };
        var result = Diff.ComputeDiff("line1\rline2", "line1\nline2", options);

        Assert.False(result.HasDifferences);
    }

    [Fact]
    public void ComputeDiff_IgnoreEndOfLine_UnicodeLineTerminators()
    {
        var options = new TextDiffOptions { IgnoreEndOfLine = true };
        var result = Diff.ComputeDiff("line1\u0085line2", "line1\nline2", options);
        Assert.False(result.HasDifferences);

        result = Diff.ComputeDiff("line1\u2028line2", "line1\nline2", options);
        Assert.False(result.HasDifferences);

        result = Diff.ComputeDiff("line1\u2029line2", "line1\nline2", options);
        Assert.False(result.HasDifferences);
    }

    [Fact]
    public void ComputeDiff_IgnoreEndOfLine_KeepsTheFormFeed()
    {
        var options = new TextDiffOptions { IgnoreEndOfLine = true };

        Assert.True(Diff.ComputeDiff("a\fb", "a\nb", options).HasDifferences);

        var result = Diff.ComputeDiff("a\fb\r\n\rc\u0085\u2028\r", "a\fb\n\nc\n\n\n", options);
        Assert.False(result.HasDifferences);
        Assert.Equal(["a\fb\n", "\n", "c\n", "\n", "\n", ""], result.Entries.Select(entry => entry.OldText));
    }

    [Fact]
    public void ComputeDiff_EndOfLineSensitive_HasDifferences()
    {
        var result = Diff.ComputeDiff("line1\r\nline2", "line1\nline2");

        Assert.True(result.HasDifferences);
    }

    // Combined options
    [Fact]
    public void ComputeDiff_IgnoreCaseAndWhitespace()
    {
        var options = new TextDiffOptions { IgnoreCase = true, IgnoreWhitespace = true };
        var result = Diff.ComputeDiff("  HELLO  \n  WORLD  ", "hello\nworld", options);

        Assert.False(result.HasDifferences);
    }

    // TextDiffEntry equality
    [Fact]
    public void TextDiffEntry_Equality()
    {
        var a = new TextDiffEntry(TextDiffOperation.Equal, "hello");
        var b = new TextDiffEntry(TextDiffOperation.Equal, "hello");
        var c = new TextDiffEntry(TextDiffOperation.Insert, "hello");
        var d = new TextDiffEntry(TextDiffOperation.Equal, "world");

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.NotEqual(a, d);
        Assert.True(a == b);
        Assert.True(a != c);
    }

    [Fact]
    public void TextDiffResult_ToString_ContainsSummaryAndOperations()
    {
        var result = Diff.ComputeDiff("line1\nline2\n", "line1\nline3\n");

        var text = result.ToString();

        Assert.Equal("Insertions: 1, Deletions: 1, Equals: 2", text);
    }

    [Fact]
    public void ComputeDiff_InvalidAlgorithm_ThrowsWithTheOptionsParamName()
    {
        var options = new TextDiffOptions { Algorithm = (TextDiffAlgorithm)99 };
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => Diff.ComputeDiff("a", "b", options));
        Assert.Equal("options", exception.ParamName);
    }

    [Fact]
    public void ComputeHierarchyDiff_InvalidAlgorithm_ThrowsWithTheOptionsParamName()
    {
        var options = new TextDiffOptions { Algorithm = (TextDiffAlgorithm)99 };
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => Diff.ComputeHierarchyDiff("a", "b", [TextChunker.Lines, TextChunker.Words], options));
        Assert.Equal("options", exception.ParamName);
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_DefinedAlgorithm_DoesNotThrow(TextDiffAlgorithm algorithm)
    {
        var result = Diff.ComputeDiff("a", "b", new TextDiffOptions { Algorithm = algorithm });

        Assert.True(result.HasDifferences);
    }

    [Fact]
    public void ComputeHierarchyDiff_NullChunkers_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Diff.ComputeHierarchyDiff("a", "b", chunkers: null!));
    }

    [Fact]
    public void ComputeHierarchyDiff_InvalidChunkers_Throws()
    {
        var exception = Assert.Throws<ArgumentException>(() => Diff.ComputeHierarchyDiff("a", "b", [TextChunker.Lines]));
        Assert.Equal("chunkers", exception.ParamName);

        exception = Assert.Throws<ArgumentException>(() =>
        {
            IReadOnlyList<TextChunker> chunkers = [TextChunker.Lines, null!];
            _ = Diff.ComputeHierarchyDiff("a", "b", chunkers);
        });
        Assert.Equal("chunkers", exception.ParamName);
    }

    [Fact]
    public void ComputeHierarchyDiff_LinesThenWords_NestedChange()
    {
        const string OldText = "line1\nhello world\nline3";
        const string NewText = "line1\nhello brave world\nline3";

        var result = Diff.ComputeHierarchyDiff(OldText, NewText, [TextChunker.Lines, TextChunker.Words]);

        Assert.True(result.HasDifferences);
        Assert.Equal(OldText, ReconstructHierarchyOldText(result));
        Assert.Equal(NewText, ReconstructHierarchyNewText(result));

        var replacedLine = Assert.Single(result.Entries, e => e.Operation == TextDiffHierarchyOperation.Replace);
        Assert.Equal("hello world\n", replacedLine.OldText);
        Assert.Equal("hello brave world\n", replacedLine.NewText);
        Assert.Contains(replacedLine.Children, e => e.Operation == TextDiffHierarchyOperation.Insert && e.NewText == "brave");
    }

    [Fact]
    public void ComputeHierarchyDiff_LinesWordsCharacters_NestedReplaceWithChildren()
    {
        const string OldText = "line1\ncolor";
        const string NewText = "line1\ncolour";

        var result = Diff.ComputeHierarchyDiff(OldText, NewText, [TextChunker.Lines, TextChunker.Words, TextChunker.Characters]);

        Assert.True(result.HasDifferences);
        Assert.Equal(OldText, ReconstructHierarchyOldText(result));
        Assert.Equal(NewText, ReconstructHierarchyNewText(result));

        var replacedLine = Assert.Single(result.Entries, e => e.Operation == TextDiffHierarchyOperation.Replace);
        var replacedWord = Assert.Single(replacedLine.Children, e => e.Operation == TextDiffHierarchyOperation.Replace);
        Assert.Contains(replacedWord.Children, e => e.Operation == TextDiffHierarchyOperation.Insert && e.NewText == "u");
    }

    [Fact]
    public void ComputeHierarchyDiff_WordsThenCharacters_NestedChanges()
    {
        const string OldText = "cat dog";
        const string NewText = "cot doge";

        var result = Diff.ComputeHierarchyDiff(OldText, NewText, [TextChunker.Words, TextChunker.Characters]);

        Assert.True(result.HasDifferences);
        Assert.Equal(OldText, ReconstructHierarchyOldText(result));
        Assert.Equal(NewText, ReconstructHierarchyNewText(result));

        var replacedEntries = result.Entries.Where(e => e.Operation == TextDiffHierarchyOperation.Replace).ToList();
        Assert.HasCount(2, replacedEntries);

        Assert.Contains(replacedEntries[0].Children, e => e.Operation == TextDiffHierarchyOperation.Delete && e.OldText == "a");
        Assert.Contains(replacedEntries[0].Children, e => e.Operation == TextDiffHierarchyOperation.Insert && e.NewText == "o");
        Assert.Contains(replacedEntries[1].Children, e => e.Operation == TextDiffHierarchyOperation.Insert && e.NewText == "e");
    }

    [Fact]
    public void ComputeHierarchyDiff_IgnoreCase_PropagatesToNestedLevels()
    {
        var options = new TextDiffOptions { IgnoreCase = true };
        var result = Diff.ComputeHierarchyDiff("Hello World", "hello world", [TextChunker.Words, TextChunker.Characters], options);

        Assert.False(result.HasDifferences);
        Assert.All(result.Entries, e => Assert.Equal(TextDiffHierarchyOperation.Equal, e.Operation));
    }

    // Custom TextChunker
    [Fact]
    public void ComputeDiff_CustomChunker()
    {
        var options = new TextDiffOptions { Chunker = new SentenceChunker() };
        var result = Diff.ComputeDiff("Hello world. Goodbye world.", "Hello world. Hi world.", options);

        Assert.True(result.HasDifferences);
    }

    #region TextDiff_CustomChunker
    // Splits after each '.' and the spaces that follow it, so the chunks concatenate back to the text
    private sealed class SentenceChunker : TextChunker
    {
        public override IEnumerable<string> Chunk(ReadOnlySpan<char> value)
        {
            var sentences = new List<string>();
            while (!value.IsEmpty)
            {
                var end = value.IndexOf('.') + 1;
                if (end is 0)
                {
                    end = value.Length; // The last sentence has no '.'
                }

                while (end < value.Length && value[end] == ' ')
                {
                    end++;
                }

                sentences.Add(value[..end].ToString());
                value = value[end..];
            }

            return sentences;
        }
    }
    #endregion

    // Line chunker preserves line endings in chunks
    [Fact]
    public void LineChunker_PreservesLineEndings()
    {
        var chunks = TextChunker.Lines.Chunk("line1\nline2\r\nline3").ToList();

        Assert.HasCount(3, chunks);
        Assert.Equal("line1\n", chunks[0]);
        Assert.Equal("line2\r\n", chunks[1]);
        Assert.Equal("line3", chunks[2]);
    }

    [Fact]
    public void LineChunker_UnicodeLineTerminators()
    {
        var chunks = TextChunker.Lines.Chunk("line1\u0085line2\u2028line3\u2029line4").ToList();

        Assert.HasCount(4, chunks);
        Assert.Equal("line1\u0085", chunks[0]);
        Assert.Equal("line2\u2028", chunks[1]);
        Assert.Equal("line3\u2029", chunks[2]);
        Assert.Equal("line4", chunks[3]);
    }

    // Word chunker tests
    [Fact]
    public void WordChunker_SplitsOnWhitespace()
    {
        var chunks = TextChunker.Words.Chunk("hello  world").ToList();

        Assert.HasCount(3, chunks);
        Assert.Equal("hello", chunks[0]);
        Assert.Equal("  ", chunks[1]);
        Assert.Equal("world", chunks[2]);
    }

    // Character chunker tests
    [Fact]
    public void CharacterChunker_SplitsEachCharacter()
    {
        var chunks = TextChunker.Characters.Chunk("abc").ToList();

        Assert.HasCount(3, chunks);
        Assert.Equal("a", chunks[0]);
        Assert.Equal("b", chunks[1]);
        Assert.Equal("c", chunks[2]);
    }

    [Fact]
    public void DocumentationExample_DetectMoves()
    {
        #region TextDiff_DetectMoves
        var options = new TextDiffOptions { DetectMoves = true };

        var result = TextDiff.ComputeDiff("a\nb\nc\nd\n", "a\nc\nd\nb\n", options);

        // The deleted "b" and the inserted "b" share move 0
        Assert.Equal(
            [
                new TextDiffEntry(TextDiffOperation.Equal, "a\n"),
                new TextDiffEntry(TextDiffOperation.Delete, "b\n", null, moveId: 0),
                new TextDiffEntry(TextDiffOperation.Equal, "c\n"),
                new TextDiffEntry(TextDiffOperation.Equal, "d\n"),
                new TextDiffEntry(TextDiffOperation.Insert, null, "b\n", moveId: 0),
                new TextDiffEntry(TextDiffOperation.Equal, ""),
            ],
            result.Entries);
        #endregion
    }

    [Fact]
    public void ComputeDiff_DetectMovesDisabled_HasNoMoveId()
    {
        var result = TextDiff.ComputeDiff("a\nb\nc\nd\n", "a\nc\nd\nb\n");

        Assert.All(result.Entries, entry => entry.MoveId is null);
    }

    [Fact]
    public void ComputeDiff_DetectMoves_BlockOfSeveralChunksSharesOneId()
    {
        var options = new TextDiffOptions { DetectMoves = true };

        var result = TextDiff.ComputeDiff("x\ny\na\nb\nc\nd\ne\n", "a\nb\nc\nd\nx\ny\ne\nnew\n", options);

        var moved = result.Entries.Where(entry => entry.MoveId is not null).ToArray();
        Assert.Equal(["x\n", "y\n", "x\n", "y\n"], moved.Select(entry => entry.Text));
        Assert.All(moved, entry => entry.MoveId is 0);
        Assert.Equal(TextDiffOperation.Insert, result.Entries.Single(entry => entry.Text is "new\n").Operation);
        Assert.Null(result.Entries.Single(entry => entry.Text is "new\n").MoveId);
    }

    [Fact]
    public void ComputeDiff_DetectMoves_TwoMoves()
    {
        var options = new TextDiffOptions { DetectMoves = true };

        var result = TextDiff.ComputeDiff("a\nb\nc\nd\ne\n", "b\nc\na\nd\ne\n", options);

        Assert.Equal([0, 0], result.Entries.Where(entry => entry.Text is "a\n" && entry.Operation is not TextDiffOperation.Equal).Select(entry => entry.MoveId!.Value));
        Assert.Equal("Delete (move 0): a\n", result.Entries.First(entry => entry.MoveId is not null).ToString());
    }

    [Fact]
    public void ComputeDiff_DetectMoves_WhitespaceOnlyBlockIsNotAMove()
    {
        var options = new TextDiffOptions { DetectMoves = true };

        // The empty line moves to the end: deleting and inserting it is the minimal diff
        var result = TextDiff.ComputeDiff("\na\nb\nc\n", "a\nb\nc\n\n", options);

        Assert.Equal(TextDiffOperation.Delete, result.Entries[0].Operation);
        Assert.All(result.Entries, entry => entry.MoveId is null);
    }

    [Fact]
    public void ComputeDiff_DetectMoves_ReplacedInPlaceIsNotAMove()
    {
        // An expired timeout replaces the whole region, so "a" and "b" are deleted and inserted in the same block
        var options = new TextDiffOptions { DetectMoves = true, Timeout = TimeSpan.Zero };

        var result = TextDiff.ComputeDiff("a\nb\n", "b\na\n", options);

        Assert.All(result.Entries, entry => entry.MoveId is null);
    }

    [Fact]
    public void ComputeDiff_DetectMoves_RepeatedLinesReplacedAsOneBlock_AreNotMoves()
    {
        // MaxEditCost = 0 replaces the whole region, so every inserted "x" is in the block of every deleted "x"
        var repeatedLines = string.Concat(Enumerable.Repeat("x\n", 20_000));
        var options = new TextDiffOptions { DetectMoves = true, MaxEditCost = 0 };

        var result = TextDiff.ComputeDiff("left\n" + repeatedLines + "endleft\n", "right\n" + repeatedLines + "endright\n", options);

        Assert.All(result.Entries, entry => entry.MoveId is null);
    }

    [Fact]
    public void ComputeDiff_DetectMoves_UsesTheComparisonOptions()
    {
        var options = new TextDiffOptions { DetectMoves = true, IgnoreCase = true };

        var result = TextDiff.ComputeDiff("Moved\na\nb\n", "a\nb\nMOVED\n", options);

        Assert.HasCount(2, result.Entries.Where(entry => entry.MoveId is 0));
    }

    [Fact]
    public void ComputeDiff_DetectMoves_BlockStartingWithBlankLines()
    {
        var options = new TextDiffOptions { DetectMoves = true };

        // Only two of the three deleted blank lines are inserted before "x"
        var result = TextDiff.ComputeDiff("\n\n\nx\na\nb\nc\nd\ne\n", "a\nb\nc\nd\ne\n\n\nx\n", options);

        Assert.Equal([null, 0, 0, 0], result.Entries.Where(entry => entry.Operation is TextDiffOperation.Delete).Select(entry => entry.MoveId));
        Assert.Equal([0, 0, 0], result.Entries.Where(entry => entry.Operation is TextDiffOperation.Insert).Select(entry => entry.MoveId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("x\n")]
    public void ComputeDiff_DetectMoves_LongBlockOfBlankLines_IsNotQuadratic(string afterBlankLines)
    {
        const int LineCount = 50_000;
        var blankLines = new string('\n', LineCount);
        var lines = string.Concat(Enumerable.Range(0, LineCount + 10).Select(i => string.Create(CultureInfo.InvariantCulture, $"l{i}\n")));

        // The insertions of "x" follow fewer blank lines than its deletion
        var inserted = string.Concat(Enumerable.Repeat(new string('\n', LineCount / 4) + "y\n" + afterBlankLines, 4));
        var options = new TextDiffOptions { DetectMoves = true, Algorithm = TextDiffAlgorithm.Patience };

        // The quadratic search takes minutes
        using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var result = TextDiff.ComputeDiff(blankLines + afterBlankLines + lines, lines + inserted, options, cancellationTokenSource.Token);

        Assert.True(result.HasDifferences);
        Assert.HasCount(afterBlankLines.Length is 0 ? 0 : 2, result.Entries.Where(entry => entry.MoveId is not null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void ComputeDiff_DetectMoves_MatchesExhaustiveReference(bool ignoreWhitespace)
    {
        string[] alphabet = ["", "", "", " ", "a", "b", " b"];
        var random = new Random(99);
        var moveCount = 0;
        for (var iteration = 0; iteration < 1000; iteration++)
        {
            var oldText = string.Join('\n', Enumerable.Range(0, random.Next(60)).Select(_ => alphabet[random.Next(alphabet.Length)]));
            var newText = string.Join('\n', Enumerable.Range(0, random.Next(60)).Select(_ => alphabet[random.Next(alphabet.Length)]));
            var options = new TextDiffOptions { IgnoreWhitespace = ignoreWhitespace, DetectMoves = true };

            var expected = DetectMovesReference(TextDiff.ComputeDiff(oldText, newText, new TextDiffOptions { IgnoreWhitespace = ignoreWhitespace }).Entries, ignoreWhitespace);
            var actual = TextDiff.ComputeDiff(oldText, newText, options).Entries.Select(entry => entry.MoveId).ToArray();

            Assert.Equal(expected, actual);
            moveCount += actual.Max() + 1 ?? 0;
        }

        Assert.True(moveCount > 1000);
    }

    // Measures the whole match of each deleted chunk with each insertion of the other blocks. The texts are too small to
    // reach the limits on the number of candidates.
    private static int?[] DetectMovesReference(IReadOnlyList<TextDiffEntry> entries, bool ignoreWhitespace)
    {
        var moveIds = new int?[entries.Count];
        var nextMoveId = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var bestStart = -1;
            var bestLength = 0;
            for (var candidate = 0; candidate < entries.Count; candidate++)
            {
                var length = 0;
                while (IsMovable(i + length, TextDiffOperation.Delete)
                    && IsMovable(candidate + length, TextDiffOperation.Insert)
                    && AreEqual(entries[i + length].Text, entries[candidate + length].Text))
                {
                    length++;
                }

                if (length > bestLength && !IsSameBlock(i, candidate))
                {
                    bestStart = candidate;
                    bestLength = length;
                }
            }

            if (entries.Skip(i).Take(bestLength).All(entry => string.IsNullOrWhiteSpace(entry.Text)))
                continue;

            for (var k = 0; k < bestLength; k++)
            {
                moveIds[i + k] = nextMoveId;
                moveIds[bestStart + k] = nextMoveId;
            }

            nextMoveId++;
        }

        return moveIds;

        bool IsMovable(int index, TextDiffOperation operation) => index < entries.Count && entries[index].Operation == operation && moveIds[index] is null;

        bool AreEqual(string left, string right) => ignoreWhitespace ? left.AsSpan().Trim().SequenceEqual(right.AsSpan().Trim()) : string.Equals(left, right, StringComparison.Ordinal);

        bool IsSameBlock(int left, int right) => entries.Skip(Math.Min(left, right)).Take(Math.Abs(left - right)).All(entry => entry.Operation is not TextDiffOperation.Equal);
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void ComputeDiff_AllAlgorithms_DetectMoves_PairsEqualBlocks(TextDiffAlgorithm algorithm)
    {
        var random = new Random(42);
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var oldText = string.Join('\n', CreateRandomLines(random, alphabet: 12));
            var newText = string.Join('\n', CreateRandomLines(random, alphabet: 12));
            var options = new TextDiffOptions { Algorithm = algorithm, DetectMoves = true };

            var result = TextDiff.ComputeDiff(oldText, newText, options);

            Assert.Equal(oldText, ReconstructOldText(result));
            Assert.Equal(newText, ReconstructNewText(result));
            foreach (var move in result.Entries.Where(entry => entry.MoveId is not null).GroupBy(entry => entry.MoveId))
            {
                var deleted = move.Where(entry => entry.Operation is TextDiffOperation.Delete).Select(entry => entry.OldText).ToArray();
                var inserted = move.Where(entry => entry.Operation is TextDiffOperation.Insert).Select(entry => entry.NewText).ToArray();
                Assert.NotEmpty(deleted);
                Assert.Equal(deleted, inserted);
            }
        }
    }

    [Fact]
    public void DocumentationExample_GraphemeChunks()
    {
        #region TextDiff_GraphemeChunks
        // "e" followed by a combining acute accent, an emoji (a surrogate pair), and "\r\n"
        var chunks = TextChunker.Graphemes.Chunk("e\u0301\U0001F600!\r\n");

        Assert.Equal(["e\u0301", "\U0001F600", "!", "\r\n"], chunks);
        #endregion
    }

    [Fact]
    public void ComputeDiff_Graphemes_ReplacesTheWholeEmoji()
    {
        var options = new TextDiffOptions { Chunker = TextChunker.Graphemes };

        var result = TextDiff.ComputeDiff("I \U0001F600 you", "I \U0001F601 you", options);

        Assert.Equal(
            [
                new TextDiffEntry(TextDiffOperation.Equal, "I"),
                new TextDiffEntry(TextDiffOperation.Equal, " "),
                new TextDiffEntry(TextDiffOperation.Delete, "\U0001F600"),
                new TextDiffEntry(TextDiffOperation.Insert, "\U0001F601"),
                new TextDiffEntry(TextDiffOperation.Equal, " "),
                new TextDiffEntry(TextDiffOperation.Equal, "y"),
                new TextDiffEntry(TextDiffOperation.Equal, "o"),
                new TextDiffEntry(TextDiffOperation.Equal, "u"),
            ],
            result.Entries);
    }

    [Fact]
    public void GraphemeChunker_EmptyText_HasNoChunk()
    {
        Assert.Empty(TextChunker.Graphemes.Chunk(""));
    }

    [Fact]
    public void GraphemeChunker_LoneSurrogate_IsOneChunk()
    {
        var text = "a" + (char)0xD800 + "b";

        Assert.Equal(["a", ((char)0xD800).ToString(), "b"], TextChunker.Graphemes.Chunk(text));
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void DocumentationExample_CompareOptions()
    {
        #region TextDiff_CompareOptions
        var options = new TextDiffOptions { CompareOptions = CompareOptions.IgnoreNonSpace };

        // The accents are ignored
        Assert.False(TextDiff.ComputeDiff("Caf\u00E9 cr\u00E8me\n", "Cafe creme\n", options).HasDifferences);
        #endregion
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void DocumentationExample_Culture()
    {
        #region TextDiff_Culture
        var options = new TextDiffOptions { Culture = CultureInfo.GetCultureInfo("tr-TR"), IgnoreCase = true };

        // In Turkish, the lowercase of "I" is the dotless "\u0131"
        Assert.False(TextDiff.ComputeDiff("TITLE\n", "t\u0131tle\n", options).HasDifferences);

        // The ordinal comparison of IgnoreCase alone does not know it
        Assert.True(TextDiff.ComputeDiff("TITLE\n", "t\u0131tle\n", new TextDiffOptions { IgnoreCase = true }).HasDifferences);
        #endregion
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void ComputeDiff_Culture_CanonicallyEquivalentChunksAreEqual()
    {
        var options = new TextDiffOptions { Culture = CultureInfo.InvariantCulture };

        Assert.False(TextDiff.ComputeDiff("caf\u00E9\n", "cafe\u0301\n", options).HasDifferences);
        Assert.True(TextDiff.ComputeDiff("caf\u00E9\n", "cafe\u0301\n").HasDifferences);
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void ComputeDiff_CompareOptions_CombinesWithTheOtherOptions()
    {
        var options = new TextDiffOptions { CompareOptions = CompareOptions.IgnoreNonSpace, IgnoreCase = true, IgnoreWhitespace = true };

        var result = TextDiff.ComputeDiff("  Caf\u00E9\nsame\n", "CAFE  \nsame\n", options);

        Assert.False(result.HasDifferences);
        Assert.Equal("  Caf\u00E9\nsame\n", ReconstructOldText(result));
        Assert.Equal("CAFE  \nsame\n", ReconstructNewText(result));
    }

    [Fact]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void ComputeHierarchyDiff_CompareOptions_PropagatesToNestedLevels()
    {
        var options = new TextDiffOptions { CompareOptions = CompareOptions.IgnoreNonSpace };

        var result = TextDiff.ComputeHierarchyDiff("na\u00EFve idea\n", "naive plan\n", [TextChunker.Lines, TextChunker.Words], options);

        var line = result.Entries[0];
        Assert.Equal(TextDiffHierarchyOperation.Replace, line.Operation);
        Assert.Equal(TextDiffHierarchyOperation.Equal, line.Children[0].Operation);
    }

    [Theory]
    [InlineData(CompareOptions.Ordinal)]
    [InlineData(CompareOptions.OrdinalIgnoreCase)]
    [InlineData(CompareOptions.StringSort)]
    [InlineData(CompareOptions.IgnoreCase | CompareOptions.StringSort)]
    public void ComputeDiff_UnsupportedCompareOptions_Throws(CompareOptions compareOptions)
    {
        var options = new TextDiffOptions { CompareOptions = compareOptions };

        Assert.Throws<ArgumentOutOfRangeException>("options", () => TextDiff.ComputeDiff("a", "b", options));
    }

    [Fact]
    public void ComputeDiff_InvariantCultureIgnoreCase_MatchesTheCasing()
    {
        // Casing is the same with and without ICU
        var options = new TextDiffOptions { Culture = CultureInfo.InvariantCulture, IgnoreCase = true };

        Assert.False(TextDiff.ComputeDiff("Hello\n", "HELLO\n", options).HasDifferences);
    }

    [Fact]
    public void DocumentationExample_Merge()
    {
        #region TextMerge_Merge
        var baseText = "red\ngreen\nblue\n";
        var oursText = "red\nGREEN\nblue\n";            // Changes a line
        var theirsText = "red\ngreen\nblue\nyellow\n";   // Adds a line

        var result = TextMerge.Merge(baseText, oursText, theirsText);

        Assert.False(result.HasConflicts);
        Assert.Equal("red\nGREEN\nblue\nyellow\n", result.Text);
        #endregion

        Assert.Equal(
            [TextMergeChunkKind.Unchanged, TextMergeChunkKind.ChangedInOurs, TextMergeChunkKind.Unchanged, TextMergeChunkKind.ChangedInTheirs, TextMergeChunkKind.Unchanged],
            result.Chunks.Select(chunk => chunk.Kind));
    }

    [Fact]
    public void DocumentationExample_MergeConflict()
    {
        #region TextMerge_Conflict
        var baseText = "title: Draft\nbody\n";
        var oursText = "title: Final\nbody\n";
        var theirsText = "title: Review\nbody\n";

        var result = TextMerge.Merge(baseText, oursText, theirsText, new TextMergeOptions
        {
            ConflictStyle = TextMergeConflictStyle.Diff3,
            OursLabel = "main",
            TheirsLabel = "feature",
        });

        Assert.True(result.HasConflicts);
        Assert.Equal(
            "<<<<<<< main\n" +
            "title: Final\n" +
            "||||||| base\n" +
            "title: Draft\n" +
            "=======\n" +
            "title: Review\n" +
            ">>>>>>> feature\n" +
            "body\n",
            result.Text);

        // Each region gives the text of the three versions, to resolve the conflict in code
        var conflict = result.Chunks.Single(chunk => chunk.Kind is TextMergeChunkKind.Conflict);
        Assert.Equal("title: Draft\n", conflict.BaseText);
        Assert.Equal("title: Final\n", conflict.OursText);
        Assert.Equal("title: Review\n", conflict.TheirsText);
        Assert.Null(conflict.Text);
        #endregion
    }

    [Fact]
    public void TextMerge_SameChangeOnBothSides_IsNotAConflict()
    {
        var result = TextMerge.Merge("a\nb\nc\n", "a\nB\nc\n", "a\nB\nc\nd\n");

        Assert.False(result.HasConflicts);
        Assert.Equal("a\nB\nc\nd\n", result.Text);
        Assert.Contains(TextMergeChunkKind.ChangedInBoth, result.Chunks.Select(chunk => chunk.Kind).ToList());
    }

    [Fact]
    public void TextMerge_InsertionsAtTheSamePlace_Conflict()
    {
        var result = TextMerge.Merge("a\nb\n", "a\nx\nb\n", "a\ny\nb\n");

        Assert.True(result.HasConflicts);
        Assert.Equal("a\n<<<<<<< ours\nx\n=======\ny\n>>>>>>> theirs\nb\n", result.Text);
    }

    [Fact]
    public void TextMerge_DeletedOnOneSideChangedOnTheOther_Conflict()
    {
        var result = TextMerge.Merge("a\nb\nc\n", "a\nc\n", "a\nB\nc\n");

        Assert.True(result.HasConflicts);
        Assert.Equal("a\n<<<<<<< ours\n=======\nB\n>>>>>>> theirs\nc\n", result.Text);
    }

    [Fact]
    public void TextMerge_NoFinalLineFeed_MarkersStartALine()
    {
        var result = TextMerge.Merge("a", "b", "c", new TextMergeOptions { OursLabel = "", TheirsLabel = "" });

        Assert.Equal("<<<<<<<\nb\n=======\nc\n>>>>>>>\n", result.Text);
    }

    [Fact]
    public void TextMerge_WordChunker()
    {
        var options = new TextMergeOptions { DiffOptions = new TextDiffOptions { Chunker = TextChunker.Words } };

        var result = TextMerge.Merge("a b c", "A b c", "a b C", options);

        Assert.False(result.HasConflicts);
        Assert.Equal("A b C", result.Text);
    }

    [Fact]
    public void TextMerge_IgnoreCase_TakesOursForUnchangedRegions()
    {
        var options = new TextMergeOptions { DiffOptions = new TextDiffOptions { IgnoreCase = true } };

        var result = TextMerge.Merge("A\nb\n", "a\nb\n", "A\nb\nc\n", options);

        Assert.False(result.HasConflicts);
        Assert.Equal("a\nb\nc\n", result.Text);
    }

    [Fact]
    public void TextMerge_IgnoreEndOfLine_KeepsTheFormFeed()
    {
        var options = new TextMergeOptions { DiffOptions = new TextDiffOptions { IgnoreEndOfLine = true } };

        var result = TextMerge.Merge("a\fb\nc\n", "a\fb\r\nd\r\n", "a\fb\nc\n", options);

        Assert.Equal("a\fb\nd\n", result.Text);
    }

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a\r")]
    [InlineData("\u0085")]
    [InlineData("a\u2028b")]
    [InlineData("a\u2029b")]
    public void TextMerge_LabelWithLineTerminator_Throws(string label)
    {
        Assert.Throws<ArgumentException>("options", () => TextMerge.Merge("a", "b", "c", new TextMergeOptions { OursLabel = label }));
        Assert.Throws<ArgumentException>("options", () => TextMerge.Merge("a", "b", "c", new TextMergeOptions { BaseLabel = label }));
        Assert.Throws<ArgumentException>("options", () => TextMerge.Merge("a", "b", "c", new TextMergeOptions { TheirsLabel = label }));
    }

    [Fact]
    public void TextMerge_InvalidConflictStyle_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>("options", () => TextMerge.Merge("a", "b", "c", new TextMergeOptions { ConflictStyle = (TextMergeConflictStyle)42 }));
    }

    [Theory]
    [MemberData(nameof(AllAlgorithms))]
    public void TextMerge_AllAlgorithms_RandomizedInputs(TextDiffAlgorithm algorithm)
    {
        var random = new Random(7);
        var options = new TextMergeOptions { DiffOptions = new TextDiffOptions { Algorithm = algorithm } };
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var baseText = string.Join('\n', CreateRandomLines(random, alphabet: 6));
            var oursText = string.Join('\n', CreateRandomLines(random, alphabet: 6));
            var theirsText = string.Join('\n', CreateRandomLines(random, alphabet: 6));

            var result = TextMerge.Merge(baseText, oursText, theirsText, options);
            Assert.Equal(baseText, string.Concat(result.Chunks.Select(chunk => chunk.BaseText)));
            Assert.Equal(oursText, string.Concat(result.Chunks.Select(chunk => chunk.OursText)));
            Assert.Equal(theirsText, string.Concat(result.Chunks.Select(chunk => chunk.TheirsText)));
            Assert.Equal(result.Chunks.Any(chunk => chunk.Kind is TextMergeChunkKind.Conflict), result.HasConflicts);

            Assert.Equal(oursText, TextMerge.Merge(baseText, oursText, baseText, options).Text);
            Assert.Equal(theirsText, TextMerge.Merge(baseText, baseText, theirsText, options).Text);
            Assert.Equal(oursText, TextMerge.Merge(baseText, oursText, oursText, options).Text);
        }
    }

    private static string ReconstructOldText(TextDiffResult result)
    {
        var sb = new StringBuilder();
        foreach (var entry in result.Entries)
        {
            if (entry.Operation is TextDiffOperation.Equal or TextDiffOperation.Delete)
            {
                sb.Append(entry.OldText);
            }
        }

        return sb.ToString();
    }

    private static string ReconstructNewText(TextDiffResult result)
    {
        var sb = new StringBuilder();
        foreach (var entry in result.Entries)
        {
            if (entry.Operation is TextDiffOperation.Equal or TextDiffOperation.Insert)
            {
                sb.Append(entry.NewText);
            }
        }

        return sb.ToString();
    }

    private static string ReconstructHierarchyOldText(TextDiffHierarchyResult result)
    {
        var sb = new StringBuilder();
        foreach (var entry in result.Entries)
        {
            if (entry.Operation is TextDiffHierarchyOperation.Equal or TextDiffHierarchyOperation.Delete or TextDiffHierarchyOperation.Replace)
            {
                sb.Append(entry.OldText);
            }
        }

        return sb.ToString();
    }

    private static string ReconstructHierarchyNewText(TextDiffHierarchyResult result)
    {
        var sb = new StringBuilder();
        foreach (var entry in result.Entries)
        {
            if (entry.Operation is TextDiffHierarchyOperation.Equal or TextDiffHierarchyOperation.Insert or TextDiffHierarchyOperation.Replace)
            {
                sb.Append(entry.NewText);
            }
        }

        return sb.ToString();
    }

    private static string JoinLines(params string[] lines) => string.Join('\n', lines);

    private static int CountEdits(TextDiffResult result) => result.Entries.Count(entry => entry.Operation is not TextDiffOperation.Equal);

    private static string[] CreateNestedAnchorLines(int depth, string side)
    {
        // L0...Ln, then for k from n down to 1: xk, x(k+1) (except when k = n), Mk, and last A0, x1, M0. The L and M lines
        // differ between the sides. A0 is the only line that is unique on both sides, and the region before it leaves
        // x1 as the only one, then x2, and so on.
        var lines = new List<string>((4 * depth) + 3);
        for (var k = 0; k <= depth; k++)
        {
            lines.Add(side + "L" + k.ToString(CultureInfo.InvariantCulture));
        }

        for (var k = depth; k >= 1; k--)
        {
            lines.Add("x" + k.ToString(CultureInfo.InvariantCulture));
            if (k < depth)
            {
                lines.Add("x" + (k + 1).ToString(CultureInfo.InvariantCulture));
            }

            lines.Add(side + "M" + k.ToString(CultureInfo.InvariantCulture));
        }

        lines.Add("A0");
        lines.Add("x1");
        lines.Add(side + "M0");
        return [.. lines];
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    private static string CreateLargeUnrelatedText(int seed)
    {
        // Few distinct characters: no chunk is unique and every chunk is frequent, so Patience and Histogram fall back
        // to Myers, and Hunt-Szymanski has billions of matching pairs.
        var random = new Random(seed);
        var chars = new char[100_000];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = (char)('a' + random.Next(4));
        }

        return new string(chars);
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    private static string[] CreateRandomLines(Random random, int alphabet)
    {
        var lines = new string[random.Next(0, 40)];
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = "line" + random.Next(alphabet).ToString(CultureInfo.InvariantCulture);
        }

        return lines;
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    private static string CreateNoisyText(Random random)
    {
        var builder = new StringBuilder();
        var lineCount = random.Next(0, 8);
        for (var line = 0; line < lineCount; line++)
        {
            var wordCount = random.Next(0, 4);
            for (var word = 0; word < wordCount; word++)
            {
                var token = "tok" + random.Next(3).ToString(CultureInfo.InvariantCulture);
                builder.Append(random.Next(2) is 0 ? token.ToUpperInvariant() : token);
                builder.Append(' ', random.Next(1, 4));
            }

            builder.Append(random.Next(2) is 0 ? "\r\n" : "\n");
        }

        return builder.ToString();
    }

    private sealed record DiffCorpusCase(string Name, string OldText, string NewText, bool HasDifferences);
    private sealed record AlgorithmCase(string Name, TextDiffAlgorithm Algorithm, string OldText, string NewText, TextDiffEntry[] ExpectedEntries);
}
