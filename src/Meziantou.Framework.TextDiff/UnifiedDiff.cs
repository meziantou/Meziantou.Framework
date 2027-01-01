using System.Globalization;
using System.Runtime.InteropServices;

namespace Meziantou.Framework;

/// <summary>Writes, reads and applies diffs in the unified format of <c>diff -u</c> and <c>git diff</c>.</summary>
public static class UnifiedDiff
{
    internal const string NoNewLineMarker = "\\ No newline at end of file";

    /// <summary>Compares <paramref name="oldText"/> and <paramref name="newText"/> line by line and returns the result as a unified diff.</summary>
    /// <param name="oldText">The original text.</param>
    /// <param name="newText">The modified text.</param>
    /// <param name="options">The file names, the number of lines of context and the algorithm.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The diff. Call <see cref="UnifiedDiffFile.ToString"/> to write it.</returns>
    /// <remarks>
    /// Lines are separated by <c>"\n"</c> only, as <c>diff</c> does: a <c>"\r"</c> before it is part of the line, so the
    /// diff applies to the old text exactly. The comparison is ordinal.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="oldText"/> or <paramref name="newText"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An option of <paramref name="options"/> is out of range.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static UnifiedDiffFile Create(string oldText, string newText, UnifiedDiffOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(oldText);
        ArgumentNullException.ThrowIfNull(newText);

        options ??= new UnifiedDiffOptions();
        ArgumentNullException.ThrowIfNull(options.OldFileName, nameof(options));
        ArgumentNullException.ThrowIfNull(options.NewFileName, nameof(options));
        if (options.ContextLines < 0)
            throw new ArgumentOutOfRangeException(nameof(options), options.ContextLines, $"'{nameof(UnifiedDiffOptions.ContextLines)}' must not be negative.");

        var diffOptions = TextDiff.ValidateAndGetOptions(new TextDiffOptions
        {
            Algorithm = options.Algorithm,
            Chunker = LineFeedChunker.Instance,
            Timeout = options.Timeout,
        });

        var result = TextDiff.ComputeDiff(oldText, newText, diffOptions, cancellationToken);

        var entries = CollectionsMarshal.AsSpan(result.MutableEntries);
        var hunks = new List<UnifiedDiffHunk>();
        var contextLines = options.ContextLines;
        var index = 0;

        // The 1-based numbers, in each text, of the line of entries[lineIndex]
        var lineIndex = 0;
        var oldLine = 1;
        var newLine = 1;
        while (true)
        {
            var firstChange = FindChange(entries, index);
            if (firstChange < 0)
                break;

            // Changes separated by at most 2 * contextLines unchanged lines share a hunk
            var lastChange = firstChange;
            while (true)
            {
                var nextChange = FindChange(entries, lastChange + 1);
                if (nextChange < 0 || nextChange - lastChange - 1 > 2L * contextLines)
                    break;

                lastChange = nextChange;
            }

            var start = (int)Math.Max(index, (long)firstChange - contextLines);
            var end = (int)Math.Min(entries.Length, (long)lastChange + contextLines + 1);
            for (; lineIndex < start; lineIndex++)
            {
                AdvanceLineNumbers(entries[lineIndex].Operation, ref oldLine, ref newLine);
            }

            var hunkLines = new UnifiedDiffLine[end - start];
            var oldCount = 0;
            var newCount = 0;
            for (var i = start; i < end; i++)
            {
                var entry = entries[i];
                var line = entry.Operation switch
                {
                    TextDiffOperation.Equal => new UnifiedDiffLine(TextDiffOperation.Equal, entry.OldText!),
                    TextDiffOperation.Delete => new UnifiedDiffLine(TextDiffOperation.Delete, entry.OldText!),
                    _ => new UnifiedDiffLine(TextDiffOperation.Insert, entry.NewText!),
                };
                hunkLines[i - start] = line;
                if (line.Operation is not TextDiffOperation.Insert)
                {
                    oldCount++;
                }

                if (line.Operation is not TextDiffOperation.Delete)
                {
                    newCount++;
                }
            }

            // An empty range gives the number of the line before it
            var oldStart = oldCount is 0 ? oldLine - 1 : oldLine;
            var newStart = newCount is 0 ? newLine - 1 : newLine;
            hunks.Add(new UnifiedDiffHunk(oldStart, oldCount, newStart, newCount, sectionHeading: null, hunkLines));
            index = end;
        }

        return new UnifiedDiffFile(options.OldFileName, options.NewFileName, hunks);
    }

    /// <summary>Reads the files of a unified diff, such as the output of <c>diff -u</c> or <c>git diff</c>.</summary>
    /// <param name="patch">The text of the diff.</param>
    /// <returns>The files of the diff, in order. A <c>---</c> line followed by a <c>+++</c> line starts a file.</returns>
    /// <remarks>
    /// The lines outside the files, such as the <c>diff --git</c> and <c>index</c> lines of git, are ignored. The text after
    /// a tab in a <c>---</c> or <c>+++</c> line, a timestamp, is not part of the name. A name between quotes, as git writes
    /// the names with special characters, is read without its quotes and its escapes, unless its bytes are not UTF-8: it is
    /// then kept as it is written. Binary patches and the renames and modes of git are not read.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="patch"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">A hunk is malformed: an invalid <c>@@</c> line, a line with an unknown prefix,
    /// fewer lines than its header gives, an old or a new line after the one marked <c>\ No newline at end of file</c> as
    /// the last one of its text, or an empty line before its header. The combined diffs of git, whose hunks
    /// start with <c>@@@</c>, are not supported.</exception>
    public static IReadOnlyList<UnifiedDiffFile> Parse(string patch)
    {
        ArgumentNullException.ThrowIfNull(patch);

        var lines = SplitLines(patch);
        var files = new List<UnifiedDiffFile>();
        var index = 0;
        while (index < lines.Length)
        {
            if (!lines[index].StartsWith("--- ", StringComparison.Ordinal) || index + 1 >= lines.Length || !lines[index + 1].StartsWith("+++ ", StringComparison.Ordinal))
            {
                index++;
                continue;
            }

            var oldFileName = ParseFileName(lines[index]);
            var newFileName = ParseFileName(lines[index + 1]);
            index += 2;

            var hunks = new List<UnifiedDiffHunk>();
            while (index < lines.Length && lines[index].StartsWith("@@", StringComparison.Ordinal))
            {
                hunks.Add(ParseHunk(lines, ref index));
                if (IsExtraHunkLine(lines, index))
                    throw new FormatException($"Line {index + 1}: the hunk has more lines than its header gives.");
            }

            // The empty lines end the file, so the hunk would be skipped with the lines outside the files
            var nextIndex = index;
            while (nextIndex < lines.Length && TrimLineEnd(lines[nextIndex].AsSpan()).IsEmpty)
            {
                nextIndex++;
            }

            if (nextIndex < lines.Length && lines[nextIndex].StartsWith("@@", StringComparison.Ordinal))
                throw new FormatException($"Line {nextIndex + 1}: a hunk follows an empty line that is not part of a hunk.");

            files.Add(new UnifiedDiffFile(oldFileName, newFileName, hunks));
        }

        return files;
    }

    /// <summary>Applies a unified diff that holds one file to <paramref name="text"/>.</summary>
    /// <param name="text">The text to patch.</param>
    /// <param name="patch">The text of the diff.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The patched text.</returns>
    /// <remarks>See <see cref="UnifiedDiffFile.Apply"/> for how the hunks are matched.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="patch"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="patch"/> does not hold exactly one file.</exception>
    /// <exception cref="FormatException"><paramref name="patch"/> is malformed.</exception>
    /// <exception cref="UnifiedDiffApplyException">A hunk does not match the text.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static string Apply(string text, string patch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(patch);

        var files = Parse(patch);
        if (files.Count is not 1)
            throw new ArgumentException($"The patch must hold exactly one file, but it holds {files.Count}.", nameof(patch));

        return files[0].Apply(text, cancellationToken);
    }

    // A line that reads as a line of the hunk just read, but that its header does not count. The header of the next file
    // ("--- " followed by "+++ ") and the "-- " signature separator of git format-patch are not.
    private static bool IsExtraHunkLine(string[] lines, int index)
    {
        if (index >= lines.Length)
            return false;

        var line = TrimLineEnd(lines[index].AsSpan());
        if (line.IsEmpty)
            return false;

        if (line[0] is ' ' or '+' or '\\')
            return true;

        if (line[0] is not '-')
            return false;

        if (line.StartsWith("--- ", StringComparison.Ordinal) && index + 1 < lines.Length && lines[index + 1].StartsWith("+++ ", StringComparison.Ordinal))
            return false;

        return !line.SequenceEqual("-- ");
    }

    internal static char GetPrefix(TextDiffOperation operation) => operation switch
    {
        TextDiffOperation.Delete => '-',
        TextDiffOperation.Insert => '+',
        _ => ' ',
    };

    /// <summary>Splits a text after each <c>'\n'</c>; an empty text has no line.</summary>
    internal static string[] SplitLines(ReadOnlySpan<char> text)
    {
        var lines = new string[CountLines(text)];
        for (var i = 0; i < lines.Length; i++)
        {
            var end = text.IndexOf('\n') + 1;
            if (end is 0)
            {
                end = text.Length;
            }

            lines[i] = text[..end].ToString();
            text = text[end..];
        }

        return lines;
    }

    /// <summary>Returns the number of lines of <paramref name="text"/>, each ending with a line feed except the last one.</summary>
    internal static int CountLines(ReadOnlySpan<char> text) => text.Count('\n') + (text is [] or [.., '\n'] ? 0 : 1);

    private static int FindChange(ReadOnlySpan<TextDiffEntry> entries, int start)
    {
        for (var i = start; i < entries.Length; i++)
        {
            if (entries[i].Operation is not TextDiffOperation.Equal)
                return i;
        }

        return -1;
    }

    private static void AdvanceLineNumbers(TextDiffOperation operation, ref int oldLine, ref int newLine)
    {
        switch (operation)
        {
            case TextDiffOperation.Equal:
                oldLine++;
                newLine++;
                break;

            case TextDiffOperation.Delete:
                oldLine++;
                break;

            default:
                newLine++;
                break;
        }
    }

    private static string ParseFileName(string line)
    {
        var name = TrimLineEnd(line.AsSpan(4));
        if (UnifiedDiffFileName.TryUnquote(name, out var unquotedName))
            return unquotedName;

        var tab = name.IndexOf('\t');
        if (tab >= 0)
        {
            name = name[..tab].TrimEnd('\r');
        }

        return name.ToString();
    }

    private static ReadOnlySpan<char> TrimLineEnd(ReadOnlySpan<char> line) => line.TrimEnd('\n').TrimEnd('\r');

    private static UnifiedDiffHunk ParseHunk(string[] lines, ref int index)
    {
        var headerLineNumber = index + 1;
        var header = TrimLineEnd(lines[index].AsSpan());
        index++;

        // @@ -oldStart[,oldCount] +newStart[,newCount] @@[ heading]
        var rest = header;
        if (!TrySkip(ref rest, "@@ ")
            || !TryParseRange(ref rest, '-', out var oldStart, out var oldCount)
            || !TrySkip(ref rest, " ")
            || !TryParseRange(ref rest, '+', out var newStart, out var newCount)
            || !TrySkip(ref rest, " @@"))
        {
            throw new FormatException($"Line {headerLineNumber}: invalid hunk header '{header}'.");
        }

        string? sectionHeading = null;
        if (!rest.IsEmpty && rest[0] == ' ')
        {
            rest = rest[1..];
        }

        if (!rest.IsEmpty)
        {
            sectionHeading = rest.ToString();
        }

        var hunkLines = new List<UnifiedDiffLine>();
        var oldRemaining = oldCount;
        var newRemaining = newCount;
        var oldTextEnded = false;
        var newTextEnded = false;
        while (oldRemaining > 0 || newRemaining > 0 || (index < lines.Length && lines[index] is ['\\', ..]))
        {
            if (index >= lines.Length)
                throw new FormatException($"Line {headerLineNumber}: the hunk ends before its {oldCount} old and {newCount} new lines.");

            var line = lines[index];
            var lineNumber = index + 1;
            index++;

            // A line feed is missing only at the end of the patch: the line still ends there
            var content = EndsWithLineFeed(line) ? line : line + "\n";
            var prefix = content[0];
            TextDiffOperation operation;
            switch (prefix)
            {
                case ' ':
                    operation = TextDiffOperation.Equal;
                    content = content[1..];
                    break;

                case '\n':
                case '\r' when content is "\r\n":
                    // Some tools strip the space of an empty line of context
                    operation = TextDiffOperation.Equal;
                    break;

                case '-':
                    operation = TextDiffOperation.Delete;
                    content = content[1..];
                    break;

                case '+':
                    operation = TextDiffOperation.Insert;
                    content = content[1..];
                    break;

                case '\\':
                    if (hunkLines.Count is 0 || !EndsWithLineFeed(hunkLines[^1].Text))
                        throw new FormatException($"Line {lineNumber}: '{NoNewLineMarker}' does not follow a line.");

                    var previous = hunkLines[^1];
                    hunkLines[^1] = new UnifiedDiffLine(previous.Operation, previous.Text[..^1]);
                    oldTextEnded |= previous.Operation is not TextDiffOperation.Insert;
                    newTextEnded |= previous.Operation is not TextDiffOperation.Delete;
                    continue;

                default:
                    throw new FormatException($"Line {lineNumber}: the line of a hunk must start with ' ', '-', '+' or '\\'.");
            }

            if (operation is not TextDiffOperation.Insert)
            {
                if (oldRemaining is 0)
                    throw new FormatException($"Line {lineNumber}: the hunk has more old lines than its header gives ({oldCount}).");

                if (oldTextEnded)
                    throw new FormatException($"Line {lineNumber}: an old line follows the last line of the old text ('{NoNewLineMarker}').");

                oldRemaining--;
            }

            if (operation is not TextDiffOperation.Delete)
            {
                if (newRemaining is 0)
                    throw new FormatException($"Line {lineNumber}: the hunk has more new lines than its header gives ({newCount}).");

                // The two lines would be joined in the new text
                if (newTextEnded)
                    throw new FormatException($"Line {lineNumber}: a new line follows the last line of the new text ('{NoNewLineMarker}').");

                newRemaining--;
            }

            hunkLines.Add(new UnifiedDiffLine(operation, content));
        }

        return new UnifiedDiffHunk(oldStart, oldCount, newStart, newCount, sectionHeading, hunkLines);
    }

    internal static bool EndsWithLineFeed(string value) => value is [.., '\n'];

    private static bool TrySkip(ref ReadOnlySpan<char> value, string expected)
    {
        if (!value.StartsWith(expected, StringComparison.Ordinal))
            return false;

        value = value[expected.Length..];
        return true;
    }

    private static bool TryParseRange(ref ReadOnlySpan<char> value, char sign, out int start, out int count)
    {
        start = 0;
        count = 1;
        if (value.IsEmpty || value[0] != sign)
            return false;

        value = value[1..];
        if (!TryParseNumber(ref value, out start))
            return false;

        if (!value.IsEmpty && value[0] == ',')
        {
            value = value[1..];
            if (!TryParseNumber(ref value, out count))
                return false;
        }

        return true;
    }

    private static bool TryParseNumber(ref ReadOnlySpan<char> value, out int number)
    {
        var length = value.IndexOfAnyExceptInRange('0', '9');
        if (length < 0)
        {
            length = value.Length;
        }

        if (length is 0 || !int.TryParse(value[..length], NumberStyles.None, CultureInfo.InvariantCulture, out number))
        {
            number = 0;
            return false;
        }

        value = value[length..];
        return true;
    }

    /// <summary>Splits a text after each <c>'\n'</c>, the line separator of the unified format.</summary>
    private sealed class LineFeedChunker : TextChunker
    {
        public static LineFeedChunker Instance { get; } = new();

        public override IEnumerable<string> Chunk(ReadOnlySpan<char> value) => SplitLines(value);
    }
}
