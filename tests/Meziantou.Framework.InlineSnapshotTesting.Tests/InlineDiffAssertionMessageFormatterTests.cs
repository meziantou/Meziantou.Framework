using System.Globalization;

namespace Meziantou.Framework.InlineSnapshotTesting.Tests;

public sealed class InlineDiffAssertionMessageFormatterTests
{
    private static void Test(string? left, string? right, string expected)
    {
        var message = InlineDiffAssertionMessageFormatter.Instance.FormatMessage(left, right);
        message = message.ReplaceLineEndings("\n");
        const string ExpectedStartString = "- Snapshot\n+ Received\n\n\n";
        Assert.StartsWith(ExpectedStartString, message);
        Assert.Equal(expected, message[ExpectedStartString.Length..]);
    }

    [Fact]
    public void SameValue()
    {
        Test("text", "text", "  text");
    }

    [Fact]
    public void SameValue_MultiLines()
    {
        Test("line1\nline2", "line1\nline2", "  line1\n  line2");
    }

    [Fact]
    public void SingleLine()
    {
        Test("old", "new", "- old\n+ new");
    }

    [Fact]
    public void Multilines()
    {
        Test("line1\nline2\nline3", "line1\nline2\nline3_new", "  line1\n  line2\n- line3\n+ line3_new");
    }

    [Fact]
    public void Multilines2()
    {
        Test("line1\nline2\nline3\nline4", "line1\nline2\nline3_new\nline4", "  line1\n  line2\n- line3\n+ line3_new\n  line4");
    }

    [Fact]
    public void Multilines3()
    {
        Test("", "line1\nline2", "- \n+ line1\n+ line2");
    }

    [Fact]
    public void Multilines4()
    {
        Test("line1\nline2", "", "- line1\n- line2\n+ ");
    }

    [Fact]
    public void TrailingWhitespace()
    {
        Test("line1\nline2 ", "line1\nline2", "  line1\n- line2 \n+ line2\n\nNote: some lines differ only by trailing whitespace, which is not visible above.");
    }

    [Fact]
    public void EmptyAndEmpty()
    {
        Test("", "", "  ");
    }

    [Fact]
    public void NullSnapshot_EmptyReceived()
    {
        Test(null, "", "+ \n\nNote: there is no snapshot (null). The received value is an empty string.");
    }

    [Fact]
    public void NullSnapshot_EmptyReceived_DiffersFromEmptySnapshot()
    {
        Assert.NotEqual(
            InlineDiffAssertionMessageFormatter.Instance.FormatMessage("", ""),
            InlineDiffAssertionMessageFormatter.Instance.FormatMessage(null, ""));
    }

    [Fact]
    public void NullSnapshot_NonEmptyReceived()
    {
        Test(null, "line1\nline2", "+ line1\n+ line2\n\nNote: there is no snapshot (null).");
    }

    [Fact]
    public void NullReceived_EmptySnapshot()
    {
        Test("", null, "- \n\nNote: the received value is null. The snapshot is an empty string.");
    }

    [Fact]
    public void NullReceived_NonEmptySnapshot()
    {
        Test("line1", null, "- line1\n\nNote: the received value is null.");
    }

    [Fact]
    public void NullSnapshot_NullReceived()
    {
        Test(null, null, "Note: the snapshot and the received value are both null.");
    }

    private const string HiddenLinesNote = "\n\nNote: some unchanged lines are hidden. Each @@ line gives the first line and the number of lines of the section below it, in the snapshot (-) and in the received value (+).";

    private static string[] CreateLines(int count) => [.. Enumerable.Range(1, count).Select(i => "line" + i.ToString(CultureInfo.InvariantCulture))];

    private static void TestLines(string[] left, string[] right, string expected) => Test(string.Join('\n', left), string.Join('\n', right), expected);

    [Fact]
    public void LongText_HidesTheUnchangedLines()
    {
        var left = CreateLines(100);
        var right = CreateLines(100);
        right[49] = "new50";
        right[90] = "new91\ninserted";

        TestLines(left, right, """
            @@ -47,7 +47,7 @@
              line47
              line48
              line49
            - line50
            + new50
              line51
              line52
              line53
            @@ -88,7 +88,8 @@
              line88
              line89
              line90
            - line91
            + new91
            + inserted
              line92
              line93
              line94
            """.ReplaceLineEndings("\n") + HiddenLinesNote);
    }

    [Fact]
    public void LongText_ChangesOnTheFirstAndLastLines()
    {
        var left = CreateLines(40);
        string[] right = ["first", .. left[1..^1], "last"];

        TestLines(left, right, """
            @@ -1,4 +1,4 @@
            - line1
            + first
              line2
              line3
              line4
            @@ -37,4 +37,4 @@
              line37
              line38
              line39
            - line40
            + last
            """.ReplaceLineEndings("\n") + HiddenLinesNote);
    }

    [Theory]
    [InlineData(29, false)] // 30 lines with the deleted and the inserted ones
    [InlineData(30, true)]
    public void HidesTheUnchangedLines_OnlyWhenTheDiffIsLong(int lineCount, bool expected)
    {
        var left = CreateLines(lineCount);
        string[] right = ["new", .. left[1..]];

        var message = InlineDiffAssertionMessageFormatter.Instance.FormatMessage(string.Join('\n', left), string.Join('\n', right));

        Assert.Equal(expected, message.Contains("@@", StringComparison.Ordinal));
        Assert.Equal(!expected, message.Contains("line20", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(10, false)] // 3 lines of context after the first change, 3 before the second one, and 4 other lines
    [InlineData(11, true)]
    public void LongText_KeepsTheShortRunsOfUnchangedLines(int unchangedLineCount, bool expected)
    {
        var unchanged = CreateLines(unchangedLineCount);
        var added = Enumerable.Range(0, 30).Select(i => "added" + i.ToString(CultureInfo.InvariantCulture));

        var message = InlineDiffAssertionMessageFormatter.Instance.FormatMessage(string.Join('\n', ["old", .. unchanged, "end"]), string.Join('\n', ["new", .. unchanged, .. added, "end"]));

        Assert.Equal(expected, message.Contains("@@", StringComparison.Ordinal));
        Assert.Equal(!expected, message.Contains("  line5", StringComparison.Ordinal));
    }

    [Fact]
    public void LongText_ShowsEveryChangedLine()
    {
        string[] left = [.. CreateLines(500).Select(line => "old " + line)];
        string[] right = [.. CreateLines(500).Select(line => "new " + line)];

        TestLines(left, right, string.Join('\n', [.. left.Select(line => "- " + line), .. right.Select(line => "+ " + line)]));
    }

    [Fact]
    public void LongText_WithoutChange_IsShownInFull()
    {
        var lines = CreateLines(100);

        TestLines(lines, lines, string.Join('\n', lines.Select(line => "  " + line)));
    }

    [Fact]
    public void LongText_TrailingWhitespace()
    {
        var left = CreateLines(40);
        string[] right = [.. left[..^1], "line40 "];

        TestLines(left, right, "@@ -37,4 +37,4 @@\n  line37\n  line38\n  line39\n- line40\n+ line40 " + HiddenLinesNote + "\n\nNote: some lines differ only by trailing whitespace, which is not visible above.");
    }

    [Fact]
    public void TrailingWhitespace_OtherChanges_NoNote()
    {
        Test("line1 ", "line2", "- line1 \n+ line2");
    }
}
