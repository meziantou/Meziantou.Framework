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
        var diff = UnifiedDiff.Create(oldText, newText, new UnifiedDiffOptions { Timeout = Timeout });
        if (diff.Hunks.Count is 0)
        {
            // Invalid bytes are all decoded as the same replacement character
            AppendNote(sb, indentation, "the files only differ by bytes that are not valid UTF-8.");
            return;
        }

        var result = UnifiedDiffFormatter.Format(diff, new UnifiedDiffFormatOptions
        {
            Indentation = indentation,
            IncludeFileNames = false,
            MaxLines = Math.Min(remainingLines, MaxLinesPerFile),
            MaxLineLength = MaxLineLength,
            EscapeControlCharacters = true,
        });
        sb.Append(result.Text);
        remainingLines -= result.LineCount;

        // When only lines of context do not fit, they are dropped without a note: every change is visible
        if (result.HiddenChangeCount > 0)
        {
            AppendNote(sb, indentation, string.Create(CultureInfo.InvariantCulture, $"the diff is truncated. Changed lines that are not shown: {result.HiddenChangeCount}."));
        }

        if (result.HasTrailingWhitespaceOnlyChanges)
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

        // Not ReplaceLineEndings: it also replaces the form feed, U+0085, U+2028 and U+2029, which are differences for
        // TextSnapshotComparer
        return Encoding.UTF8.GetString(data).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    private static void AppendNote(StringBuilder sb, string indentation, string note)
    {
        sb.Append(indentation).Append(NotePrefix).AppendLine(note);
    }
}
