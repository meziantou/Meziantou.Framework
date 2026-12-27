using System.Globalization;

namespace Meziantou.Framework.SnapshotTesting;

/// <summary>
/// Writes a short unified diff of two text snapshots in the failure message. As <see cref="TextSnapshotComparer"/>, it
/// ignores the line endings and a leading byte order mark. The output is limited, so that a large snapshot neither floods
/// the test log nor slows the failure down.
/// </summary>
internal static class TextSnapshotDiffFormatter
{
    /// <summary>The number of lines of the diff of a file, without the notes.</summary>
    internal const int MaxLinesPerFile = 50;

    /// <summary>The number of lines of all the diffs of a message, without the notes.</summary>
    internal const int MaxLinesPerMessage = 200;

    /// <summary>The number of characters of a line, without its indentation, its prefix and its ellipses.</summary>
    internal const int MaxLineLength = 200;

    internal const string NotePrefix = "Note: ";

    // The number of characters kept before the first difference of a line that is too long
    private const int LineContextLength = 40;

    private const int MaxDataLength = 4 * 1024 * 1024;

    // Once the time is elapsed, the diff is still correct, but it is not minimal
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    /// <summary>Appends the diff of two snapshots that <see cref="TextSnapshotComparer"/> finds different.</summary>
    /// <param name="sb">The message.</param>
    /// <param name="indentation">The text written at the start of each line.</param>
    /// <param name="expected">The verified snapshot.</param>
    /// <param name="actual">The actual snapshot.</param>
    /// <param name="remainingLines">The number of lines that the message can still have. It is updated.</param>
    public static void Append(StringBuilder sb, string indentation, SnapshotData expected, SnapshotData actual, ref int remainingLines)
    {
        if (remainingLines <= 0)
        {
            AppendNote(sb, indentation, "the diff is not shown, as the message already has many differences.");
            return;
        }

        if (expected.Data.Length > MaxDataLength || actual.Data.Length > MaxDataLength)
        {
            AppendNote(sb, indentation, "the diff is not shown, as the snapshot is too large.");
            return;
        }

        var (oldText, newText) = GetTexts(expected, actual);
        var hunks = UnifiedDiff.Create(oldText, newText, new UnifiedDiffOptions { Timeout = Timeout }).Hunks;
        if (hunks.Count is 0)
        {
            // Invalid bytes are all decoded as the same replacement character
            AppendNote(sb, indentation, "the files only differ by bytes that are not valid UTF-8.");
            return;
        }

        var availableLines = Math.Min(remainingLines, MaxLinesPerFile);
        var lineCount = 0;
        var hiddenChangeCount = 0;
        var deletedLines = new HashSet<string>(StringComparer.Ordinal);
        var insertedLines = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hunk in hunks)
        {
            // The header is only written when a line can follow it. When only lines of context do not fit, they are dropped
            // without a note: every change is visible
            var isVisible = lineCount + 1 < availableLines;
            if (isVisible)
            {
                sb.Append(indentation).AppendLine(CultureInfo.InvariantCulture, $"@@ -{FormatRange(hunk.OldStart, hunk.OldLineCount)} +{FormatRange(hunk.NewStart, hunk.NewLineCount)} @@");
                lineCount++;
            }

            var visibleStarts = isVisible ? GetVisibleStarts(hunk.Lines) : [];
            for (var i = 0; i < hunk.Lines.Count; i++)
            {
                var line = hunk.Lines[i];
                if (!isVisible || lineCount >= availableLines)
                {
                    isVisible = false;
                    lineCount = availableLines;
                    if (line.Operation is not TextDiffOperation.Equal)
                    {
                        hiddenChangeCount++;
                    }

                    continue;
                }

                var hasLineFeed = line.Text.EndsWith("\n", StringComparison.Ordinal);
                var text = hasLineFeed ? line.Text[..^1] : line.Text;
                sb.Append(indentation).Append(line.Operation switch
                {
                    TextDiffOperation.Delete => '-',
                    TextDiffOperation.Insert => '+',
                    _ => ' ',
                });
                AppendText(sb, text, visibleStarts[i]);
                sb.AppendLine();
                lineCount++;
                if (!hasLineFeed)
                {
                    // Not counted: there is at most one, as the texts only keep this difference when one of them has it
                    sb.Append(indentation).AppendLine("\\ No newline at end of file");
                }

                if (line.Operation is TextDiffOperation.Delete)
                {
                    deletedLines.Add(text);
                }
                else if (line.Operation is TextDiffOperation.Insert)
                {
                    insertedLines.Add(text);
                }
            }
        }

        remainingLines -= lineCount;
        if (hiddenChangeCount > 0)
        {
            AppendNote(sb, indentation, string.Create(CultureInfo.InvariantCulture, $"the diff is truncated. Changed lines that are not shown: {hiddenChangeCount}."));
        }

        if (HasLinesDifferingOnlyByTrailingWhitespace(deletedLines, insertedLines))
        {
            AppendNote(sb, indentation, "some lines only differ by trailing whitespace, which is not visible above.");
        }
    }

    /// <summary>Decodes the snapshots, with <c>\n</c> as line ending and without byte order mark.</summary>
    internal static (string OldText, string NewText) GetTexts(SnapshotData expected, SnapshotData actual)
    {
        var oldText = GetText(expected);
        var newText = GetText(actual);

        // When none of the texts ends with a line feed, which is the usual case, the last lines must not differ from the
        // same lines in the middle of the other text, and there is nothing to report about the end of the file.
        // An empty text has no last line.
        var oldEndsWithLineFeed = oldText.EndsWith("\n", StringComparison.Ordinal);
        var newEndsWithLineFeed = newText.EndsWith("\n", StringComparison.Ordinal);
        if (!oldEndsWithLineFeed && !newEndsWithLineFeed)
        {
            oldText = oldText.Length is 0 ? "" : oldText + "\n";
            newText = newText.Length is 0 ? "" : newText + "\n";
        }

        return (oldText, newText);
    }

    private static string GetText(SnapshotData snapshot)
    {
        var data = snapshot.Data.AsSpan();
        if (data is [0xEF, 0xBB, 0xBF, ..])
        {
            data = data[3..];
        }

        return Encoding.UTF8.GetString(data).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    /// <summary>
    /// Gets the index of the first character to show of each line. It is not 0 when a line is too long, such as a minified
    /// file: the lines deleted and inserted at the same place are cut a little before their first difference.
    /// </summary>
    private static int[] GetVisibleStarts(IReadOnlyList<UnifiedDiffLine> lines)
    {
        var result = new int[lines.Count];
        var deleted = new List<int>();
        var inserted = new List<int>();
        for (var i = 0; i <= lines.Count; i++)
        {
            if (i < lines.Count && lines[i].Operation is not TextDiffOperation.Equal)
            {
                (lines[i].Operation is TextDiffOperation.Delete ? deleted : inserted).Add(i);
                continue;
            }

            for (var j = 0; j < Math.Min(deleted.Count, inserted.Count); j++)
            {
                var oldLine = lines[deleted[j]].Text;
                var newLine = lines[inserted[j]].Text;
                if (Math.Max(oldLine.Length, newLine.Length) > MaxLineLength)
                {
                    var start = Math.Max(0, oldLine.AsSpan().CommonPrefixLength(newLine) - LineContextLength);
                    result[deleted[j]] = start;
                    result[inserted[j]] = start;
                }
            }

            deleted.Clear();
            inserted.Clear();
        }

        return result;
    }

    private static void AppendText(StringBuilder sb, string text, int start)
    {
        // The start is in the common prefix of two lines, so both are moved the same way
        if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start]))
        {
            start--;
        }

        start = Math.Min(start, text.Length);
        var end = Math.Min(text.Length, start + MaxLineLength);
        if (end < text.Length && char.IsLowSurrogate(text[end]))
        {
            end--;
        }

        if (start > 0)
        {
            sb.Append('…');
        }

        foreach (var c in text.AsSpan(start, end - start))
        {
            // A control character is invisible, and a terminal may interpret it
            sb.Append(c switch
            {
                '\t' => c,
                < ' ' => (char)('\u2400' + c),
                '\u007F' => '\u2421',
                _ => c,
            });
        }

        if (end < text.Length)
        {
            sb.Append('…');
        }
    }

    private static bool HasLinesDifferingOnlyByTrailingWhitespace(HashSet<string> deletedLines, HashSet<string> insertedLines)
    {
        var trimmedDeletedLines = deletedLines.Select(static line => line.TrimEnd()).ToHashSet(StringComparer.Ordinal);
        return insertedLines.Any(line => !deletedLines.Contains(line) && trimmedDeletedLines.Contains(line.TrimEnd()));
    }

    // A count of 1 is omitted, as diff -u does
    private static string FormatRange(int start, int count)
    {
        return count is 1 ? start.ToString(CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"{start},{count}");
    }

    private static void AppendNote(StringBuilder sb, string indentation, string note)
    {
        sb.Append(indentation).Append(NotePrefix).AppendLine(note);
    }
}
