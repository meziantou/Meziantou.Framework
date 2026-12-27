using System.Buffers;
using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Pdf.Layout;

/// <summary>
/// Breaks the runs of a paragraph into lines (Unicode line breaking, UAX #14): a line ends at the last break opportunity
/// that fits, at a mandatory break, at a hyphenation point of the word that does not fit when a hyphenator is given, or
/// inside a word longer than the line, between its grapheme clusters. The characters
/// of the mandatory breaks are not shown, nor are the soft hyphens, except at the end of a line, as a hyphen. The
/// directions of the characters are resolved in the whole paragraph (UAX #9): each fragment of a line has one direction.
/// </summary>
internal static class FlowText
{
    // The characters of the bidirectional class B (UAX #9, Table 4)
    private static readonly SearchValues<char> ParagraphSeparators = SearchValues.Create("\n\r\u001C\u001D\u001E\u0085\u2029");

    public static List<FlowLine> Break(FlowRun[] runs, Func<FlowRun, (PdfFont Font, double Size, PdfColor Color)> resolve, double width, double lineHeight, IPdfHyphenator? hyphenator = null)
    {
        var context = CreateContext(runs, resolve, width, lineHeight, hyphenator);
        var full = context.Text;
        if (full.Length == 0)
        {
            context.AddLine(0, 0, endsParagraph: true);
            return context.Lines;
        }

        var start = 0;
        foreach (var lineBreak in Unicode.EnumerateLineBreaks(full, UnicodeLineBreakStrictness.Normal))
        {
            context.AddSegment(start, lineBreak.Index);
            if (lineBreak.IsMandatory)
            {
                context.EndLine(endsParagraph: true);
            }

            start = lineBreak.Index;
        }

        // The end of the text is a mandatory break (UAX #14, LB3): the last line is already ended, unless the enumeration stopped early
        if (start < full.Length)
        {
            context.AddSegment(start, full.Length);
            context.EndLine(endsParagraph: true);
        }

        if (context.Lines.Count == 0)
        {
            context.AddLine(0, 0, endsParagraph: true);
        }

        return context.Lines;
    }

    /// <summary>Lays out runs on one line, whatever their width: the spaces around the text are kept.</summary>
    public static FlowLine CreateLine(FlowRun[] runs, Func<FlowRun, (PdfFont Font, double Size, PdfColor Color)> resolve, double lineHeight)
    {
        var context = CreateContext(runs, resolve, double.PositiveInfinity, lineHeight, hyphenator: null);
        context.AddLine(0, context.Text.Length, endsParagraph: true);
        return context.Lines[0];
    }

    /// <summary>Indicates whether the direction of a paragraph, the one of its first strong character, is right to left.</summary>
    public static bool IsRightToLeft(string text) => UnicodeBidi.MayRequireBidi(text) && UnicodeBidi.GetParagraphLevel(text) == 1;

    private static LineContext CreateContext(FlowRun[] runs, Func<FlowRun, (PdfFont Font, double Size, PdfColor Color)> resolve, double width, double lineHeight, IPdfHyphenator? hyphenator)
    {
        var text = new StringBuilder();
        var starts = new int[runs.Length + 1];
        var styles = new (PdfFont Font, double Size, PdfColor Color)[runs.Length];
        for (var i = 0; i < runs.Length; i++)
        {
            starts[i] = text.Length;
            styles[i] = resolve(runs[i]);
            text.Append(runs[i].Text.Replace('\t', ' '));
        }

        starts[runs.Length] = text.Length;
        var full = text.ToString();
        var rightToLeft = IsRightToLeft(full);
        return new LineContext(runs, starts, styles, full, rightToLeft, ResolveLevels(full, rightToLeft), width, lineHeight, hyphenator);
    }

    /// <summary>Resolves the embedding levels of a text, or returns <see langword="null"/> when it is written from left to right.</summary>
    /// <remarks>
    /// The mandatory breaks of the text end paragraphs for the algorithm (rule P1), but they are line breaks of one
    /// paragraph of the document, as the line breaks of an HTML paragraph: all its lines have its direction.
    /// </remarks>
    private static byte[]? ResolveLevels(string text, bool rightToLeft)
    {
        if (!UnicodeBidi.MayRequireBidi(text))
            return null;

        var direction = rightToLeft ? UnicodeBidiDirection.RightToLeft : UnicodeBidiDirection.LeftToRight;
        var levels = new byte[text.Length];
        var start = 0;
        while (start < text.Length)
        {
            var length = text.AsSpan(start).IndexOfAny(ParagraphSeparators);
            var end = length < 0 ? text.Length : start + length + 1;
            UnicodeBidi.ResolveLevels(text.AsSpan(start, end - start), direction, levels.AsSpan(start, end - start));
            start = end;
        }

        return levels;
    }

    /// <summary>Breaks the text of the runs into lines, from their start to their end.</summary>
    private sealed class LineContext(FlowRun[] runs, int[] starts, (PdfFont Font, double Size, PdfColor Color)[] styles, string text, bool rightToLeft, byte[]? paragraphLevels, double width, double lineHeight, IPdfHyphenator? hyphenator)
    {
        private int _lineStart = -1;
        private int _lineEnd;
        private double _lineWidth;
        private int[] _hyphenPositions = [];
        private readonly List<int> _clusterEnds = [];

        // The zero width spaces are not shown: a font without a glyph for them still shows the text
        private readonly bool[] _hasZeroWidthSpace = Array.ConvertAll(styles, style => style.Font.CanEncode("\u200B"));

        public string Text => text;

        public List<FlowLine> Lines { get; } = [];

        /// <summary>Adds the text between two break opportunities to the line, or to a new line when it does not fit.</summary>
        public void AddSegment(int start, int end)
        {
            var contentEnd = TrimEnd(start, end);
            var contentWidth = Measure(start, contentEnd);
            var hyphenWidth = GetHyphenWidth(start, contentEnd);
            if (_lineStart >= 0 && _lineWidth + Measure(_lineEnd, start) + contentWidth + hyphenWidth > width)
            {
                // The word that does not fit ends the line with a hyphen when its start fits, and the rest starts the next line
                if (TryHyphenate(_lineStart, start, contentEnd, out var hyphenIndex))
                {
                    AddLine(_lineStart, hyphenIndex, endsParagraph: false, hyphenate: true);
                    _lineStart = -1;
                    _lineWidth = 0;
                    start = hyphenIndex;
                    contentWidth = Measure(start, contentEnd);
                }
                else
                {
                    EndLine(endsParagraph: false);
                }
            }

            if (_lineStart < 0 && contentWidth + hyphenWidth > width)
            {
                // A word longer than the line: it is hyphenated, or broken between its grapheme clusters
                AddLongWord(start, contentEnd);
                _lineEnd = contentEnd;
                return;
            }

            if (_lineStart < 0)
            {
                _lineStart = start;
                _lineWidth = 0;
            }
            else
            {
                _lineWidth += Measure(_lineEnd, start);
            }

            // The spaces after the word are counted only when a word follows on the line
            _lineWidth += contentWidth;
            _lineEnd = contentEnd;
        }

        public void EndLine(bool endsParagraph)
        {
            if (_lineStart < 0)
            {
                if (endsParagraph)
                {
                    // An empty line: a mandatory break after a mandatory break
                    AddLine(_lineEnd, _lineEnd, endsParagraph);
                }

                return;
            }

            // The hyphen of a piece of a word longer than the line may not fit
            var hyphenWidth = endsParagraph ? 0 : GetHyphenWidth(_lineStart, _lineEnd);
            AddLine(_lineStart, _lineEnd, endsParagraph, hyphenate: hyphenWidth > 0 && _lineWidth + hyphenWidth <= width);
            _lineStart = -1;
            _lineWidth = 0;
        }

        public void AddLine(int start, int end, bool endsParagraph, bool hyphenate = false)
        {
            var fragments = new List<FlowFragment>();
            var levels = GetLineLevels(start, end);
            var lineWidth = 0d;
            var ascent = 0d;
            var descent = 0d;
            var maxSize = 0d;

            // From the first run that contains or touches the start, as the metrics of an empty line are those of its runs
            for (var run = GetRun(start - 1); run < runs.Length && (starts[run] < end || starts[run] <= start); run++)
            {
                var (font, size, color) = styles[run];
                var a = Math.Max(start, starts[run]);
                var b = Math.Min(end, starts[run + 1]);
                if (b > a)
                {
                    for (var fragmentStart = a; fragmentStart < b;)
                    {
                        // The characters of the run of one level
                        var fragmentEnd = b;
                        byte? level = null;
                        if (levels is not null)
                        {
                            level = levels[fragmentStart - start];
                            var length = levels.AsSpan(fragmentStart - start, b - fragmentStart).IndexOfAnyExcept(level.Value);
                            fragmentEnd = length < 0 ? b : fragmentStart + length;
                        }

                        var fragmentText = PdfTextWrapper.RemoveBreakCharacters(text.AsSpan(fragmentStart, fragmentEnd - fragmentStart), _hasZeroWidthSpace[run]);
                        if (hyphenate && fragmentEnd == end)
                        {
                            fragmentText += PdfTextWrapper.Hyphen;
                        }

                        if (fragmentText.Length > 0)
                        {
                            var fragment = FlowFragment.Create(fragmentText, font, size, color, runs[run].Link, run, level);
                            fragments.Add(fragment);
                            lineWidth += fragment.Width;
                        }

                        fragmentStart = fragmentEnd;
                    }
                }

                // The metrics of the line: the runs it contains, or the run of an empty line
                if (b > a || (fragments.Count == 0 && starts[run] <= start && start <= starts[run + 1]))
                {
                    ascent = Math.Max(ascent, font.Ascent * size / 1000);
                    descent = Math.Max(descent, -font.Descent * size / 1000);
                    maxSize = Math.Max(maxSize, size);
                }
            }

            if (maxSize == 0)
            {
                var (font, size, _) = styles.Length > 0 ? styles[^1] : (PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 12, PdfColor.Black);
                ascent = font.Ascent * size / 1000;
                descent = -font.Descent * size / 1000;
                maxSize = size;
            }

            var height = Math.Max(maxSize * lineHeight, ascent + descent);
            Lines.Add(new FlowLine(fragments, lineWidth, height, ascent + ((height - ascent - descent) / 2), endsParagraph, rightToLeft));
        }

        // The levels of the characters of a line: the spaces at its end have the direction of the paragraph (rule L1)
        private byte[]? GetLineLevels(int start, int end)
        {
            if (paragraphLevels is null)
                return null;

            var levels = paragraphLevels.AsSpan(start, end - start).ToArray();
            UnicodeBidi.ResetLineLevels(text.AsSpan(start, end - start), rightToLeft ? 1 : 0, levels);
            return levels;
        }

        private void AddLongWord(int start, int end)
        {
            // The word is hyphenated once, from its start, which is before the text when its first part ends the line above
            var wordStart = -1;
            var wordEnd = -1;
            var positionCount = 0;
            if (hyphenator is not null)
            {
                var first = start;
                while (first > 0 && HyphenationBreaker.IsWordCharacterAt(text, char.IsLowSurrogate(text[first - 1]) && first >= 2 ? first - 2 : first - 1))
                {
                    first -= char.IsLowSurrogate(text[first - 1]) && first >= 2 ? 2 : 1;
                }

                (wordStart, wordEnd) = HyphenationBreaker.FindWord(text, first, end);
                positionCount = HyphenationBreaker.Hyphenate(hyphenator, text.AsSpan(wordStart, wordEnd - wordStart), ref _hyphenPositions);
            }

            var pieceStart = start;
            while (true)
            {
                var pieceEnd = GetFittingClusters(pieceStart, end);
                if (pieceEnd >= end)
                    break;

                // The piece that fits ends with a hyphen, at a hyphenation point, or between two grapheme clusters
                var hyphenate = false;
                if (positionCount > 0 && HyphenationBreaker.TryFindBreak(text, _hyphenPositions.AsSpan(0, positionCount), wordStart, wordEnd, pieceStart, (Context: this, LineStart: pieceStart), static (state, candidate) => state.Context.FitsHyphenated(state.LineStart, candidate), out var hyphenIndex))
                {
                    hyphenate = true;
                    pieceEnd = hyphenIndex;
                }

                AddLine(pieceStart, pieceEnd, endsParagraph: false, hyphenate);
                pieceStart = pieceEnd;
            }

            _lineStart = pieceStart;
            _lineWidth = Measure(pieceStart, end);
        }

        /// <summary>Gets the end of the grapheme clusters from the start of a text that fit the line, at least one cluster, or the end of the text when it fits.</summary>
        private int GetFittingClusters(int start, int end)
        {
            // The clusters are read in place, up to the first one that does not fit
            var pieceWidth = 0d;
            var minimumCount = 0;
            _clusterEnds.Clear();
            var elementStart = start;
            while (elementStart < end)
            {
                var elementEnd = elementStart + Math.Max(1, StringInfo.GetNextTextElementLength(text.AsSpan(elementStart, end - elementStart)));
                var elementWidth = Measure(elementStart, elementEnd);
                if (pieceWidth > 0 && elementWidth > 0 && pieceWidth + elementWidth > width)
                    break;

                // At least one visible cluster, with the ones without a width after it, such as a soft hyphen
                _clusterEnds.Add(elementEnd);
                if (pieceWidth <= 0 || (elementWidth <= 0 && minimumCount == _clusterEnds.Count - 1))
                {
                    minimumCount = _clusterEnds.Count;
                }

                pieceWidth += elementWidth;
                elementStart = elementEnd;
            }

            // The kerning of a font can move letters away from each other: the text is then wider than its clusters
            const double Tolerance = 1e-6;
            while (_clusterEnds.Count > minimumCount && Measure(start, _clusterEnds[^1]) > width + Tolerance)
            {
                _clusterEnds.RemoveAt(_clusterEnds.Count - 1);
            }

            return _clusterEnds.Count > 0 ? _clusterEnds[^1] : end;
        }

        /// <summary>Finds the last hyphenation point of the first word of a text where the line, ended by a hyphen, fits.</summary>
        private bool TryHyphenate(int lineStart, int start, int end, out int hyphenIndex)
        {
            hyphenIndex = -1;
            if (hyphenator is null)
                return false;

            var (wordStart, wordEnd) = HyphenationBreaker.FindWord(text, start, end);
            return HyphenationBreaker.TryFindBreak(hyphenator, text, wordStart, wordEnd, lineStart, ref _hyphenPositions, (Context: this, LineStart: lineStart), static (state, candidate) => state.Context.FitsHyphenated(state.LineStart, candidate), out hyphenIndex);
        }

        // Whether the line, ended by a hyphen in the font of the character before the hyphenation point, fits
        private bool FitsHyphenated(int lineStart, int candidate)
        {
            var run = GetRun(candidate - 1);
            var (font, size, _) = styles[run];
            if (!font.CanEncode(PdfTextWrapper.Hyphen))
                return false;

            return Measure(lineStart, candidate) + font.GetTextWidth(PdfTextWrapper.Hyphen, size) <= width;
        }

        /// <summary>Gets the run of the character at an index: the first run that ends after it, or the last run.</summary>
        private int GetRun(int index)
        {
            // A binary search: a paragraph can have a run for each of its words
            var low = 0;
            var high = runs.Length - 1;
            while (low < high)
            {
                var middle = low + ((high - low) / 2);
                if (starts[middle + 1] > index)
                {
                    high = middle;
                }
                else
                {
                    low = middle + 1;
                }
            }

            return low;
        }

        /// <summary>Gets the end of the text without its trailing spaces and mandatory breaks.</summary>
        private int TrimEnd(int start, int end)
        {
            while (end > start && (PdfTextWrapper.IsSpace(text[end - 1]) || PdfTextWrapper.IsMandatoryBreak(text[end - 1])))
            {
                end--;
            }

            return end;
        }

        /// <summary>Gets the width of the hyphen shown when a line ends at the end of a text, or 0: the text must end with a soft hyphen.</summary>
        private double GetHyphenWidth(int start, int end)
        {
            if (end <= start || text[end - 1] != PdfTextWrapper.SoftHyphen)
                return 0;

            var (font, size, _) = styles[GetRun(end - 1)];
            return font.CanEncode(PdfTextWrapper.Hyphen) ? font.GetTextWidth(PdfTextWrapper.Hyphen, size) : 0;
        }

        private double Measure(int start, int end)
        {
            var total = 0d;
            if (end <= start)
                return total;

            for (var run = GetRun(start); run < runs.Length && starts[run] < end; run++)
            {
                var a = Math.Max(start, starts[run]);
                var b = Math.Min(end, starts[run + 1]);
                if (b > a)
                {
                    var segment = PdfTextWrapper.RemoveBreakCharacters(text.AsSpan(a, b - a), _hasZeroWidthSpace[run]);
                    if (segment.Length > 0)
                    {
                        total += styles[run].Font.GetTextWidth(segment, styles[run].Size);
                    }
                }
            }

            return total;
        }
    }
}
