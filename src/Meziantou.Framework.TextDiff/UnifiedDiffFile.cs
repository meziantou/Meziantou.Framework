using System.Buffers;
using System.Text;

namespace Meziantou.Framework;

/// <summary>The changes of one file in a unified diff: a <c>---</c> line, a <c>+++</c> line and the hunks that follow.</summary>
public sealed class UnifiedDiffFile
{
    internal UnifiedDiffFile(string oldFileName, string newFileName, IReadOnlyList<UnifiedDiffHunk> hunks)
    {
        OldFileName = oldFileName;
        NewFileName = newFileName;
        Hunks = hunks;
    }

    /// <summary>
    /// Gets the name written after <c>---</c>, without the timestamp that may follow a tab, nor the quotes and the escapes of
    /// a quoted name.
    /// </summary>
    public string OldFileName { get; }

    /// <summary>
    /// Gets the name written after <c>+++</c>, without the timestamp that may follow a tab, nor the quotes and the escapes of
    /// a quoted name.
    /// </summary>
    public string NewFileName { get; }

    /// <summary>Gets the hunks, in order. It is empty when the two texts are equal.</summary>
    public IReadOnlyList<UnifiedDiffHunk> Hunks { get; }

    /// <summary>Applies the hunks to <paramref name="text"/>, the old text, and returns the new text.</summary>
    /// <param name="text">The text to patch.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The patched text.</returns>
    /// <remarks>
    /// The context and deleted lines of each hunk must match the text exactly. When a hunk does not match at the line its
    /// header gives, it is applied at the closest line where it matches, after the previous hunk, as <c>patch</c> does when
    /// lines were added or removed elsewhere in the text. The lines of the text are separated by <c>"\n"</c> only.
    /// A hunk whose last new line is marked <c>\ No newline at end of file</c> matches only at the end of the text, and a
    /// hunk cannot add lines after a last line without a line feed: two lines are never joined. A hunk without context and
    /// deleted lines is not searched for: it applies at the line its header gives, and fails when the text ends before it.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="UnifiedDiffApplyException">A hunk does not match the text.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public string Apply(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        cancellationToken.ThrowIfCancellationRequested();

        // The lines of the text are compared and copied where they are, rather than split into a string per line.
        // lineStarts[i] is where line i starts, and lineStarts[lineCount] is the end of the text.
        var lineCount = UnifiedDiff.CountLines(text);
        var lineStarts = ArrayPool<int>.Shared.Rent(lineCount + 1);
        try
        {
            var lineStart = 0;
            for (var i = 0; i < lineCount; i++)
            {
                lineStarts[i] = lineStart;
                var lineLength = text.AsSpan(lineStart).IndexOf('\n') + 1;
                lineStart = lineLength is 0 ? text.Length : lineStart + lineLength;
            }

            lineStarts[lineCount] = text.Length;
            var lines = new TextLines(text, lineStarts, lineCount);
            var textEndsWithLineFeed = text is [] or [.., '\n'];
            HunkFinder? finder = null;

            // Find where each hunk applies first, so the patched text is written once, in a string of the right length
            var hunkRanges = new (int Start, int End)[Hunks.Count];
            var length = (long)text.Length;
            var position = 0;
            var offset = 0;
            var isLineIncomplete = false; // Whether the patched text before position ends with a line without a line feed
            var oldLines = new List<string>();
            for (var hunkIndex = 0; hunkIndex < Hunks.Count; hunkIndex++)
            {
                var hunk = Hunks[hunkIndex];
                cancellationToken.ThrowIfCancellationRequested();
                oldLines.Clear();
                string? lastNewLine = null;
                foreach (var line in hunk.Lines)
                {
                    if (line.Operation is not TextDiffOperation.Delete)
                    {
                        lastNewLine = line.Text;
                    }

                    if (line.Operation is not TextDiffOperation.Insert)
                    {
                        oldLines.Add(line.Text);
                    }
                    else
                    {
                        length += line.Text.Length;
                    }
                }

                // An empty range gives the line before it. The sum can exceed an int: the header can give any line.
                var expected = (long)(hunk.OldLineCount is 0 ? hunk.OldStart : hunk.OldStart - 1) + offset;
                var endsNewText = lastNewLine is not null && !UnifiedDiff.EndsWithLineFeed(lastNewLine);
                var start = FindHunk(lines, oldLines, position, expected, atEnd: endsNewText, ref finder, cancellationToken);
                if (start < 0)
                    throw new UnifiedDiffApplyException(hunkIndex, $"Hunk {hunkIndex + 1} (@@ -{hunk.OldStart},{hunk.OldLineCount} @@) does not match the text.");

                // Only the last line of the text can miss its line feed
                if (start > position)
                {
                    isLineIncomplete = start == lineCount && !textEndsWithLineFeed;
                }

                if (lastNewLine is not null)
                {
                    if (isLineIncomplete)
                        throw new UnifiedDiffApplyException(hunkIndex, $"Hunk {hunkIndex + 1} (@@ -{hunk.OldStart},{hunk.OldLineCount} @@) adds lines after a last line that does not end with a line feed.");

                    isLineIncomplete = endsNewText;
                }

                // The context lines match the text, so they keep the length; the deleted lines go away
                position = start + oldLines.Count;
                foreach (var line in hunk.Lines)
                {
                    if (line.Operation is TextDiffOperation.Delete)
                    {
                        length -= line.Text.Length;
                    }
                }

                hunkRanges[hunkIndex] = (start, position);
                offset = (int)(offset + start - expected);
            }

            // The exception StringBuilder throws past its maximum capacity
            if (length > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(text), "The patched text is longer than the maximum length of a string.");

            return string.Create((int)length, (Hunks, Lines: lines, HunkRanges: hunkRanges), static (output, state) =>
            {
                var position = 0;
                for (var hunkIndex = 0; hunkIndex < state.Hunks.Count; hunkIndex++)
                {
                    var (start, end) = state.HunkRanges[hunkIndex];
                    Write(ref output, state.Lines.GetRange(position, start));
                    foreach (var line in state.Hunks[hunkIndex].Lines)
                    {
                        if (line.Operation is not TextDiffOperation.Delete)
                        {
                            Write(ref output, line.Text);
                        }
                    }

                    position = end;
                }

                Write(ref output, state.Lines.GetRange(position, state.Lines.Count));
            });
        }
        finally
        {
            ArrayPool<int>.Shared.Return(lineStarts);
        }
    }

    /// <summary>
    /// Returns the file in the unified format: the <c>---</c> and <c>+++</c> lines followed by the hunks, or an empty
    /// string when there is no hunk, as <c>diff -u</c> writes nothing for equal texts.
    /// </summary>
    /// <remarks>
    /// A name that contains a control character, such as a tab or a line feed, or that would be read as a quoted name is
    /// written between quotes, with escapes, as git does.
    /// </remarks>
    public override string ToString()
    {
        if (Hunks.Count is 0)
            return "";

        var builder = new StringBuilder();
        builder.Append("--- ");
        UnifiedDiffFileName.Append(builder, OldFileName);
        builder.Append("\n+++ ");
        UnifiedDiffFileName.Append(builder, NewFileName);
        builder.Append('\n');
        foreach (var hunk in Hunks)
        {
            hunk.AppendTo(builder);
        }

        return builder.ToString();
    }

    private static void Write(ref Span<char> output, ReadOnlySpan<char> value)
    {
        value.CopyTo(output);
        output = output[value.Length..];
    }

    // Returns the start closest to the expected one where the old lines match, or -1. When two starts are as close, the one
    // after the expected start wins.
    private int FindHunk(TextLines lines, List<string> oldLines, int minimum, long expected, bool atEnd, ref HunkFinder? finder, CancellationToken cancellationToken)
    {
        var maximum = lines.Count - oldLines.Count;
        if (maximum < minimum)
            return -1;

        // The line of a hunk without old lines is the only thing that tells where it applies
        if (oldLines.Count is 0 && expected > maximum)
            return -1;

        if (atEnd)
        {
            // Nothing in the text tells that a hunk without old lines moved
            if (oldLines.Count is 0 && Math.Max(expected, minimum) < maximum)
                return -1;

            minimum = maximum;
        }

        var closest = (int)Math.Clamp(expected, minimum, maximum);
        if (Matches(lines, oldLines, closest))
            return closest;

        if (minimum == maximum)
            return -1;

        finder ??= new HunkFinder(lines, Hunks);
        return finder.Find(oldLines, minimum, maximum, closest, cancellationToken);
    }

    private static bool Matches(TextLines lines, List<string> oldLines, int start)
    {
        for (var i = 0; i < oldLines.Count; i++)
        {
            if (!lines.GetRange(start + i, start + i + 1).SequenceEqual(oldLines[i]))
                return false;
        }

        return true;
    }

    private readonly struct TextLines(string text, int[] lineStarts, int count)
    {
        public int Count { get; } = count;

        /// <summary>Returns the text of the lines from <paramref name="start"/> to <paramref name="end"/> (excluded).</summary>
        public ReadOnlySpan<char> GetRange(int start, int end) => text.AsSpan(lineStarts[start], lineStarts[end] - lineStarts[start]);
    }

    /// <summary>Searches the lines of the hunks in a text, with a code for each distinct line of the hunks.</summary>
    private sealed class HunkFinder
    {
        private const int CancellationCheckInterval = 4096;
        private const int UnknownLine = -1;

        private readonly TextLines _lines;
        private readonly Dictionary<string, int> _codes = new(StringComparer.Ordinal); // The codes start at 1
        private readonly Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> _codesLookup;
        private readonly int[] _textCodes; // 0 for the lines that were not read yet

        public HunkFinder(TextLines lines, IReadOnlyList<UnifiedDiffHunk> hunks)
        {
            _lines = lines;
            foreach (var hunk in hunks)
            {
                foreach (var line in hunk.Lines)
                {
                    if (line.Operation is not TextDiffOperation.Insert)
                    {
                        _codes.TryAdd(line.Text, _codes.Count + 1);
                    }
                }
            }

            _codesLookup = _codes.GetAlternateLookup<ReadOnlySpan<char>>();
            _textCodes = new int[lines.Count];
        }

        /// <summary>Returns the start closest to <paramref name="expected"/> where the lines match, or -1.</summary>
        /// <remarks>
        /// The cost of the search in a window is linear in its size (Knuth-Morris-Pratt). The window is centered on the
        /// expected start, and grows until it holds a match: a hunk that moved by a few lines does not read the whole text,
        /// and the sizes of the windows add up to a multiple of the last one.
        /// </remarks>
        public int Find(List<string> oldLines, int minimum, int maximum, int expected, CancellationToken cancellationToken)
        {
            var pattern = new int[oldLines.Count];
            for (var i = 0; i < pattern.Length; i++)
            {
                pattern[i] = _codes[oldLines[i]];
            }

            var borders = GetBorders(pattern);
            for (var radius = Math.Max(64L, pattern.Length); ; radius *= 2)
            {
                var first = (int)Math.Max(minimum, expected - radius);
                var last = (int)Math.Min(maximum, expected + radius);
                var start = FindInWindow(pattern, borders, first, last, expected, cancellationToken);
                if (start >= 0 || (first == minimum && last == maximum))
                    return start;
            }
        }

        private int GetTextCode(int line)
        {
            ref var code = ref _textCodes[line];
            if (code is 0)
            {
                code = _codesLookup.TryGetValue(_lines.GetRange(line, line + 1), out var knownCode) ? knownCode : UnknownLine;
            }

            return code;
        }

        // borders[i] is the length of the longest proper prefix of the pattern that ends at i
        private static int[] GetBorders(int[] pattern)
        {
            var borders = new int[pattern.Length];
            var length = 0;
            for (var i = 1; i < pattern.Length; i++)
            {
                while (length > 0 && pattern[i] != pattern[length])
                {
                    length = borders[length - 1];
                }

                if (pattern[i] == pattern[length])
                {
                    length++;
                }

                borders[i] = length;
            }

            return borders;
        }

        private int FindInWindow(int[] pattern, int[] borders, int first, int last, int expected, CancellationToken cancellationToken)
        {
            var closest = -1;
            var length = 0;
            for (var i = first; i < last + pattern.Length; i++)
            {
                if ((i - first) % CancellationCheckInterval is 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var code = GetTextCode(i);
                while (length > 0 && code != pattern[length])
                {
                    length = borders[length - 1];
                }

                if (code == pattern[length])
                {
                    length++;
                }

                if (length < pattern.Length)
                    continue;

                var start = i - pattern.Length + 1;
                if (closest < 0 || Math.Abs((long)start - expected) <= Math.Abs((long)closest - expected))
                {
                    closest = start;
                }

                // The next matches are further away
                if (start >= expected)
                    break;

                length = borders[length - 1];
            }

            return closest;
        }
    }
}
