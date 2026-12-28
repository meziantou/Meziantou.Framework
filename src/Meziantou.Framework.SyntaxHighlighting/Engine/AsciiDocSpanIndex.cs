using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.SyntaxHighlighting.Engine;

/// <summary>
/// Finds the closing mark of an AsciiDoc constrained strong or emphasis (<c>*a*</c>, <c>_a_</c>), of an unconstrained one on
/// several lines (<c>**a**</c>, <c>__a__</c>), or of a smart quote (<c>`a'</c>), without reading its line or paragraph again
/// from each opening mark.
/// </summary>
/// <remarks>
/// The span goes up to its first closing mark, which can be the last character of a long line. A pattern that reads the text up
/// to there runs again each time that another mode wins before the opening mark (<c>\*</c> or <c>:_</c>, or the code that
/// contains the mark), which is quadratic. The opening marks are looked for from the start to the end of the input, so
/// the closing mark of one of them is most often the one of the next ones too: the last one found is kept.
/// </remarks>
internal sealed partial class AsciiDocSpanIndex(string input)
{
    // Each mode has its own searches: the modes look for their opening marks independently of each other
    private SpanSearch _strong;
    private SpanSearch _multiLineStrong;
    private SpanSearch _emphasis;
    private SpanSearch _multiLineEmphasis;
    private UnconstrainedSearch _unconstrainedStrong;
    private UnconstrainedSearch _unconstrainedEmphasis;
    private SpanSearch _quote;
    private SpanSearch _doubleQuote;

    /// <summary>Finds the end of the constrained strong or emphasis that starts at <paramref name="index"/>, on the same line or, when <paramref name="multiLine"/> is set, on another line of the paragraph.</summary>
    /// <returns><see langword="false"/> when the mark is not closed.</returns>
    public bool TryGetConstrainedEnd(int index, bool multiLine, out int end)
    {
        var isStrong = input[index] is '*';
        var pattern = isStrong ? StrongClosing() : EmphasisClosing();
        if (!multiLine)
        {
            // There is a character between the marks
            ref var search = ref isStrong ? ref _strong : ref _emphasis;
            var closing = search.Closing.Find(input, index + 2, pattern);
            end = closing + 1;
            return closing >= 0 && !IsBefore(search.LineEnd.Find(input, index + 1, "\n"), closing);
        }

        ref var multiLineSearch = ref isStrong ? ref _multiLineStrong : ref _multiLineEmphasis;
        end = 0;
        var lineEnd = multiLineSearch.LineEnd.Find(input, index + 1, "\n");
        if (lineEnd < 0)
            return false;

        var multiLineClosing = multiLineSearch.Closing.Find(input, lineEnd + 1, pattern);
        end = multiLineClosing + 1;
        return multiLineClosing >= 0 && !IsBefore(multiLineSearch.BlankLine.Find(input, lineEnd, "\n\n"), multiLineClosing);
    }

    /// <summary>Finds the end of the unconstrained strong or emphasis whose two marks start at <paramref name="index"/>, on another line of the paragraph.</summary>
    /// <returns><see langword="false"/> when the marks are not closed, or when there are two marks after them on the same line.</returns>
    public bool TryGetMultiLineUnconstrainedEnd(int index, out int end)
    {
        end = 0;
        var mark = input[index];
        ref var search = ref mark is '*' ? ref _unconstrainedStrong : ref _unconstrainedEmphasis;
        var start = index + 2;
        var lineEnd = search.LineEnd.Find(input, start, "\n");
        if (lineEnd <= start)
            return false;

        var sameLineMarks = search.Marks.Find(input, start + 1, mark is '*' ? "**" : "__");
        if (sameLineMarks >= 0 && sameLineMarks < lineEnd)
            return false;

        var closing = search.FindClosing(input, start, mark);
        end = closing + 2;
        return closing > lineEnd;
    }

    /// <summary>Finds the end of the smart quote that starts at <paramref name="index"/> with one or two marks, on the same line.</summary>
    /// <returns><see langword="false"/> when the quote is not closed.</returns>
    public bool TryGetQuoteEnd(int index, int markLength, out int end)
    {
        ref var search = ref markLength == 1 ? ref _quote : ref _doubleQuote;
        var closing = search.Closing.Find(input, index + markLength + 1, markLength == 1 ? "'" : "''");
        end = closing + markLength;
        return closing >= 0 && !IsBefore(search.LineEnd.Find(input, index + markLength, "\n"), closing);
    }

    private static bool IsBefore(int index, int closing) => index >= 0 && index < closing;

    // The closing mark cannot be preceded by a space or followed by a word character
    [GeneratedRegex(@"\*(?<=\S\*)(?!\w)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex StrongClosing();

    [GeneratedRegex(@"_(?<=\S_)(?!\w)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex EmphasisClosing();

    [StructLayout(LayoutKind.Auto)]
    private struct SpanSearch
    {
        public LastSearch Closing;
        public LastSearch LineEnd;
        public LastSearch BlankLine;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct UnconstrainedSearch
    {
        public LastSearch LineEnd;
        public LastSearch Marks;

        private int _from;
        private int _until;
        private int _closing;

        /// <summary>Finds the first two marks at or after <paramref name="from"/> that are not after a backslash, before the first blank line.</summary>
        public int FindClosing(string input, int from, char mark)
        {
            // The start is after a mark, which is not a backslash: the search from an earlier start reads the same escapes after it
            if (_from > 0 && from >= _from && from <= _until)
                return _closing;

            _closing = -1;
            var position = from;
            while (position < input.Length)
            {
                var c = input[position];
                if (c == mark && position + 1 < input.Length && input[position + 1] == mark)
                {
                    _closing = position;
                    break;
                }

                if (c is '\\')
                {
                    // Nothing follows the backslash that ends a line
                    if (position + 1 >= input.Length || input[position + 1] is '\n')
                        break;

                    position += 2;
                    continue;
                }

                if (c is '\n' && position + 1 < input.Length && input[position + 1] is '\n')
                    break;

                position++;
            }

            _from = from;
            _until = position;
            return _closing;
        }
    }

    /// <summary>The last search of a text or of a pattern: its result is also the one of a search that starts between its start and its result.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct LastSearch
    {
        private bool _hasResult;
        private int _from;
        private int _index;

        public int Find(string input, int from, string text)
        {
            if (!IsKnown(from))
            {
                Set(from, from < input.Length ? input.IndexOf(text, from, StringComparison.Ordinal) : -1);
            }

            return _index;
        }

        public int Find(string input, int from, Regex pattern)
        {
            if (!IsKnown(from))
            {
                var index = -1;
                if (from < input.Length)
                {
                    foreach (var match in pattern.EnumerateMatches(input, from))
                    {
                        index = match.Index;
                        break;
                    }
                }

                Set(from, index);
            }

            return _index;
        }

        private readonly bool IsKnown(int from) => _hasResult && from >= _from && (_index < 0 || _index >= from);

        private void Set(int from, int index)
        {
            _hasResult = true;
            _from = from;
            _index = index;
        }
    }
}
