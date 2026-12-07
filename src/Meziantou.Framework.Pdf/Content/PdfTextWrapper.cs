using System.Globalization;
using System.Text;
using Meziantou.Framework.Fonts;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// Breaks a text into lines that fit a width, at the break opportunities of the Unicode line breaking algorithm
/// (UAX #14): after the spaces, after the hyphens, between ideographs. A word that does not fit is hyphenated when a
/// hyphenator is given, and a word wider than the width alone is broken between its grapheme clusters. The mandatory
/// breaks of the text (line feeds, paragraph separators) end the paragraphs.
/// </summary>
internal static class PdfTextWrapper
{
    internal const char SoftHyphen = '\u00AD';
    internal const string Hyphen = "-";

    // The first prefix of a candidate line that is measured before the whole line: the next ones are twice as long
    private const int MinPrefixLength = 32;

    /// <summary>A line: the text to show (without the spaces around it, with a hyphen when a word is broken), the position of its first character in the text, and whether it ends a paragraph.</summary>
    internal readonly record struct Line(string Text, int Start, bool EndsParagraph);

    public static List<Line> Wrap(string text, PdfFont font, double fontSize, double width, IPdfHyphenator? hyphenator = null) => Wrap(text, font, fontSize, width, hyphenator, useCharacterWidths: true);

    /// <summary>
    /// Breaks a text into lines. <paramref name="useCharacterWidths"/> does not change the lines: when it is
    /// <see langword="false"/>, the text of each candidate line is measured even if the font has the widths of the
    /// characters, to check that both give the same lines.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="font">The font.</param>
    /// <param name="fontSize">The font size.</param>
    /// <param name="width">The width of the lines.</param>
    /// <param name="hyphenator">The hyphenator, or <see langword="null"/>.</param>
    /// <param name="useCharacterWidths">Whether the widths of the characters are added, when the font has them.</param>
    /// <param name="usePrefixes">
    /// Whether a text whose start is wider than two lines is known not to fit, without measuring the rest of it, when the
    /// font shapes the text. The lines are those of the whole texts, unless what follows such a start makes the text
    /// narrower than a line.
    /// </param>
    /// <param name="maxLines">The number of lines that are used: the text after them may not be broken.</param>
    internal static List<Line> Wrap(string text, PdfFont font, double fontSize, double width, IPdfHyphenator? hyphenator, bool useCharacterWidths, bool usePrefixes = true, int maxLines = int.MaxValue)
    {
        var context = new WrapContext(text, font, fontSize, width, hyphenator, font.CanEncode(Hyphen), useCharacterWidths, usePrefixes, maxLines);
        if (text.Length == 0)
        {
            context.Lines.Add(new Line("", 0, EndsParagraph: true));
            return context.Lines;
        }

        var opportunities = new List<int>();
        var paragraphStart = 0;
        foreach (var lineBreak in Unicode.EnumerateLineBreaks(text, UnicodeLineBreakStrictness.Normal))
        {
            if (!lineBreak.IsMandatory)
            {
                opportunities.Add(lineBreak.Index);
                continue;
            }

            var paragraphEnd = lineBreak.Index;
            while (paragraphEnd > paragraphStart && IsMandatoryBreak(text[paragraphEnd - 1]))
            {
                paragraphEnd--;
            }

            context.WrapParagraph(paragraphStart, paragraphEnd, opportunities);
            if (context.HasEnoughLines)
                break;

            opportunities.Clear();
            paragraphStart = lineBreak.Index;
        }

        return context.Lines;
    }

    /// <summary>Gets the widest text of a paragraph without breaks, and the widest text between two break opportunities, for the automatic widths of the columns of a table.</summary>
    public static (double Min, double Max) MeasureWidths(string text, PdfFont font, double fontSize)
    {
        var canShowHyphen = font.CanEncode(Hyphen);
        var min = 0d;
        var max = 0d;
        var segmentStart = 0;
        var paragraphStart = 0;
        foreach (var lineBreak in Unicode.EnumerateLineBreaks(text, UnicodeLineBreakStrictness.Normal))
        {
            min = Math.Max(min, font.GetTextWidth(GetLineText(text, segmentStart, lineBreak.Index, canShowHyphen), fontSize));
            segmentStart = lineBreak.Index;
            if (lineBreak.IsMandatory)
            {
                max = Math.Max(max, font.GetTextWidth(GetLineText(text, paragraphStart, lineBreak.Index, hyphenAtSoftHyphen: false), fontSize));
                paragraphStart = lineBreak.Index;
            }
        }

        return (min, max);
    }

    /// <summary>Gets the text shown for the characters of a line: without the spaces and the mandatory breaks at its ends, and without soft hyphens except the last one, shown as a hyphen.</summary>
    private static string GetLineText(string text, int start, int end, bool hyphenAtSoftHyphen)
    {
        while (start < end && IsSpace(text[start]))
        {
            start++;
        }

        while (end > start && (IsSpace(text[end - 1]) || IsMandatoryBreak(text[end - 1])))
        {
            end--;
        }

        var span = text.AsSpan(start, end - start);
        var hyphenate = hyphenAtSoftHyphen && span.Length > 0 && span[^1] == SoftHyphen;
        if (!span.Contains(SoftHyphen))
            return span.ToString();

        var builder = new StringBuilder(span.Length);
        foreach (var c in span)
        {
            if (c != SoftHyphen)
            {
                builder.Append(c);
            }
        }

        if (hyphenate)
        {
            builder.Append('-');
        }

        return builder.ToString();
    }

    // The spaces after which UAX #14 allows a break (classes SP, ZW and the spaces of BA): they are not shown at the end of a line
    internal static bool IsSpace(char c) => c is ' ' or '\t' or '\u200B' or '\u1680' or '\u205F' or '\u3000' or (>= '\u2000' and <= '\u200A' and not '\u2007');

    // The characters that end a paragraph (classes BK, CR, LF and NL)
    internal static bool IsMandatoryBreak(char c) => c is '\n' or '\r' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029';

    /// <summary>Gets the text without the characters that are not shown: the soft hyphens and the mandatory breaks.</summary>
    internal static string RemoveBreakCharacters(ReadOnlySpan<char> text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c != SoftHyphen && !IsMandatoryBreak(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static bool IsWordCharacter(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.UppercaseLetter or
        UnicodeCategory.LowercaseLetter or
        UnicodeCategory.TitlecaseLetter or
        UnicodeCategory.ModifierLetter or
        UnicodeCategory.OtherLetter or
        UnicodeCategory.NonSpacingMark or
        UnicodeCategory.SpacingCombiningMark;

    /// <summary>The sums of the widths of the characters of a text, to measure a candidate line without reading its characters.</summary>
    private sealed class CharacterWidths
    {
        private readonly string _text;
        private readonly int _hyphenWidth;

        // The sum of the widths of the characters before each position, without the soft hyphens
        private readonly long[] _widths;

        // The number of soft hyphens, and of characters without width, before each position; null when the text has none
        private readonly int[]? _softHyphens;
        private readonly int[]? _unknowns;

        // The spaces found by the last trims: the same ends are trimmed for many candidate lines
        private int _leadingSpacesStart = -1;
        private int _leadingSpacesEnd = -1;
        private int _trailingSpacesStart;
        private int _trailingSpacesEnd;

        public CharacterWidths(string text, PdfFont font)
        {
            _text = text;
            _widths = new long[text.Length + 1];
            font.TryGetCharacterWidth('-', out _hyphenWidth);
            var sum = 0L;
            var softHyphens = 0;
            var unknowns = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == SoftHyphen)
                {
                    _softHyphens ??= new int[text.Length + 1];
                    softHyphens++;
                }
                else if (font.TryGetCharacterWidth(text[i], out var characterWidth))
                {
                    sum += characterWidth;
                }
                else
                {
                    _unknowns ??= new int[text.Length + 1];
                    unknowns++;
                }

                _widths[i + 1] = sum;
                if (_softHyphens is not null)
                {
                    _softHyphens[i + 1] = softHyphens;
                }

                if (_unknowns is not null)
                {
                    _unknowns[i + 1] = unknowns;
                }
            }
        }

        public double HyphenWidth => _hyphenWidth;

        /// <summary>Gets the width of the text <see cref="GetLineText"/> returns for a range whose ends are trimmed, in glyph space units; <see langword="null"/> when the font must measure the text, because it has a surrogate or a character without glyph.</summary>
        public double? GetWidth(int start, int end, bool hyphenAtSoftHyphen, out bool isEmpty)
        {
            isEmpty = start == end;
            if (isEmpty)
                return 0;

            if (_unknowns is not null && _unknowns[end] != _unknowns[start])
                return null;

            var result = _widths[end] - _widths[start];
            if (hyphenAtSoftHyphen && _text[end - 1] == SoftHyphen)
            {
                result += _hyphenWidth;
            }
            else
            {
                isEmpty = _softHyphens is not null && _softHyphens[end] - _softHyphens[start] == end - start;
            }

            return result;
        }

        /// <summary>Gets the position after the spaces at the start of a line.</summary>
        public int TrimStart(int start, int end)
        {
            if (start < _leadingSpacesStart || start > _leadingSpacesEnd)
            {
                var position = start;
                while (position < _text.Length && IsSpace(_text[position]))
                {
                    position++;
                }

                (_leadingSpacesStart, _leadingSpacesEnd) = (start, position);
            }

            return Math.Min(_leadingSpacesEnd, end);
        }

        /// <summary>Gets the position before the spaces and the mandatory breaks at the end of a line.</summary>
        public int TrimEnd(int start, int end)
        {
            if (end < _trailingSpacesStart || end > _trailingSpacesEnd)
            {
                var position = end;
                while (position > 0 && (IsSpace(_text[position - 1]) || IsMandatoryBreak(_text[position - 1])))
                {
                    position--;

                    // The ends of the candidate lines increase: the spaces before the last one are known
                    if (position == _trailingSpacesEnd)
                    {
                        position = _trailingSpacesStart;
                        break;
                    }
                }

                (_trailingSpacesStart, _trailingSpacesEnd) = (position, end);
            }

            return Math.Max(_trailingSpacesStart, start);
        }
    }

    private sealed class WrapContext(string text, PdfFont font, double fontSize, double width, IPdfHyphenator? hyphenator, bool canShowHyphen, bool useCharacterWidths, bool usePrefixes, int maxLines)
    {
        // Without them, each line of a word longer than the line measures the rest of the word
        private readonly CharacterWidths? _characterWidths = useCharacterWidths && font.HasCharacterWidths ? new CharacterWidths(text, font) : null;

        // A prefix wider than two lines is wider than one line whatever follows it only when the lines have a width
        private readonly bool _usePrefixes = usePrefixes && !font.HasCharacterWidths && fontSize > 0 && double.IsFinite(fontSize) && width >= 0 && double.IsFinite(width);

        // The prefixes measured from the start of a line: the end of one wider than two lines, or -1, and the length of the
        // next one to measure, or 0 when there is none
        private int _prefixStart = -1;
        private int _wideEnd;
        private int _nextPrefixLength;

        // The end of the start of the current paragraph whose characters the font has, once a candidate line needs it (-1
        // before), and the end of the text measured
        private int _glyphsEnd;
        private int _paragraphStart;
        private int _paragraphEnd;
        private int _measuredEnd;

        // The last word found to hyphenate, as each line of a long word looks for the end of the word: the characters
        // from _wordScanStart to _wordStart are not letters, the ones from _wordStart to _wordEnd are
        private int _wordScanStart = -1;
        private int _wordStart;
        private int _wordEnd;
        private int _wordSegmentEnd;
        private int[] _hyphenPositions = [];

        public List<Line> Lines { get; } = [];

        // One more line than what is used, as the line before the end of a paragraph may become its last line
        public bool HasEnoughLines => Lines.Count > maxLines;

        public void WrapParagraph(int start, int end, List<int> opportunities)
        {
            (_paragraphStart, _paragraphEnd, _glyphsEnd) = (start, end, -1);
            var first = Lines.Count;
            var lineStart = start;
            while (lineStart < end && IsSpace(text[lineStart]))
            {
                lineStart++;
            }

            // The break opportunities after the start of the line, then the end of the paragraph
            var candidates = new List<int>(opportunities.Count + 1);
            foreach (var opportunity in opportunities)
            {
                if (opportunity > lineStart && opportunity < end)
                {
                    candidates.Add(opportunity);
                }
            }

            candidates.Add(end);

            // The last break opportunity where the line fits, or -1
            var fittingEnd = -1;
            var index = 0;
            while (index < candidates.Count)
            {
                if (HasEnoughLines)
                    return;

                var candidate = candidates[index];
                if (Fits(lineStart, candidate))
                {
                    fittingEnd = candidate;
                    index++;
                    continue;
                }

                // The text from the last fitting break to the candidate does not fit: hyphenate its word, end the line at
                // the last fitting break, or break the text between its grapheme clusters when it is alone on the line
                var segmentStart = fittingEnd >= 0 ? fittingEnd : lineStart;
                if (TryHyphenate(lineStart, segmentStart, candidate, out var hyphenIndex))
                {
                    AddLine(lineStart, GetLineText(text, lineStart, hyphenIndex, hyphenAtSoftHyphen: false) + Hyphen, endsParagraph: false);
                    lineStart = hyphenIndex;
                }
                else if (fittingEnd >= 0)
                {
                    AddLine(lineStart, GetLineText(text, lineStart, fittingEnd, hyphenAtSoftHyphen: canShowHyphen), endsParagraph: false);
                    lineStart = fittingEnd;
                }
                else
                {
                    var pieceEnd = GetFittingClusters(lineStart, candidate);
                    AddLine(lineStart, GetLineText(text, lineStart, pieceEnd, hyphenAtSoftHyphen: false), endsParagraph: false);
                    lineStart = pieceEnd;
                }

                fittingEnd = -1;
            }

            var lastText = GetLineText(text, lineStart, end, hyphenAtSoftHyphen: false);
            if (lastText.Length > 0 || Lines.Count == first)
            {
                AddLine(lineStart, lastText, endsParagraph: true);
            }
            else
            {
                Lines[^1] = Lines[^1] with { EndsParagraph = true };
            }
        }

        private void AddLine(int start, string lineText, bool endsParagraph) => Lines.Add(new Line(lineText, start, endsParagraph));

        private bool Fits(int start, int end)
        {
            if (_characterWidths is not null)
            {
                var trimmedStart = _characterWidths.TrimStart(start, end);
                var trimmedEnd = _characterWidths.TrimEnd(trimmedStart, end);
                if (_characterWidths.GetWidth(trimmedStart, trimmedEnd, canShowHyphen, out var isEmpty) is { } glyphUnits)
                    return isEmpty || PdfFont.ScaleWidth(glyphUnits, fontSize) <= width;
            }

            if (IsWiderThanTwoLines(start, end))
                return false;

            var lineText = GetLineText(text, start, end, hyphenAtSoftHyphen: canShowHyphen);
            var result = lineText.Length == 0 || font.GetTextWidth(lineText, fontSize) <= width;
            _measuredEnd = Math.Max(_measuredEnd, end);
            return result;
        }

        /// <summary>
        /// Indicates whether a prefix of the text of a candidate line is wider than two lines, so that the text is not
        /// measured: the rest of a long word is shaped again for each line otherwise. <see langword="false"/> when it is not
        /// known: the text must be measured.
        /// </summary>
        private bool IsWiderThanTwoLines(int start, int end)
        {
            if (!_usePrefixes || end - start <= MinPrefixLength || !HasGlyphs(end))
                return false;

            if (_prefixStart != start)
            {
                (_prefixStart, _wideEnd, _nextPrefixLength) = (start, -1, MinPrefixLength);
            }

            while (_wideEnd < 0 && _nextPrefixLength > 0)
            {
                var prefixEnd = GetPrefixEnd(start, end);
                if (prefixEnd < 0)
                    return false;

                _nextPrefixLength = (int)Math.Min(2L * _nextPrefixLength, int.MaxValue);
                try
                {
                    if (font.GetTextWidth(GetLineText(text, start, prefixEnd, hyphenAtSoftHyphen: false), fontSize) > width + Math.Max(width, fontSize))
                    {
                        _wideEnd = prefixEnd;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or FontException)
                {
                    // The errors are those of the whole text
                    _nextPrefixLength = 0;
                }
            }

            return _wideEnd >= 0 && end >= _wideEnd;
        }

        // A character without glyph is an error of the first candidate line that has it: the texts that may have one are measured
        private bool HasGlyphs(int end)
        {
            if (end <= _measuredEnd)
                return true;

            return end <= GetGlyphsEnd();
        }

        // The end of the start of the paragraph whose characters the font has: the end of the paragraph, or the position of
        // the first character without glyph. The rest of a long paragraph may have one, while its first lines do not
        private int GetGlyphsEnd()
        {
            if (_glyphsEnd >= 0)
                return _glyphsEnd;

            _glyphsEnd = _paragraphEnd;
            if (!font.CanEncode(text[_paragraphStart.._paragraphEnd]))
            {
                var position = _paragraphStart;
                while (position < _paragraphEnd)
                {
                    // The runes of the paragraph, a lone surrogate being U+FFFD, as CanEncode reads them
                    Rune.DecodeFromUtf16(text.AsSpan(position, _paragraphEnd - position), out var rune, out var length);
                    if (!font.CanEncode(rune.ToString()))
                    {
                        _glyphsEnd = position;
                        break;
                    }

                    position += length;
                }
            }

            return _glyphsEnd;
        }

        // The end of the first grapheme cluster of a text after the length of the prefix, or -1 when the prefix would be the whole text
        private int GetPrefixEnd(int start, int end)
        {
            if (end - start <= _nextPrefixLength)
                return -1;

            var span = text.AsSpan(start, end - start);
            foreach (var cluster in Unicode.EnumerateGraphemeClusters(span))
            {
                var length = cluster.End.GetOffset(span.Length);
                if (length == span.Length)
                    break;

                // The soft hyphens are removed from the lines: the characters around them can be a surrogate pair or a cluster
                if (length >= _nextPrefixLength && span[length - 1] != SoftHyphen && span[length] != SoftHyphen && !char.IsHighSurrogate(span[length - 1]))
                    return start + length;
            }

            return -1;
        }

        // The end of the longest run of grapheme clusters from the start that fits, at least one cluster
        private int GetFittingClusters(int start, int end)
        {
            var span = text.AsSpan(start, end - start);
            var result = -1;
            var trimmedStart = _characterWidths?.TrimStart(start, end) ?? start;
            var trimmedEnd = start;
            var position = start;
            foreach (var cluster in Unicode.EnumerateGraphemeClusters(span))
            {
                var clusterEnd = start + cluster.End.GetOffset(span.Length);
                if (_characterWidths is not null)
                {
                    for (; position < clusterEnd; position++)
                    {
                        if (!IsSpace(text[position]) && !IsMandatoryBreak(text[position]))
                        {
                            trimmedEnd = position + 1;
                        }
                    }
                }

                if (result >= 0 && GetClustersWidth(start, trimmedStart, trimmedEnd, clusterEnd) > width)
                    break;

                result = clusterEnd;
            }

            return result < 0 ? end : result;
        }

        private double GetClustersWidth(int start, int trimmedStart, int trimmedEnd, int end)
        {
            var textStart = Math.Min(trimmedStart, end);
            return _characterWidths?.GetWidth(textStart, Math.Max(textStart, trimmedEnd), hyphenAtSoftHyphen: false, out _) is { } glyphUnits
                ? PdfFont.ScaleWidth(glyphUnits, fontSize)
                : font.GetTextWidth(GetLineText(text, start, end, hyphenAtSoftHyphen: false), fontSize);
        }

        // The width of the text of a line, with a hyphen at its end
        private double GetHyphenatedWidth(int start, int end)
        {
            if (_characterWidths is not null)
            {
                // The end is in a word: there are no spaces to trim before it
                var trimmedStart = _characterWidths.TrimStart(start, end);
                var trimmedEnd = end;
                while (trimmedEnd > trimmedStart && (IsSpace(text[trimmedEnd - 1]) || IsMandatoryBreak(text[trimmedEnd - 1])))
                {
                    trimmedEnd--;
                }

                if (_characterWidths.GetWidth(trimmedStart, trimmedEnd, hyphenAtSoftHyphen: false, out _) is { } glyphUnits)
                    return PdfFont.ScaleWidth(glyphUnits + _characterWidths.HyphenWidth, fontSize);
            }

            return font.GetTextWidth(GetLineText(text, start, end, hyphenAtSoftHyphen: false) + Hyphen, fontSize);
        }

        // Finds the last position of the word of a segment where the line, ended by a hyphen, still fits
        private bool TryHyphenate(int lineStart, int segmentStart, int segmentEnd, out int hyphenIndex)
        {
            hyphenIndex = -1;
            if (hyphenator is null || !canShowHyphen)
                return false;

            var (wordStart, wordEnd) = FindWord(segmentStart, segmentEnd);
            if (wordEnd - wordStart < 2)
                return false;

            var word = text.AsSpan(wordStart, wordEnd - wordStart);
            if (_hyphenPositions.Length < word.Length)
            {
                _hyphenPositions = new int[word.Length];
            }

            // The array is reused: the rest of a long word is hyphenated for each line
            var positions = _hyphenPositions.AsSpan(0, word.Length);
            positions.Clear();
            var count = hyphenator.Hyphenate(word, positions);
            if (count < 0 || count > positions.Length)
                throw new InvalidOperationException("The hyphenator returned an invalid number of positions");

            for (var i = count - 1; i >= 0; i--)
            {
                var position = positions[i];
                if (position <= 0 || position >= word.Length)
                    continue;

                var candidate = wordStart + position;
                if (candidate <= lineStart)
                    continue;

                // A part of a word the font cannot show is an error
                if (_usePrefixes && !char.IsLowSurrogate(text[candidate]) && candidate <= GetGlyphsEnd() && IsWiderThanTwoLines(lineStart, candidate))
                    continue;

                if (GetHyphenatedWidth(lineStart, candidate) <= width)
                {
                    hyphenIndex = candidate;
                    return true;
                }
            }

            return false;
        }

        // Finds the first word of a segment: an empty range at the end of the segment when it has no letter
        private (int Start, int End) FindWord(int segmentStart, int segmentEnd)
        {
            if (_wordScanStart >= 0 && segmentEnd == _wordSegmentEnd && segmentStart >= _wordScanStart && segmentStart < _wordEnd)
            {
                if (segmentStart <= _wordStart)
                    return (_wordStart, _wordEnd);

                // The rest of the known word, unless the segment starts in the middle of a surrogate pair
                if (IsWordCharacterAt(segmentStart))
                    return (segmentStart, _wordEnd);
            }

            var wordStart = segmentStart;
            while (wordStart < segmentEnd && !IsWordCharacterAt(wordStart))
            {
                wordStart++;
            }

            var wordEnd = wordStart;
            while (wordEnd < segmentEnd && IsWordCharacterAt(wordEnd))
            {
                wordEnd += char.IsHighSurrogate(text[wordEnd]) && wordEnd + 1 < segmentEnd ? 2 : 1;
            }

            (_wordScanStart, _wordStart, _wordEnd, _wordSegmentEnd) = (segmentStart, wordStart, wordEnd, segmentEnd);
            return (wordStart, wordEnd);
        }

        private bool IsWordCharacterAt(int index) => Rune.TryGetRuneAt(text, index, out var rune) && IsWordCharacter(rune);
    }
}
