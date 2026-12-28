using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The text of a page as it is searched, with the glyph of each character: the lines of the text layout joined by a space,
/// the white space collapsed, and the options of the search applied (the hyphens of the words cut at the end of a line,
/// the diacritics). The objects of the glyphs are made at the first match: until then, the index must be disposed.
/// </summary>
internal sealed class TextSearchIndex : IDisposable
{
    // The margin the areas of a redaction keep from the glyphs that are not redacted: the redaction computes the boxes of
    // the glyphs again, and the rounding can make two boxes that touch overlap
    private const double Margin = 0.01;

    // The index of the first glyph of each line
    private readonly List<int> _lineStarts = [];
    private readonly PdfTextSearchOptions _options;

    // The glyphs read from the page and those of the text, until the first match
    private TextExtractor? _extractor;
    private PooledList<(int Index, string Text)>? _items;
    private List<PdfTextGlyph> _glyphs = [];

    private TextSearchIndex(PdfPage page, int pageIndex, PdfTextSearchOptions options)
    {
        Page = page;
        PageIndex = pageIndex;
        _options = options;
    }

    public PdfPage Page { get; }

    public int PageIndex { get; }

    public string Text { get; private set; } = "";

    /// <summary>Gets the glyphs of the page, in the order of the text.</summary>
    public List<PdfTextGlyph> Glyphs
    {
        get
        {
            if (_extractor is not null)
            {
                _glyphs = new List<PdfTextGlyph>(_items!.Count);
                foreach (var (index, text) in _items.AsSpan())
                {
                    _glyphs.Add(_extractor.CreateGlyph(index, text));
                }

                Dispose();
            }

            return _glyphs;
        }
    }

    /// <summary>Gets the index of the glyph of each character of <see cref="Text"/>, or -1 for a space between two glyphs or two lines.</summary>
    private List<int> CharacterGlyphs { get; } = [];

    public static TextSearchIndex Create(PdfPage page, int pageIndex, PdfTextSearchOptions options)
    {
        var index = new TextSearchIndex(page, pageIndex, options);
        var extractionOptions = new PdfTextExtractionOptions { ExpandLigatures = options.ExpandLigatures, ReadingOrder = options.ReadingOrder };
        if (options.ReadingOrder is PdfTextReadingOrder.Layout)
        {
            index.Build(page.ExtractTextLayout(extractionOptions));
        }
        else
        {
            index._extractor = TextExtractor.Load(page, extractionOptions);
            index.Build(index._extractor);
        }

        return index;
    }

    /// <summary>Releases what the page was read into. The glyphs already created, and the matches, stay valid.</summary>
    public void Dispose()
    {
        _extractor?.Dispose();
        _extractor = null;
        _items?.Dispose();
        _items = null;
    }

    /// <summary>Normalizes a string as the text of the page is: the white space collapsed, the soft hyphens removed, the diacritics when they are ignored.</summary>
    public static string Normalize(string value, PdfTextSearchOptions options)
    {
        using var index = new TextSearchIndex(page: null!, pageIndex: -1, options);
        var builder = new StringBuilder(value.Length);
        index.Append(builder, value, glyph: -1, collapseLeadingSpace: false);
        return builder.ToString();
    }

    public IEnumerable<PdfTextMatch> Find(string value)
    {
        var needle = Normalize(value, _options);
        if (needle.Length == 0)
            yield break;

        var comparison = _options.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var start = 0;
        while (start <= Text.Length - needle.Length)
        {
            var position = Text.IndexOf(needle, start, comparison);
            if (position < 0)
                yield break;

            if (_options.WholeWord && (!IsWordBoundary(Text, position) || !IsWordBoundary(Text, position + needle.Length)))
            {
                start = position + 1;
                continue;
            }

            if (CreateMatch(position, needle.Length, regexMatch: null) is { } match)
            {
                yield return match;
            }

            start = position + needle.Length;
        }
    }

    public IEnumerable<PdfTextMatch> Find(Regex pattern)
    {
        for (var match = pattern.Match(Text); match.Success; match = match.NextMatch())
        {
            if (match.Length > 0 && CreateMatch(match.Index, match.Length, match) is { } result)
            {
                yield return result;
            }
        }
    }

    /// <summary>Creates the match of a part of the text, or <see langword="null"/> when it has no glyph but spaces.</summary>
    public PdfTextMatch? CreateMatch(int start, int length, Match? regexMatch)
    {
        var first = int.MaxValue;
        var last = -1;
        for (var i = start; i < start + length; i++)
        {
            var glyph = CharacterGlyphs[i];
            if (glyph >= 0)
            {
                first = Math.Min(first, glyph);
                last = Math.Max(last, glyph);
            }
        }

        if (last < 0)
            return null;

        // The parts of each line, without the spaces at their ends
        var segments = new List<PdfTextGlyph[]>();
        var line = _lineStarts.BinarySearch(first);
        line = line >= 0 ? line : ~line - 1;
        for (var i = first; i <= last; line++)
        {
            var from = i;
            i = line + 1 < _lineStarts.Count ? Math.Min(_lineStarts[line + 1], last + 1) : last + 1;
            var to = i - 1;
            while (from <= to && IsBlank(Glyphs[from]))
            {
                from++;
            }

            while (to >= from && IsBlank(Glyphs[to]))
            {
                to--;
            }

            if (from <= to)
            {
                segments.Add([.. Glyphs.GetRange(from, to - from + 1)]);
            }
        }

        if (segments.Count == 0)
            return null;

        var bounds = new PdfRectangle[segments.Count];
        var quadrilaterals = new PdfQuadrilateral[segments.Count];
        for (var i = 0; i < segments.Count; i++)
        {
            bounds[i] = PdfTextLine.Union(segments[i]);
            quadrilaterals[i] = GetQuadrilateral(segments[i], bounds[i]);
        }

        return new PdfTextMatch(this, start, length, regexMatch, [.. Glyphs.GetRange(first, last - first + 1)], segments, bounds, quadrilaterals);
    }

    /// <summary>
    /// Gets the areas that redact the glyphs of matches of the page: the box of the part of each line for horizontal and
    /// vertical text, the box of each glyph for rotated text, made smaller so that they do not touch the boxes of the other
    /// glyphs of the page when the glyphs of the match still touch them.
    /// </summary>
    /// <returns>The areas, and the same boxes before they are made smaller: what the page paints under the glyphs of the matches (the image of a scanned page) is in them.</returns>
    public (List<PdfRectangle> Areas, List<PdfRectangle> Boxes) GetRedactionAreas(IEnumerable<PdfTextMatch> matches)
    {
        var redacted = new HashSet<(double, double, double, double)>();
        var parts = new List<PdfTextGlyph[]>();
        foreach (var match in matches)
        {
            foreach (var segment in match.Segments)
            {
                parts.Add(segment);
                foreach (var glyph in segment)
                {
                    redacted.Add(GetKey(glyph));
                }
            }
        }

        // The glyphs that stay: those of the other matches of the same page found again are redacted too
        var obstacles = new List<PdfRectangle>();
        foreach (var glyph in Glyphs)
        {
            if (!IsBlank(glyph) && !redacted.Contains(GetKey(glyph)))
            {
                obstacles.Add(glyph.Bounds);
            }
        }

        var areas = new List<PdfRectangle>();
        var boxes = new List<PdfRectangle>();
        foreach (var segment in parts)
        {
            var required = segment.Where(glyph => !IsBlank(glyph)).Select(glyph => glyph.Bounds).ToArray();
            var angle = segment[0].Angle * Math.PI / 180;
            if (Math.Abs(Math.Sin(angle)) < 1e-6 || Math.Abs(Math.Cos(angle)) < 1e-6)
            {
                var union = PdfTextLine.Union(segment);
                areas.Add(Inflate(Shrink(union, required, obstacles)));
                boxes.Add(Inflate(union));
            }
            else
            {
                foreach (var glyph in segment)
                {
                    if (IsBlank(glyph))
                        continue;

                    // The redaction finds the text whose widths are not known along its line, from the starts of its
                    // glyphs: an area in a corner of the rectangle of a glyph can be out of the line
                    var box = glyph.Bounds;
                    areas.Add(Inflate(Shrink(box, glyph.IsWidthKnown ? [box] : [box, glyph.StartBounds], obstacles)));
                    boxes.Add(Inflate(box));
                }
            }
        }

        return (areas, boxes);

        static (double, double, double, double) GetKey(PdfTextGlyph glyph) => (glyph.Origin.X, glyph.Origin.Y, glyph.End.X, glyph.End.Y);
    }

    /// <summary>Widens an area that has no width or no height, such as the box of a glyph scaled to nothing, so that the redaction does not ignore it.</summary>
    private static PdfRectangle Inflate(PdfRectangle area)
    {
        var (left, right) = area.Width < Margin ? (area.Left - Margin, area.Right + Margin) : (area.Left, area.Right);
        var (bottom, top) = area.Height < Margin ? (area.Bottom - Margin, area.Top + Margin) : (area.Bottom, area.Top);
        return new PdfRectangle(left, bottom, right, top);
    }

    /// <summary>Cuts an area at the boxes it touches, on the side that keeps most of it, as long as it still touches every required box.</summary>
    private static PdfRectangle Shrink(PdfRectangle area, PdfRectangle[] required, List<PdfRectangle> obstacles)
    {
        Span<PdfRectangle> candidates = stackalloc PdfRectangle[4];
        foreach (var obstacle in obstacles)
        {
            if (!(obstacle.Left - Margin < area.Right && obstacle.Right + Margin > area.Left && obstacle.Bottom - Margin < area.Top && obstacle.Top + Margin > area.Bottom))
                continue;

            var count = 0;
            if (obstacle.Left - Margin > area.Left)
            {
                candidates[count++] = new PdfRectangle(area.Left, area.Bottom, obstacle.Left - Margin, area.Top);
            }

            if (obstacle.Right + Margin < area.Right)
            {
                candidates[count++] = new PdfRectangle(obstacle.Right + Margin, area.Bottom, area.Right, area.Top);
            }

            if (obstacle.Bottom - Margin > area.Bottom)
            {
                candidates[count++] = new PdfRectangle(area.Left, area.Bottom, area.Right, obstacle.Bottom - Margin);
            }

            if (obstacle.Top + Margin < area.Top)
            {
                candidates[count++] = new PdfRectangle(area.Left, obstacle.Top + Margin, area.Right, area.Top);
            }

            var best = -1;
            for (var i = 0; i < count; i++)
            {
                if (TouchesAll(candidates[i], required) && (best < 0 || candidates[i].Width * candidates[i].Height > candidates[best].Width * candidates[best].Height))
                {
                    best = i;
                }
            }

            // No cut keeps the glyphs of the match: the obstacle is redacted with them
            if (best >= 0)
            {
                area = candidates[best];
            }
        }

        return area;

        static bool TouchesAll(PdfRectangle area, PdfRectangle[] boxes)
        {
            foreach (var box in boxes)
            {
                if (!(box.Left < area.Right - Margin && box.Right > area.Left + Margin && box.Bottom < area.Top - Margin && box.Top > area.Bottom + Margin))
                    return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Gets the box of glyphs of a line in the frame of the writing direction. The box of a glyph is found from its
    /// bounding rectangle: the rectangle of a box of length L along the direction (cos, sin) and of height H across it is
    /// L |cos| + H |sin| wide and L |sin| + H |cos| high.
    /// </summary>
    private static PdfQuadrilateral GetQuadrilateral(PdfTextGlyph[] glyphs, PdfRectangle bounds)
    {
        var angle = glyphs[0].Angle * Math.PI / 180;
        var (sin, cos) = Math.SinCos(angle);
        var origin = glyphs[0].Origin;
        var alongMin = double.PositiveInfinity;
        var alongMax = double.NegativeInfinity;
        var acrossMin = double.PositiveInfinity;
        var acrossMax = double.NegativeInfinity;
        foreach (var glyph in glyphs)
        {
            var length = ((glyph.End.X - glyph.Origin.X) * cos) + ((glyph.End.Y - glyph.Origin.Y) * sin);
            var box = glyph.Bounds;
            var height = Math.Abs(cos) >= Math.Abs(sin)
                ? (box.Height - (Math.Abs(length) * Math.Abs(sin))) / Math.Abs(cos)
                : (box.Width - (Math.Abs(length) * Math.Abs(cos))) / Math.Abs(sin);
            height = Math.Max(0, height);

            // The center of the box is the center of the rectangle: its position across the direction, from the origin,
            // gives the descent (the end of a glyph is on the baseline without the text rise: only its position along the
            // direction is used)
            var centerX = ((box.Left + box.Right) / 2) - glyph.Origin.X;
            var centerY = ((box.Bottom + box.Top) / 2) - glyph.Origin.Y;
            var low = (-centerX * sin) + (centerY * cos) - (height / 2);

            var startAlong = ((glyph.Origin.X - origin.X) * cos) + ((glyph.Origin.Y - origin.Y) * sin);
            var startAcross = (-(glyph.Origin.X - origin.X) * sin) + ((glyph.Origin.Y - origin.Y) * cos);
            var glyphAlongMin = startAlong + Math.Min(0, length);
            var glyphAlongMax = startAlong + Math.Max(0, length);
            var glyphAcrossMin = startAcross + low;
            var glyphAcrossMax = startAcross + low + height;

            // A replacement text has the rectangle of the glyphs it replaces, which can be anywhere: its box is then the
            // box of its rectangle in the direction of the line
            var derived = new PdfQuadrilateral(Point(glyphAlongMin, glyphAcrossMin), Point(glyphAlongMax, glyphAcrossMin), Point(glyphAlongMax, glyphAcrossMax), Point(glyphAlongMin, glyphAcrossMax)).Bounds;
            var tolerance = 1e-6 * Math.Max(1, Math.Max(Math.Max(Math.Abs(box.Left), Math.Abs(box.Right)), Math.Max(Math.Abs(box.Bottom), Math.Abs(box.Top))));
            if (!(derived.Left <= box.Left + tolerance && derived.Right >= box.Right - tolerance && derived.Bottom <= box.Bottom + tolerance && derived.Top >= box.Top - tolerance))
            {
                foreach (var (x, y) in (ReadOnlySpan<(double, double)>)[(box.Left, box.Bottom), (box.Right, box.Bottom), (box.Right, box.Top), (box.Left, box.Top)])
                {
                    var along = ((x - origin.X) * cos) + ((y - origin.Y) * sin);
                    var across = (-(x - origin.X) * sin) + ((y - origin.Y) * cos);
                    glyphAlongMin = Math.Min(glyphAlongMin, along);
                    glyphAlongMax = Math.Max(glyphAlongMax, along);
                    glyphAcrossMin = Math.Min(glyphAcrossMin, across);
                    glyphAcrossMax = Math.Max(glyphAcrossMax, across);
                }
            }

            alongMin = Math.Min(alongMin, glyphAlongMin);
            alongMax = Math.Max(alongMax, glyphAlongMax);
            acrossMin = Math.Min(acrossMin, glyphAcrossMin);
            acrossMax = Math.Max(acrossMax, glyphAcrossMax);
        }

        PdfPoint Point(double along, double across) => new(origin.X + (along * cos) - (across * sin), origin.Y + (along * sin) + (across * cos));

        var result = new PdfQuadrilateral(Point(alongMin, acrossMin), Point(alongMax, acrossMin), Point(alongMax, acrossMax), Point(alongMin, acrossMax));
        if (!IsFinite(result.BottomLeft) || !IsFinite(result.BottomRight) || !IsFinite(result.TopRight) || !IsFinite(result.TopLeft))
        {
            // The coordinates overflow: the rectangle of the glyphs
            return new PdfQuadrilateral(new(bounds.Left, bounds.Bottom), new(bounds.Right, bounds.Bottom), new(bounds.Right, bounds.Top), new(bounds.Left, bounds.Top));
        }

        return result;

        static bool IsFinite(PdfPoint point) => double.IsFinite(point.X) && double.IsFinite(point.Y);
    }

    private static bool IsBlank(PdfTextGlyph glyph)
    {
        foreach (var c in glyph.Text)
        {
            if (c is not '\u00AD' && !char.IsWhiteSpace(c))
                return false;
        }

        return true;
    }

    private static bool IsFinite(PdfTextGlyph glyph)
    {
        var box = glyph.Bounds;
        return double.IsFinite(glyph.Origin.X) && double.IsFinite(glyph.Origin.Y) && double.IsFinite(glyph.End.X) && double.IsFinite(glyph.End.Y)
            && double.IsFinite(box.Left) && double.IsFinite(box.Right) && double.IsFinite(box.Bottom) && double.IsFinite(box.Top)
            && double.IsFinite(box.Width) && double.IsFinite(box.Height) && double.IsFinite(glyph.Angle);
    }

    private void Build(PdfTextLayout layout)
    {
        var builder = new LineBuilder(this, layout.Text.Length);
        var texts = new List<string>();
        foreach (var line in layout.Lines)
        {
            // The glyphs whose position is not a number cannot be found on the page
            texts.Clear();
            var start = _glyphs.Count;
            foreach (var glyph in line.Glyphs)
            {
                if (IsFinite(glyph))
                {
                    _glyphs.Add(glyph);
                    texts.Add(glyph.Text);
                }
            }

            builder.AddLine(line.Text, texts, start, hasAllGlyphs: texts.Count == line.Glyphs.Count);
        }

        Text = builder.ToString();
    }

    private void Build(TextExtractor extractor)
    {
        var builder = new LineBuilder(this, extractor.GlyphCount);
        var texts = new List<string>();
        var glyphs = _items = new PooledList<(int Index, string Text)>();
        glyphs.EnsureCapacity(extractor.GlyphCount);
        extractor.ReadLines((line, items) =>
        {
            texts.Clear();
            var start = glyphs.Count;
            var hasAllGlyphs = true;
            foreach (var item in items)
            {
                if (item.Index < 0)
                    continue;

                if (extractor.IsFinite(item.Index))
                {
                    glyphs.Add(item);
                    texts.Add(item.Text);
                }
                else
                {
                    hasAllGlyphs = false;
                }
            }

            builder.AddLine(line, texts, start, hasAllGlyphs);
        });
        Text = builder.ToString();
    }

    /// <summary>Builds the text of the page from its lines.</summary>
    private sealed class LineBuilder
    {
        private readonly TextSearchIndex _index;
        private readonly StringBuilder _builder;
        private int _joinAt = -1;

        public LineBuilder(TextSearchIndex index, int capacity)
        {
            _index = index;
            _builder = new StringBuilder(capacity);
            index.CharacterGlyphs.EnsureCapacity(capacity);
        }

        /// <summary>Adds a line.</summary>
        /// <param name="lineText">The text of the line.</param>
        /// <param name="texts">The texts of its glyphs, without those whose position is not a number.</param>
        /// <param name="firstGlyph">The index of the first glyph.</param>
        /// <param name="hasAllGlyphs">Whether the texts are those of all the glyphs of the line.</param>
        public void AddLine(string lineText, List<string> texts, int firstGlyph, bool hasAllGlyphs)
        {
            if (texts.Count == 0)
                return;

            if (_joinAt >= 0 && lineText.TrimStart() is [var firstCharacter, ..] && char.IsLetter(firstCharacter))
            {
                // The hyphen and the spaces after it are left out
                _builder.Length = _joinAt;
                _index.CharacterGlyphs.RemoveRange(_joinAt, _index.CharacterGlyphs.Count - _joinAt);
            }
            else if (_builder.Length > 0)
            {
                _index.AppendSeparator(_builder);
            }

            _index._lineStarts.Add(firstGlyph);
            var lineStart = _builder.Length;

            // The text of the line is the texts of its glyphs, with the spaces the extraction adds where they are apart
            var position = 0;
            var isAligned = hasAllGlyphs;
            for (var i = 0; i < texts.Count; i++)
            {
                var text = texts[i];
                if (isAligned)
                {
                    while (position < lineText.Length && lineText[position] == ' ' && !lineText.AsSpan(position).StartsWith(text, StringComparison.Ordinal))
                    {
                        _index.AppendSeparator(_builder);
                        position++;
                    }

                    if (lineText.AsSpan(position).StartsWith(text, StringComparison.Ordinal))
                    {
                        position += text.Length;
                    }
                    else
                    {
                        isAligned = false;
                    }
                }

                _index.Append(_builder, text, firstGlyph + i, collapseLeadingSpace: true);
            }

            _joinAt = _index._options.JoinHyphenatedWords ? FindHyphen(_builder, lineStart, lineText) : -1;
        }

        public override string ToString() => _builder.ToString();
    }

    /// <summary>
    /// Finds where the text is cut when a line ends with a hyphen after a letter: the position of the hyphen, or the end
    /// of the text without its spaces for a soft hyphen, which is not in the text; -1 otherwise.
    /// </summary>
    private static int FindHyphen(StringBuilder builder, int lineStart, string lineText)
    {
        var end = builder.Length;
        while (end > lineStart && builder[end - 1] == ' ')
        {
            end--;
        }

        if (lineText.TrimEnd() is [.., var before, '\u00AD'] && char.IsLetter(before) && end > lineStart && char.IsLetter(builder[end - 1]))
            return end;

        if (end - lineStart >= 2 && builder[end - 1] is '-' or '\u2010' && char.IsLetter(builder[end - 2]))
            return end - 1;

        return -1;
    }

    private void AppendSeparator(StringBuilder builder)
    {
        if (builder.Length > 0 && builder[^1] != ' ')
        {
            builder.Append(' ');
            CharacterGlyphs.Add(-1);
        }
    }

    /// <summary>Appends the text of a glyph: the white space collapsed to one space, without the soft hyphens, and without the diacritics when they are ignored.</summary>
    private void Append(StringBuilder builder, string text, int glyph, bool collapseLeadingSpace)
    {
        if (text is [> ' ' and < '\u007F'])
        {
            builder.Append(text[0]);
            CharacterGlyphs.Add(glyph);
            return;
        }

        Span<int> decomposition = stackalloc int[UnicodeNormalization.MaxCanonicalDecompositionLength];
        Span<char> chars = stackalloc char[2];
        var position = 0;
        while (position < text.Length)
        {
            Rune.DecodeFromUtf16(text.AsSpan(position), out var rune, out var consumed);
            consumed = Math.Max(1, consumed);
            var source = text.AsSpan(position, consumed);
            position += consumed;
            if (Rune.IsWhiteSpace(rune))
            {
                if ((builder.Length > 0 || !collapseLeadingSpace) && (builder.Length == 0 || builder[^1] != ' '))
                {
                    Add(" ");
                }

                continue;
            }

            if (rune.Value == 0xAD)
                continue;

            if (_options.IgnoreDiacritics && source.Length == rune.Utf16SequenceLength)
            {
                if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark)
                    continue;

                var count = UnicodeNormalization.GetCanonicalDecomposition(rune.Value, decomposition);
                if (count > 1 && HasMark(decomposition[..count]))
                {
                    foreach (var codePoint in decomposition[..count])
                    {
                        var part = new Rune(codePoint);
                        if (Rune.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark)
                        {
                            Add(chars[..part.EncodeToUtf16(chars)]);
                        }
                    }

                    continue;
                }
            }

            Add(source);
        }

        void Add(ReadOnlySpan<char> value)
        {
            builder.Append(value);
            for (var i = 0; i < value.Length; i++)
            {
                CharacterGlyphs.Add(glyph);
            }
        }

        static bool HasMark(ReadOnlySpan<int> codePoints)
        {
            foreach (var codePoint in codePoints)
            {
                if (Rune.GetUnicodeCategory(new Rune(codePoint)) == UnicodeCategory.NonSpacingMark)
                    return true;
            }

            return false;
        }
    }

    private static bool IsWordBoundary(string text, int position)
    {
        if (position <= 0 || position >= text.Length)
            return true;

        Rune.DecodeLastFromUtf16(text.AsSpan(0, position), out var before, out _);
        Rune.DecodeFromUtf16(text.AsSpan(position), out var after, out _);
        return !IsWordCharacter(before) || !IsWordCharacter(after);
    }

    private static bool IsWordCharacter(Rune rune) => Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation;
}
