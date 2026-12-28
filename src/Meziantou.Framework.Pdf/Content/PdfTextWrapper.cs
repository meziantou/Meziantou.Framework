using System.Buffers;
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
    internal const char ZeroWidthSpace = '\u200B';

    // The characters of a line that are not shown as they are: see GetLineText
    private static readonly SearchValues<char> ReplacedCharacters = SearchValues.Create([SoftHyphen, ZeroWidthSpace, '\t']);

    // The characters that end a paragraph (classes BK, CR, LF and NL)
    private static readonly SearchValues<char> MandatoryBreaks = SearchValues.Create("\n\r\v\f\u0085\u2028\u2029");

    // The characters the font of a text does not need to have
    private static readonly SearchValues<char> UnshownCharacters = SearchValues.Create([SoftHyphen, ZeroWidthSpace, '\t', .. "\n\r\v\f\u0085\u2028\u2029"]);

    // The first prefix of a candidate line that is measured before the whole line: the next ones are twice as long
    private const int MinPrefixLength = 32;

    // The most the forms of the characters at the end of a text change its width, in font sizes
    private const int NarrowMargin = 4;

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
    /// <param name="maxLines">The number of lines that are used: the text after them may not be broken, nor read.</param>
    /// <param name="start">Where the lines start in the text: the text before it is not read.</param>
    /// <param name="canShowText">Whether the font is known to have the characters of the text (<see cref="CanShow"/>).</param>
    internal static List<Line> Wrap(string text, PdfFont font, double fontSize, double width, IPdfHyphenator? hyphenator, bool useCharacterWidths, bool usePrefixes = true, int maxLines = int.MaxValue, int start = 0, bool canShowText = false)
    {
        var context = new WrapContext(text, start, font, fontSize, width, hyphenator, useCharacterWidths, usePrefixes, maxLines, canShowText);
        if (start == text.Length)
        {
            context.Lines.Add(new Line("", start, EndsParagraph: true));
            return context.Lines;
        }

        // The break opportunities are read as the lines need them: the text after the last line used costs nothing
        var lineBreaks = new LineBreakReader(text, start);
        var paragraphStart = start;
        do
        {
            var length = text.AsSpan(paragraphStart).IndexOfAny(MandatoryBreaks);
            context.WrapParagraph(paragraphStart, length < 0 ? text.Length : paragraphStart + length, ref lineBreaks);
            if (context.HasEnoughLines)
                break;

            paragraphStart = lineBreaks.ReadToMandatoryBreak();
        }
        while (paragraphStart < text.Length);

        return context.Lines;
    }

    /// <summary>
    /// Indicates whether the font has every character of a text, from a position, that the lines show: breaking the text does
    /// not throw. <see langword="false"/> when it is not known, for a text with an unpaired surrogate next to a character
    /// that is not shown.
    /// </summary>
    internal static bool CanShow(string text, int start, PdfFont font)
    {
        var span = text.AsSpan(start);
        while (true)
        {
            var length = span.IndexOfAny(UnshownCharacters);
            var part = length < 0 ? span : span[..length];
            if (part.Length > 0 && (char.IsLowSurrogate(part[0]) || char.IsHighSurrogate(part[^1]) || !font.CanEncode(part)))
                return false;

            if (length < 0)
                return true;

            // A tab is shown as a space
            if (span[length] == '\t' && !font.CanEncode(" "))
                return false;

            span = span[(length + 1)..];
        }
    }

    /// <summary>Gets the widest text of a paragraph without breaks, and the widest text between two break opportunities, for the automatic widths of the columns of a table.</summary>
    public static (double Min, double Max) MeasureWidths(string text, PdfFont font, double fontSize)
    {
        var canShowHyphen = font.CanEncode(Hyphen);
        var hasZeroWidthSpace = font.CanEncode("\u200B");
        var min = 0d;
        var max = 0d;
        var segmentStart = 0;
        var paragraphStart = 0;

        // The end of the last segment of the paragraph that ends with a soft hyphen, or -1
        var softHyphenEnd = -1;
        foreach (var lineBreak in Unicode.EnumerateLineBreaks(text, UnicodeLineBreakStrictness.Normal))
        {
            min = Math.Max(min, font.GetTextWidth(GetLineText(text, segmentStart, lineBreak.Index, canShowHyphen, hasZeroWidthSpace), fontSize));
            if (canShowHyphen && EndsWithSoftHyphen(text, segmentStart, lineBreak.Index))
            {
                softHyphenEnd = lineBreak.Index;
            }

            segmentStart = lineBreak.Index;
            if (lineBreak.IsMandatory)
            {
                max = Math.Max(max, font.GetTextWidth(GetLineText(text, paragraphStart, lineBreak.Index, hyphenAtSoftHyphen: false, hasZeroWidthSpace), fontSize));

                // A line fits up to a soft hyphen when it fits with the hyphen, which can be wider than the text after it
                if (softHyphenEnd >= 0)
                {
                    max = Math.Max(max, font.GetTextWidth(GetLineText(text, paragraphStart, softHyphenEnd, canShowHyphen, hasZeroWidthSpace), fontSize));
                    softHyphenEnd = -1;
                }

                paragraphStart = lineBreak.Index;
            }
        }

        return (min, max);
    }

    private static bool EndsWithSoftHyphen(string text, int start, int end) => GetLastCharacter(text, start, end) is SoftHyphen;

    // The last character of a line, without the spaces and the mandatory break at its end
    private static char? GetLastCharacter(string text, int start, int end)
    {
        while (end > start && (IsSpace(text[end - 1]) || IsMandatoryBreak(text[end - 1])))
        {
            end--;
        }

        return end > start ? text[end - 1] : null;
    }

    /// <summary>
    /// Gets the text shown for the characters of a line: without the spaces and the mandatory breaks at its ends, and
    /// without soft hyphens except the last one, shown as a hyphen. A tab is shown as a space. The zero width spaces are
    /// only break opportunities: they are left out when the font does not have them, and kept otherwise, as the letters
    /// around them do not join.
    /// </summary>
    private static string GetLineText(string text, int start, int end, bool hyphenAtSoftHyphen, bool hasZeroWidthSpace)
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
        if (!span.ContainsAny(ReplacedCharacters))
            return span.ToString();

        var builder = new StringBuilder(span.Length);
        foreach (var c in span)
        {
            if (c != SoftHyphen && (c != ZeroWidthSpace || hasZeroWidthSpace))
            {
                builder.Append(c == '\t' ? ' ' : c);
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

    internal static bool IsMandatoryBreak(char c) => c is '\n' or '\r' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029';

    /// <summary>Gets the text without the characters that are not shown: the soft hyphens, the mandatory breaks, and the zero width spaces the font does not have.</summary>
    internal static string RemoveBreakCharacters(ReadOnlySpan<char> text, bool hasZeroWidthSpace)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c != SoftHyphen && (c != ZeroWidthSpace || hasZeroWidthSpace) && !IsMandatoryBreak(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>Reads the break opportunities of a text, one after the other.</summary>
    private ref struct LineBreakReader(string text, int start)
    {
        private readonly int _start = start;
        private readonly int _length = text.Length;
        private UnicodeLineBreakEnumerator _enumerator = Unicode.EnumerateLineBreaks(text.AsSpan(start), UnicodeLineBreakStrictness.Normal);
        private int _mandatoryBreak = -1;

        /// <summary>Gets the next break opportunity of a paragraph after a position, or the end of the paragraph.</summary>
        public int ReadOpportunity(int position, int paragraphEnd)
        {
            while (_mandatoryBreak < 0 && _enumerator.MoveNext())
            {
                var index = _start + _enumerator.Current.Index;
                if (_enumerator.Current.IsMandatory)
                {
                    _mandatoryBreak = index;
                    break;
                }

                if (index > position && index < paragraphEnd)
                    return index;
            }

            return paragraphEnd;
        }

        /// <summary>Moves after the mandatory break that ends the paragraph, and gets its position.</summary>
        public int ReadToMandatoryBreak()
        {
            while (_mandatoryBreak < 0 && _enumerator.MoveNext())
            {
                if (_enumerator.Current.IsMandatory)
                {
                    _mandatoryBreak = _start + _enumerator.Current.Index;
                }
            }

            var result = _mandatoryBreak < 0 ? _length : _mandatoryBreak;
            _mandatoryBreak = -1;
            return result;
        }
    }

    /// <summary>
    /// The sums of the widths of the characters of a text, to measure a candidate line without reading its characters. They
    /// are computed up to the last candidate line only.
    /// </summary>
    private sealed class CharacterWidths
    {
        private const int MinMeasuredLength = 256;

        private readonly string _text;
        private readonly int _start;
        private readonly PdfFont _font;
        private readonly int _hyphenWidth;

        // The end of the text measured
        private int _measuredEnd;

        // The sum of the widths of the characters before each position from the start, without those that are not shown
        private long[] _widths = [0];

        // The number of characters that are not shown (soft hyphens, zero width spaces), and of characters without width,
        // before each position; null when the text measured has none
        private int[]? _hiddenCharacters;
        private int[]? _unknowns;

        // The spaces found by the last trims: the same ends are trimmed for many candidate lines
        private int _leadingSpacesStart = -1;
        private int _leadingSpacesEnd = -1;
        private int _trailingSpacesStart = -1;
        private int _trailingSpacesEnd = -1;

        public CharacterWidths(string text, int start, PdfFont font, bool measureAll)
        {
            _text = text;
            _start = start;
            _font = font;
            _measuredEnd = start;
            font.TryGetCharacterWidth('-', out _hyphenWidth);
            if (measureAll)
            {
                Measure(text.Length);
            }
        }

        public double HyphenWidth => _hyphenWidth;

        private void Measure(int end)
        {
            if (end <= _measuredEnd)
                return;

            // The length measured doubles, so that the arrays are not copied for each line
            end = Math.Min(_text.Length, Math.Max(end, _start + (int)Math.Min(Math.Max(MinMeasuredLength, 2L * (_measuredEnd - _start)), _text.Length - _start)));
            var count = end - _start + 1;
            Array.Resize(ref _widths, count);
            if (_hiddenCharacters is not null)
            {
                Array.Resize(ref _hiddenCharacters, count);
            }

            if (_unknowns is not null)
            {
                Array.Resize(ref _unknowns, count);
            }

            var position = _measuredEnd - _start;
            var sum = _widths[position];
            var hiddenCharacters = _hiddenCharacters?[position] ?? 0;
            var unknowns = _unknowns?[position] ?? 0;
            for (; position < count - 1; position++)
            {
                var c = _text[_start + position];
                if (c is SoftHyphen or ZeroWidthSpace)
                {
                    _hiddenCharacters ??= new int[count];
                    hiddenCharacters++;
                }
                else if (_font.TryGetCharacterWidth(c == '\t' ? ' ' : c, out var characterWidth))
                {
                    sum += characterWidth;
                }
                else
                {
                    _unknowns ??= new int[count];
                    unknowns++;
                }

                _widths[position + 1] = sum;
                if (_hiddenCharacters is not null)
                {
                    _hiddenCharacters[position + 1] = hiddenCharacters;
                }

                if (_unknowns is not null)
                {
                    _unknowns[position + 1] = unknowns;
                }
            }

            _measuredEnd = end;
        }

        /// <summary>Gets the width of the text <see cref="GetLineText"/> returns for a range whose ends are trimmed, in glyph space units; <see langword="null"/> when the font must measure the text, because it has a surrogate or a character without glyph.</summary>
        public double? GetWidth(int start, int end, bool hyphenAtSoftHyphen, out bool isEmpty)
        {
            isEmpty = start == end;
            if (isEmpty)
                return 0;

            Measure(end);
            var from = start - _start;
            var to = end - _start;
            if (_unknowns is not null && _unknowns[to] != _unknowns[from])
                return null;

            var result = _widths[to] - _widths[from];
            if (hyphenAtSoftHyphen && _text[end - 1] == SoftHyphen)
            {
                result += _hyphenWidth;
            }
            else
            {
                isEmpty = _hiddenCharacters is not null && _hiddenCharacters[to] - _hiddenCharacters[from] == to - from;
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
                while (position > _start && (IsSpace(_text[position - 1]) || IsMandatoryBreak(_text[position - 1])))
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

    private sealed class WrapContext(string text, int textStart, PdfFont font, double fontSize, double width, IPdfHyphenator? hyphenator, bool useCharacterWidths, bool usePrefixes, int maxLines, bool canShowText)
    {
        private readonly bool _canShowHyphen = font.CanEncode(Hyphen);
        private readonly bool _hasZeroWidthSpace = font.CanEncode("\u200B");

        // Without them, each line of a word longer than the line measures the rest of the word. The zero width spaces have no
        // width: the fonts that have the widths of the characters do not have them
        private readonly CharacterWidths? _characterWidths = useCharacterWidths && font.HasCharacterWidths ? new CharacterWidths(text, textStart, font, measureAll: maxLines == int.MaxValue) : null;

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

        public void WrapParagraph(int start, int end, ref LineBreakReader lineBreaks)
        {
            (_paragraphStart, _paragraphEnd, _glyphsEnd) = (start, end, -1);
            var first = Lines.Count;
            var lineStart = start;
            while (lineStart < end && IsSpace(text[lineStart]))
            {
                lineStart++;
            }

            // The last break opportunity where the line fits, or -1. The candidates are the break opportunities after the
            // start of the paragraph, then its end
            var fittingEnd = -1;
            var candidate = lineBreaks.ReadOpportunity(lineStart, end);
            while (true)
            {
                if (HasEnoughLines)
                    return;

                if (Fits(lineStart, candidate))
                {
                    if (candidate == end)
                        break;

                    fittingEnd = candidate;
                    candidate = lineBreaks.ReadOpportunity(fittingEnd, end);
                    continue;
                }

                // The text before a soft hyphen or a zero width space can be wider than the whole paragraph: the letters around
                // it have other forms when the line does not end there, even when combining marks follow it. The fonts with the
                // widths of the characters do not join
                if (candidate != end && !font.HasCharacterWidths && text.AsSpan(lineStart, candidate - lineStart).IndexOfAny(SoftHyphen, ZeroWidthSpace) >= 0 && Fits(lineStart, end))
                    break;

                // The text from the last fitting break to the candidate does not fit: hyphenate its word, end the line at
                // the last fitting break, or break the text between its grapheme clusters when it is alone on the line
                var segmentStart = fittingEnd >= 0 ? fittingEnd : lineStart;
                if (TryHyphenate(lineStart, segmentStart, candidate, out var hyphenIndex))
                {
                    AddLine(lineStart, GetLineText(text, lineStart, hyphenIndex, hyphenAtSoftHyphen: false, _hasZeroWidthSpace) + Hyphen, endsParagraph: false);
                    lineStart = hyphenIndex;
                }
                else if (fittingEnd >= 0)
                {
                    AddLine(lineStart, GetLineText(text, lineStart, fittingEnd, hyphenAtSoftHyphen: _canShowHyphen, _hasZeroWidthSpace), endsParagraph: false);
                    lineStart = fittingEnd;
                }
                else
                {
                    var pieceEnd = GetFittingClusters(lineStart, candidate);
                    AddLine(lineStart, GetLineText(text, lineStart, pieceEnd, hyphenAtSoftHyphen: false, _hasZeroWidthSpace), endsParagraph: false);
                    lineStart = pieceEnd;
                }

                fittingEnd = -1;
            }

            var lastText = GetLineText(text, lineStart, end, hyphenAtSoftHyphen: false, _hasZeroWidthSpace);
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
                if (_characterWidths.GetWidth(trimmedStart, trimmedEnd, _canShowHyphen, out var isEmpty) is { } glyphUnits)
                    return isEmpty || PdfFont.ScaleWidth(glyphUnits, fontSize) <= width;
            }

            if (IsWiderThanTwoLines(start, end))
                return false;

            var lineText = GetLineText(text, start, end, hyphenAtSoftHyphen: _canShowHyphen, _hasZeroWidthSpace);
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
                    if (font.GetTextWidth(GetLineText(text, start, prefixEnd, hyphenAtSoftHyphen: false, _hasZeroWidthSpace), fontSize) > width + Math.Max(width, fontSize))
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
            if (!canShowText && !font.CanEncode(text.AsSpan(_paragraphStart, _paragraphEnd - _paragraphStart)))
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

                if (length >= _nextPrefixLength && !char.IsHighSurrogate(span[length - 1]) && IsClusterEnd(span, length))
                    return start + length;
            }

            return -1;
        }

        // The soft hyphens are removed from the lines: the characters around them can be a surrogate pair or a cluster. A
        // mark or a format character can depend on more than the character next to it: the text is not cut there
        private static bool IsClusterEnd(ReadOnlySpan<char> span, int position)
        {
            if (span[position - 1] != SoftHyphen && span[position] != SoftHyphen)
                return true;

            var before = span[..position].TrimEnd(SoftHyphen);
            var after = span[position..].TrimStart(SoftHyphen);
            if (before.IsEmpty || after.IsEmpty || !IsBase(before[^1]) || !IsBase(after[0]))
                return false;

            Span<char> characters = [before[^1], after[0]];
            foreach (var cluster in Unicode.EnumerateGraphemeClusters(characters))
                return cluster.End.GetOffset(characters.Length) == 1;

            return false;

            static bool IsBase(char c) => char.IsLetterOrDigit(c) || char.IsPunctuation(c);
        }

        // The end of a run of grapheme clusters that is narrower than the width by more than the ends of a text change its
        // width, or -1: the shorter runs fit too, and are not measured. A line can have many more clusters than a page shows
        private int GetNarrowEnd(int start, int end)
        {
            if (!_usePrefixes || !HasGlyphs(end))
                return -1;

            var limit = width - (NarrowMargin * fontSize);
            var ends = new List<int>();
            var result = -1;
            var measured = 0;
            var nextCount = MinPrefixLength;
            var span = text.AsSpan(start, end - start);
            foreach (var cluster in Unicode.EnumerateGraphemeClusters(span))
            {
                ends.Add(start + cluster.End.GetOffset(span.Length));
                if (ends.Count < nextCount)
                    continue;

                if (!IsNarrow(ends[^1]))
                    break;

                (result, measured) = (ends[^1], ends.Count);
                nextCount = (int)Math.Min(2L * nextCount, int.MaxValue);
            }

            if (ends.Count <= MinPrefixLength)
                return result;

            var low = measured;
            var high = ends.Count;
            while (low < high)
            {
                var middle = low + ((high - low) / 2);
                if (IsNarrow(ends[middle]))
                {
                    result = ends[middle];
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return result;

            bool IsNarrow(int prefixEnd)
            {
                try
                {
                    return font.GetTextWidth(GetLineText(text, start, prefixEnd, hyphenAtSoftHyphen: false, _hasZeroWidthSpace), fontSize) <= limit;
                }
                catch (Exception ex) when (ex is ArgumentException or FontException)
                {
                    // The errors are those of the runs that are measured
                    return false;
                }
            }
        }

        // The end of the longest run of grapheme clusters from the start that fits, at least one cluster
        private int GetFittingClusters(int start, int end)
        {
            var span = text.AsSpan(start, end - start);
            var result = -1;
            var trimmedStart = _characterWidths?.TrimStart(start, end) ?? start;
            var trimmedEnd = start;
            var position = start;
            var narrowEnd = GetNarrowEnd(start, end);
            foreach (var cluster in Unicode.EnumerateGraphemeClusters(span))
            {
                var clusterEnd = start + cluster.End.GetOffset(span.Length);
                if (clusterEnd <= narrowEnd)
                {
                    result = clusterEnd;
                    continue;
                }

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
            var lineStart = Math.Min(trimmedStart, end);
            return _characterWidths?.GetWidth(lineStart, Math.Max(lineStart, trimmedEnd), hyphenAtSoftHyphen: false, out _) is { } glyphUnits
                ? PdfFont.ScaleWidth(glyphUnits, fontSize)
                : font.GetTextWidth(GetLineText(text, start, end, hyphenAtSoftHyphen: false, _hasZeroWidthSpace), fontSize);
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

            return font.GetTextWidth(GetLineText(text, start, end, hyphenAtSoftHyphen: false, _hasZeroWidthSpace) + Hyphen, fontSize);
        }

        // Finds the last position of the word of a segment where the line, ended by a hyphen, still fits
        private bool TryHyphenate(int lineStart, int segmentStart, int segmentEnd, out int hyphenIndex)
        {
            hyphenIndex = -1;
            if (hyphenator is null || !_canShowHyphen)
                return false;

            var (wordStart, wordEnd) = FindWord(segmentStart, segmentEnd);
            return HyphenationBreaker.TryFindBreak(hyphenator, text, wordStart, wordEnd, lineStart, ref _hyphenPositions, (Context: this, LineStart: lineStart), static (state, candidate) => state.Context.FitsHyphenated(state.LineStart, candidate), out hyphenIndex);
        }

        // Whether the line, ended by a hyphen at a position of its last word, fits
        private bool FitsHyphenated(int lineStart, int candidate)
        {
            // A part of a word the font cannot show is an error
            if (_usePrefixes && !char.IsLowSurrogate(text[candidate]) && candidate <= GetGlyphsEnd() && IsWiderThanTwoLines(lineStart, candidate))
                return false;

            return GetHyphenatedWidth(lineStart, candidate) <= width;
        }

        // Finds the first word of a segment: an empty range at the end of the segment when it has no letter
        private (int Start, int End) FindWord(int segmentStart, int segmentEnd)
        {
            if (_wordScanStart >= 0 && segmentEnd == _wordSegmentEnd && segmentStart >= _wordScanStart && segmentStart < _wordEnd)
            {
                if (segmentStart <= _wordStart)
                    return (_wordStart, _wordEnd);

                // The rest of the known word, unless the segment starts in the middle of a surrogate pair
                if (HyphenationBreaker.IsWordCharacterAt(text, segmentStart))
                    return (segmentStart, _wordEnd);
            }

            var (wordStart, wordEnd) = HyphenationBreaker.FindWord(text, segmentStart, segmentEnd);
            (_wordScanStart, _wordStart, _wordEnd, _wordSegmentEnd) = (segmentStart, wordStart, wordEnd, segmentEnd);
            return (wordStart, wordEnd);
        }
    }
}
