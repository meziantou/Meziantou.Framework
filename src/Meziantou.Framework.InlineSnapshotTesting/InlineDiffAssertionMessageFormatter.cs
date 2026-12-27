using System.Globalization;

namespace Meziantou.Framework.InlineSnapshotTesting;

internal sealed class InlineDiffAssertionMessageFormatter : AssertionMessageFormatter
{
    /// <summary>The number of lines of the longest diff that is always shown in full.</summary>
    internal const int MaxFullDiffLineCount = 30;

    /// <summary>The number of unchanged lines shown before and after each change when the diff is collapsed.</summary>
    internal const int ContextLineCount = 3;

    /// <summary>The number of lines from which a run of unchanged lines is hidden: an <c>@@</c> line replaces it.</summary>
    internal const int MinHiddenLineCount = 5;

    private const char UnchangedPrefix = ' ';
    private const char DeletedPrefix = '-';
    private const char InsertedPrefix = '+';

    private InlineDiffAssertionMessageFormatter()
    {
    }

    public static AssertionMessageFormatter Instance { get; } = new InlineDiffAssertionMessageFormatter();

    public override string FormatMessage(string? expected, string? actual)
    {
        var sb = new StringBuilder();
        sb.AppendLine("- Snapshot");
        sb.AppendLine("+ Received");
        sb.AppendLine();
        sb.AppendLine();

        if (expected is null || actual is null)
        {
            // A null value has no line, so it does not appear in the diff. Otherwise, a missing snapshot and an empty
            // snapshot would show the same "- " line. The note says which side is null, in words that cannot be
            // mistaken for the content of a snapshot.
            AppendNullDiff(sb, expected, actual);
            return sb.ToString();
        }

        var result = TextDiff.ComputeDiff(expected, actual);
        var entries = result.Entries;
        HashSet<string>? deletedLines = null;
        HashSet<string>? insertedLines = null;
        var prefixes = new char[entries.Count];
        for (var i = 0; i < prefixes.Length; i++)
        {
            prefixes[i] = entries[i].Operation switch
            {
                TextDiffOperation.Equal => UnchangedPrefix,
                TextDiffOperation.Delete => DeletedPrefix,
                TextDiffOperation.Insert => InsertedPrefix,
                _ => throw new InvalidOperationException($"Unexpected operation: {entries[i].Operation}"),
            };
        }

        var hiddenLines = GetHiddenLines(prefixes);
        var oldLineNumber = 1;
        var newLineNumber = 1;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (hiddenLines is not null)
            {
                if (hiddenLines[i])
                {
                    // Only unchanged lines are hidden, so they are in both texts
                    oldLineNumber++;
                    newLineNumber++;
                    continue;
                }

                if (i is 0 || hiddenLines[i - 1])
                {
                    AppendSectionHeader(sb, prefixes, hiddenLines, i, oldLineNumber, newLineNumber);
                }

                oldLineNumber += prefixes[i] is InsertedPrefix ? 0 : 1;
                newLineNumber += prefixes[i] is DeletedPrefix ? 0 : 1;
            }

            // Trim the trailing newline included by TextChunker.Lines
            var text = entry.Text.TrimEnd('\r', '\n');
            switch (entry.Operation)
            {
                case TextDiffOperation.Delete:
                    (deletedLines ??= new(StringComparer.Ordinal)).Add(text);
                    break;

                case TextDiffOperation.Insert:
                    (insertedLines ??= new(StringComparer.Ordinal)).Add(text);
                    break;
            }

            sb.Append(prefixes[i]).Append(' ').AppendLine(text);
        }

        sb.Length -= Environment.NewLine.Length;
        if (hiddenLines is not null)
        {
            sb.AppendLine();
            sb.AppendLine();
            sb.Append("Note: some unchanged lines are hidden. Each @@ line gives the first line and the number of lines of the section below it, in the snapshot (-) and in the received value (+).");
        }

        if (HasLinesDifferingOnlyByTrailingWhitespace(deletedLines, insertedLines))
        {
            sb.AppendLine();
            sb.AppendLine();
            sb.Append("Note: some lines differ only by trailing whitespace, which is not visible above.");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Finds the unchanged lines to hide, or returns <see langword="null"/> to show the full diff. A change is never hidden:
    /// the message may be the only place where the received value is available, whereas the unchanged lines are in the
    /// source code of the test.
    /// </summary>
    private static bool[]? GetHiddenLines(ReadOnlySpan<char> prefixes)
    {
        if (prefixes.Length <= MaxFullDiffLineCount || !prefixes.ContainsAnyExcept(UnchangedPrefix))
            return null;

        bool[]? result = null;
        var index = 0;
        while (index < prefixes.Length)
        {
            if (prefixes[index] is not UnchangedPrefix)
            {
                index++;
                continue;
            }

            var start = index;
            while (index < prefixes.Length && prefixes[index] is UnchangedPrefix)
            {
                index++;
            }

            // There is no change to give context to before the first line and after the last one
            var hiddenStart = start is 0 ? 0 : start + ContextLineCount;
            var hiddenEnd = index == prefixes.Length ? index : index - ContextLineCount;
            if (hiddenEnd - hiddenStart >= MinHiddenLineCount)
            {
                result ??= new bool[prefixes.Length];
                result.AsSpan(hiddenStart, hiddenEnd - hiddenStart).Fill(true);
            }
        }

        return result;
    }

    private static void AppendSectionHeader(StringBuilder sb, ReadOnlySpan<char> prefixes, bool[] hiddenLines, int index, int oldLineNumber, int newLineNumber)
    {
        var oldLineCount = 0;
        var newLineCount = 0;
        for (var i = index; i < prefixes.Length && !hiddenLines[i]; i++)
        {
            oldLineCount += prefixes[i] is InsertedPrefix ? 0 : 1;
            newLineCount += prefixes[i] is DeletedPrefix ? 0 : 1;
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"@@ -{oldLineNumber},{oldLineCount} +{newLineNumber},{newLineCount} @@");
    }

    private static void AppendNullDiff(StringBuilder sb, string? expected, string? actual)
    {
        var (value, prefix) = expected is null ? (actual, "+ ") : (expected, "- ");
        if (value is not null)
        {
            foreach (var line in value.ReplaceLineEndings("\n").Split('\n'))
            {
                sb.Append(prefix).AppendLine(line);
            }

            sb.AppendLine();
        }

        var note = (expected, actual) switch
        {
            (null, null) => "Note: the snapshot and the received value are both null.",
            (null, "") => "Note: there is no snapshot (null). The received value is an empty string.",
            (null, _) => "Note: there is no snapshot (null).",
            ("", _) => "Note: the received value is null. The snapshot is an empty string.",
            _ => "Note: the received value is null.",
        };

        sb.Append(note);
    }

    private static bool HasLinesDifferingOnlyByTrailingWhitespace(HashSet<string>? deletedLines, HashSet<string>? insertedLines)
    {
        if (deletedLines is null || insertedLines is null)
            return false;

        var trimmedDeletedLines = deletedLines.Select(line => line.TrimEnd()).ToHashSet(StringComparer.Ordinal);
        foreach (var line in insertedLines)
        {
            if (!deletedLines.Contains(line) && trimmedDeletedLines.Contains(line.TrimEnd()))
                return true;
        }

        return false;
    }
}
