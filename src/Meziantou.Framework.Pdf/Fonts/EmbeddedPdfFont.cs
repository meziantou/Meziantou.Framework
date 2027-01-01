using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fonts;

/// <summary>
/// A TrueType or OpenType font embedded in the documents that use it: a composite font (<c>Type0</c>, ISO 32000-2,
/// 9.7) whose codes are the glyph identifiers (<c>Identity-H</c>), with the subset of the glyphs each document uses.
/// </summary>
/// <remarks>
/// The text is shaped (<see cref="TextShaper"/>) in runs of one script and one direction, ordered by the Unicode
/// Bidirectional Algorithm: the glyphs are shown from left to right, with the positions the shaping gives them.
/// </remarks>
internal sealed class EmbeddedPdfFont : PdfFont
{
    // An adjustment smaller than this, in thousandths of the font size, is not written
    private const double Epsilon = 0.0005;

    // The longest text a glyph maps to in the ToUnicode CMap: a longer one is a replacement text
    private const int MaxMappedTextLength = 32;

    // The strings of the ASCII characters, which most glyphs of a document show
    private static readonly string?[] CharacterTexts = new string?[128];

    // The tag of the OS/2 table (OpenType specification, "OS/2")
    private const uint Os2Tag = ((uint)'O' << 24) | ((uint)'S' << 16) | ((uint)'/' << 8) | '2';

    // The shaped texts and the text widths the font keeps: measuring the candidate lines of a layout measures the same
    // words many times, and a text measured is usually shown next. The widths are small: the ones of the vocabulary of a
    // long document are kept. The font is shared by threads: the caches are behind a lock.
    private const int MaxCachedShapes = 256;
    private const int MaxCachedWidths = 8192;
    private const int MaxCachedTextLength = 256;

    // The widths of the glyphs are kept in chunks of 256 glyphs, created when a glyph of the chunk is first measured: a
    // font with many glyphs (CJK) does not allocate the widths of the glyphs it never shows.
    private const int WidthChunkShift = 8;
    private const int WidthChunkMask = (1 << WidthChunkShift) - 1;

    // A buffer that shaped a text longer than this is not kept: it would keep the storage of that text alive
    private const int MaxRetainedBufferTextLength = 4096;

    // The texts of the clusters of one letter
    private static readonly string[] LetterTexts = [.. Enumerable.Range(0, 0x250).Select(c => ((char)c).ToString())];

    private readonly double _scale;
    private readonly Lock _shapesLock = new();
    private readonly RecentTextCache<(string Text, bool? RightToLeft), ShapedText> _shapes = new(MaxCachedShapes);
    private readonly RecentTextCache<string, double> _textWidths = new(MaxCachedWidths);
    private double[]?[]? _widthChunks;
    private ShapingState? _shapingState;
    private Dictionary<int, string>? _characterTexts;
    private byte[]? _type3Glyphs;

    // What a glyph of a font with color glyphs is
    private const byte OutlineGlyphKind = 1;
    private const byte ColorGlyphKind = 2;
    private const byte EmptyGlyphKind = 3;

    public EmbeddedPdfFont(FontFace face, PdfFontOptions options)
    {
        // A font without outlines has its glyphs drawn as Type 3 glyphs: the images of its bitmaps
        if (face.Outlines is not (FontOutlineKind.TrueType or FontOutlineKind.Cff or FontOutlineKind.Cff2) && !face.IsBitmapOnly)
            throw new UnsupportedPdfFeatureException($"The outlines of the font '{face.FamilyName}' cannot be embedded: only TrueType, CFF and CFF2 outlines and bitmaps can");

        if (!options.IgnoreEmbeddingRestrictions && face.TryGetTable(Os2Tag, out var os2) && os2.Length >= 10)
        {
            // The embedding permissions (OpenType specification, "OS/2", fsType): restricted license, bitmaps only, or no subsetting
            var type = (os2.Span[8] << 8) | os2.Span[9];
            if ((type & 0x000F) == 0x0002 || ((type & 0x0200) != 0 && !face.IsBitmapOnly))
                throw new UnsupportedPdfFeatureException($"The license of the font '{face.FamilyName}' does not allow embedding its outlines");

            ForbidsSubsetting = (type & 0x0100) != 0;
        }

        Face = face;
        DrawsColorGlyphs = options.ColorGlyphs == PdfColorGlyphs.Auto && face.HasColorGlyphs;
        _scale = 1000d / face.UnitsPerEm;
        PostScriptName = face.Instance is null ? CreatePostScriptName(face) : CreateInstanceName(face);
        ItalicAngle = GetItalicAngle(face);
        var (ascent, descent, _) = face.GetLineMetrics();
        Ascent = ascent * _scale;
        Descent = Math.Min(0, descent * _scale);
        CapHeight = (face.CapHeight > 0 ? face.CapHeight : ascent) * _scale;
    }

    public FontFace Face { get; }

    /// <summary>Gets the italic angle: the one of the slant axis of an instance of a variable font, or the one of the font.</summary>
    public double ItalicAngle { get; }

    /// <summary>Gets a value indicating whether the license of the font only allows embedding all its glyphs.</summary>
    public bool ForbidsSubsetting { get; }

    public override string PostScriptName { get; }

    public override double Ascent { get; }

    public override double Descent { get; }

    public override double CapHeight { get; }

    /// <summary>Gets a value indicating whether the glyphs of the color tables of the font (<c>COLR</c>, <c>sbix</c>, <c>CBDT</c>) are drawn with their colors.</summary>
    public bool DrawsColorGlyphs { get; }

    public override bool HasColorGlyphs => DrawsColorGlyphs || Face.IsBitmapOnly;

    /// <summary>
    /// Indicates whether a glyph is shown with a Type 3 font (<see cref="ColorFontUsage"/>): a glyph the font draws with
    /// its own colors, or any glyph of a font without outlines.
    /// </summary>
    public bool IsType3Glyph(int glyph) => Face.IsBitmapOnly || GetGlyphKind(glyph) == ColorGlyphKind;

    /// <summary>
    /// Finds the glyphs of a text that are shown with a Type 3 font: the Type 3 glyphs (<see cref="IsType3Glyph"/>), and the
    /// glyphs that draw nothing, such as a space, between two of them or at an end of the text next to one. The readers then
    /// have the emojis of a text in one operator: some put on other lines the ones that a space in another font separates.
    /// </summary>
    public bool[] FindType3Glyphs(ReadOnlySpan<ShapedGlyph> glyphs)
    {
        var result = new bool[glyphs.Length];
        bool? previous = null;
        for (var i = 0; i < glyphs.Length;)
        {
            if (GetGlyphKind(glyphs[i].Glyph) != EmptyGlyphKind)
            {
                previous = result[i] = IsType3Glyph(glyphs[i].Glyph);
                i++;
                continue;
            }

            var end = i + 1;
            while (end < glyphs.Length && GetGlyphKind(glyphs[end].Glyph) == EmptyGlyphKind)
            {
                end++;
            }

            bool? next = end < glyphs.Length ? IsType3Glyph(glyphs[end].Glyph) : null;
            result.AsSpan(i, end - i).Fill((previous ?? next ?? false) && (next ?? true));
            i = end;
        }

        return result;
    }

    /// <summary>Gets what a glyph of a font whose color glyphs are drawn with their colors is.</summary>
    private byte GetGlyphKind(int glyph)
    {
        if (!DrawsColorGlyphs || (uint)glyph >= (uint)Face.GlyphCount)
            return OutlineGlyphKind;

        // What each glyph is is computed once: 0 when it is not computed yet
        var states = Volatile.Read(ref _type3Glyphs);
        if (states is null)
        {
            var created = new byte[Face.GlyphCount];
            states = Interlocked.CompareExchange(ref _type3Glyphs, created, comparand: null) ?? created;
        }

        var state = Volatile.Read(ref states[glyph]);
        if (state == 0)
        {
            state = IsColorGlyph(glyph) ? ColorGlyphKind : HasOutline(glyph) ? OutlineGlyphKind : EmptyGlyphKind;
            Volatile.Write(ref states[glyph], state);
        }

        return state;
    }

    private bool HasOutline(int glyph)
    {
        var sink = new OutlineDetector();
        using var scratch = new GlyphScratch(Face.Data.Environment.CreateAllocator("Pdf"));
        try
        {
            var budget = new GlyphBudget(Face.Data.Limits);
            Face.DecodeOutline(glyph, sink, scratch, ref budget);
        }
        catch (FontException)
        {
            // The subset of the font has the malformed glyph
            return true;
        }

        return sink.HasOutline;
    }

    private bool IsColorGlyph(int glyph)
    {
        try
        {
            return Face.IsColorGlyph(glyph) || (Face.HasBitmapGlyphs && Face.TryGetBitmapGlyph(glyph, double.MaxValue, out _));
        }
        catch (FontException)
        {
            // A malformed entry of the color tables: the glyph is drawn as its outline
            return false;
        }
    }

    /// <summary>Gets the Type 3 fonts of the glyphs of the font a document shows with their colors, creating them on first use.</summary>
    internal ColorFontUsage GetColorUsage(PdfDocument document)
    {
        if (!document.ColorFonts.TryGetValue(this, out var usage))
        {
            usage = new ColorFontUsage(this);
            document.ColorFonts.Add(this, usage);
        }

        return usage;
    }

    public override bool CanEncode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return CanEncode(text.AsSpan());
    }

    internal override bool CanEncode(ReadOnlySpan<char> text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (Face.MapCodePoint(rune.Value) == 0 && !IsInvisible(rune))
                return false;
        }

        return true;
    }

    /// <summary>Gets the width of a glyph in the <c>W</c> array of the font, in glyph space units.</summary>
    /// <remarks>The width of each glyph of the font is computed once, then kept: NaN marks the ones not computed yet.</remarks>
    public double GetWidth(int glyph)
    {
        if ((uint)glyph >= (uint)Face.GlyphCount)
            return GetWidthCore(glyph);

        var chunks = Volatile.Read(ref _widthChunks) ?? CreateWidthChunks();
        ref var chunk = ref chunks[glyph >> WidthChunkShift];
        var widths = Volatile.Read(ref chunk) ?? CreateWidthChunk(ref chunk);

        // The threads that measure the same glyph compute the same width, so the last write wins. Volatile reads and
        // writes the double atomically on 32-bit platforms too.
        ref var slot = ref widths[glyph & WidthChunkMask];
        var width = Volatile.Read(ref slot);
        if (double.IsNaN(width))
        {
            width = GetWidthCore(glyph);
            Volatile.Write(ref slot, width);
        }

        return width;
    }

    private double[]?[] CreateWidthChunks()
    {
        var chunks = new double[]?[(Face.GlyphCount + WidthChunkMask) >> WidthChunkShift];
        return Interlocked.CompareExchange(ref _widthChunks, chunks, comparand: null) ?? chunks;
    }

    private static double[] CreateWidthChunk(ref double[]? chunk)
    {
        var widths = new double[1 << WidthChunkShift];
        widths.AsSpan().Fill(double.NaN);
        return Interlocked.CompareExchange(ref chunk, widths, comparand: null) ?? widths;
    }

    private double GetWidthCore(int glyph)
    {
        int width;
        try
        {
            width = Math.Max(0, Face.GetAdvanceWidth(glyph));
        }
        catch (FontException) when (Face.Instance is not null)
        {
            // The variations of the glyph are malformed: the subset gives it no advance and no outline
            width = 0;
        }

        return Math.Round(width * _scale, 3, MidpointRounding.AwayFromZero);
    }

    /// <summary>Gets the text of each glyph of the character map of the font: the smallest code point mapped to it, control characters excepted.</summary>
    /// <remarks>The result is shared: it must not be modified.</remarks>
    public Dictionary<int, string> GetCharacterTexts()
    {
        if (Volatile.Read(ref _characterTexts) is { } cached)
            return cached;

        var result = new Dictionary<int, string>();
        for (var codePoint = 0; codePoint <= 0x10FFFF; codePoint++)
        {
            // The surrogates are not characters; the control characters some fonts map to their space glyph are not its text
            if (codePoint is < 0x20 or (>= 0x7F and <= 0x9F) or (>= 0xD800 and <= 0xDFFF))
                continue;

            var glyph = Face.MapCodePoint(codePoint);
            if (glyph != 0)
            {
                result.TryAdd(glyph, char.ConvertFromUtf32(codePoint));
            }
        }

        Interlocked.CompareExchange(ref _characterTexts, result, comparand: null);
        return _characterTexts;
    }

    /// <summary>Gets the font size units of a value of the font.</summary>
    public double Scale(int value) => value * _scale;

    /// <summary>Encodes the glyphs of the characters, without shaping: the codes are the glyph identifiers on two bytes.</summary>
    internal override byte[] Encode(string text)
    {
        var result = new List<byte>(text.Length * 2);
        foreach (var rune in text.EnumerateRunes())
        {
            var glyph = Face.MapCodePoint(rune.Value);
            if (glyph == 0)
            {
                if (IsInvisible(rune))
                    continue;

                throw CreateMissingGlyphException(rune, nameof(text));
            }

            result.Add((byte)(glyph >> 8));
            result.Add((byte)glyph);
        }

        return [.. result];
    }

    // The checks of Encode, without its bytes
    internal override void ValidateText(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (Face.MapCodePoint(rune.Value) == 0 && !IsInvisible(rune))
                throw CreateMissingGlyphException(rune, nameof(text));
        }
    }

    internal override PdfReference GetReference(PdfDocument document) => Face.IsBitmapOnly ? GetColorUsage(document).GetFirstReference(document) : GetUsage(document).Reference;

    /// <summary>Gets what a document uses of the font, creating the font dictionary on first use.</summary>
    internal EmbeddedFontUsage GetUsage(PdfDocument document)
    {
        if (!document.EmbeddedFonts.TryGetValue(this, out var usage))
        {
            usage = new EmbeddedFontUsage(this, document.Objects.Add(new PdfDictionary())) { EmbedAllGlyphs = ForbidsSubsetting };
            document.EmbeddedFonts.Add(this, usage);
        }

        return usage;
    }

    /// <summary>Shapes a text: the glyphs from left to right, with the adjustments of their positions.</summary>
    /// <param name="text">The text.</param>
    /// <param name="rightToLeft">
    /// The direction of the whole text, when it is a part of a line whose directions are resolved, or
    /// <see langword="null"/> to resolve the directions of the text on its own, as a paragraph.
    /// </param>
    /// <remarks>The result is shared by the callers that shape the same text: it must not be modified.</remarks>
    /// <exception cref="ArgumentException">A character of the text has no glyph in the font.</exception>
    internal ShapedText Shape(string text, bool? rightToLeft = null)
    {
        if (text.Length > MaxCachedTextLength)
            return ShapeCore(text, rightToLeft);

        lock (_shapesLock)
        {
            if (_shapes.TryGet((text, rightToLeft), out var cached))
                return cached;
        }

        var shaped = ShapeCore(text, rightToLeft);
        lock (_shapesLock)
        {
            _shapes.Set((text, rightToLeft), shaped);
        }

        return shaped;
    }

    private ShapedText ShapeCore(string text, bool? rightToLeft)
    {
        if (text.Length == 0)
            return new ShapedText([], 0, [], NeedsActualText: false);

        // The buffer and what shaping computes from the font are kept for the next text: a thread that shapes a text
        // while another one does gets its own.
        var state = Interlocked.Exchange(ref _shapingState, value: null) ?? new ShapingState(new GlyphBuffer(Face.Data.Environment.Limits), new ShapingCache());
        try
        {
            return ShapeRuns(text, rightToLeft, state.Buffer, state.Cache);
        }
        finally
        {
            state.Cache.Trim();
            if (text.Length > MaxRetainedBufferTextLength)
            {
                state.Buffer = new GlyphBuffer(Face.Data.Environment.Limits);
            }

            Volatile.Write(ref _shapingState, state);
        }
    }

    // The runs of one script and one direction, from left to right
    private static ShapingRun[] SplitRuns(string text, bool? rightToLeft)
    {
        if (rightToLeft is null && UnicodeBidi.MayRequireBidi(text))
            return TextShaper.SplitRuns(text);

        var level = rightToLeft is true ? (byte)1 : (byte)0;
        ShapingRun? first = null;
        List<ShapingRun>? runs = null;
        foreach (var scriptRun in Unicode.EnumerateScriptRuns(text))
        {
            var run = new ShapingRun(scriptRun.Index, scriptRun.Length, scriptRun.Script, level);
            if (first is null)
            {
                first = run;
                continue;
            }

            runs ??= [first.Value];
            runs.Add(run);
        }

        if (runs is null)
            return first is null ? [] : [first.Value];

        if (rightToLeft is true)
        {
            runs.Reverse();
        }

        return [.. runs];
    }

    private ShapedText ShapeRuns(string text, bool? rightToLeft, GlyphBuffer buffer, ShapingCache cache)
    {
        ShapedGlyph[] glyphs = [];
        (int Glyph, string Text)[] mappings = [];
        var glyphCount = 0;
        var mappingCount = 0;
        var needsActualText = false;
        var pen = 0d;
        var previousEnd = 0d;
        foreach (var run in SplitRuns(text, rightToLeft))
        {
            var (start, length, script, _) = run;
            var isRightToLeft = run.IsRightToLeft;
            needsActualText |= isRightToLeft;
            buffer.Clear();
            TextShaper.AddText(buffer, text.AsSpan(start, length), start);
            TextShaper.Shape(buffer, Face, script, [], isRightToLeft, [], cache: cache);

            var info = buffer.Info;
            var positions = buffer.Positions;
            Array.Resize(ref glyphs, glyphCount + info.Length);
            Array.Resize(ref mappings, mappingCount + info.Length);
            var clusters = new ClusterReader(info, start + length);
            for (var i = 0; i < info.Length; i++)
            {
                var glyph = info[i].Glyph;
                var cluster = info[i].Cluster;
                var position = positions[i];
                if (glyph == 0)
                {
                    var rune = Rune.GetRuneAt(text, cluster);
                    if (!IsInvisible(rune))
                        throw CreateMissingGlyphException(rune, nameof(text));

                    // A character without glyph that is not shown: only its advance is kept
                    pen += position.XAdvance * _scale;
                    continue;
                }

                if (clusters.TryGetEnd(info, i, out var clusterEnd) && clusterEnd - cluster <= MaxMappedTextLength)
                {
                    mappings[mappingCount] = (glyph, GetClusterText(text, cluster, clusterEnd));
                    mappingCount++;
                }
                else
                {
                    needsActualText = true;
                }

                // The position of the glyph from the position after the previous glyph: TJ moves the next glyph by
                // minus the adjustment (9.4.3)
                var target = pen + (position.XOffset * _scale);
                glyphs[glyphCount] = new ShapedGlyph(glyph, Round(previousEnd - target), Round(position.YOffset * _scale));
                glyphCount++;
                previousEnd = target + GetWidth(glyph);
                pen += position.XAdvance * _scale;
            }
        }

        Array.Resize(ref glyphs, glyphCount);
        Array.Resize(ref mappings, mappingCount);
        return new ShapedText(glyphs, Round(previousEnd - pen), mappings, needsActualText);
    }

    // The clusters of one letter share their strings
    private static string GetClusterText(string text, int start, int end)
    {
        return end == start + 1 && text[start] < LetterTexts.Length
            ? LetterTexts[text[start]]
            : text[start..end];
    }

    /// <summary>
    /// Reads the end of the cluster of the glyphs of a run that are the only one of their cluster: the start of the next
    /// cluster in the text. The clusters of a shaped run are in the order of the text, or in the reverse one: those of a
    /// glyph and of its neighbors are enough. They are sorted otherwise.
    /// </summary>
    private readonly struct ClusterReader
    {
        private readonly int _end;
        private readonly bool _isDescending;
        private readonly int[]? _sorted;

        public ClusterReader(ReadOnlySpan<GlyphInfo> info, int end)
        {
            _end = end;
            var isAscending = true;
            _isDescending = true;
            for (var i = 1; i < info.Length; i++)
            {
                isAscending &= info[i].Cluster >= info[i - 1].Cluster;
                _isDescending &= info[i].Cluster <= info[i - 1].Cluster;
            }

            if (isAscending)
            {
                _isDescending = false;
            }
            else if (!_isDescending)
            {
                _sorted = new int[info.Length];
                for (var i = 0; i < info.Length; i++)
                {
                    _sorted[i] = info[i].Cluster;
                }

                Array.Sort(_sorted);
            }
        }

        /// <summary>Gets the end of the cluster of a glyph, or <see langword="false"/> when the cluster has several glyphs.</summary>
        public bool TryGetEnd(ReadOnlySpan<GlyphInfo> info, int index, out int end)
        {
            var cluster = info[index].Cluster;
            end = _end;
            if (_sorted is not null)
            {
                index = Array.BinarySearch(_sorted, cluster);
                if ((index > 0 && _sorted[index - 1] == cluster) || (index + 1 < _sorted.Length && _sorted[index + 1] == cluster))
                    return false;

                if (index + 1 < _sorted.Length)
                {
                    end = _sorted[index + 1];
                }

                return true;
            }

            if ((index > 0 && info[index - 1].Cluster == cluster) || (index + 1 < info.Length && info[index + 1].Cluster == cluster))
                return false;

            var next = _isDescending ? index - 1 : index + 1;
            if ((uint)next < (uint)info.Length)
            {
                end = info[next].Cluster;
            }

            return true;
        }
    }

    private protected override double GetTextWidthInGlyphUnits(string text)
    {
        if (text.Length > MaxCachedTextLength)
            return ComputeTextWidthInGlyphUnits(text);

        lock (_shapesLock)
        {
            if (_textWidths.TryGet(text, out var cached))
                return cached;
        }

        // A text with a character the font does not have throws: the error is not kept, every call throws it
        var width = ComputeTextWidthInGlyphUnits(text);
        lock (_shapesLock)
        {
            _textWidths.Set(text, width);
        }

        return width;
    }

    private double ComputeTextWidthInGlyphUnits(string text) => GetWidth(Shape(text));

    /// <summary>Gets the width of a shaped text, in glyph space units.</summary>
    internal double GetWidth(ShapedText shaped)
    {
        var width = -shaped.TrailingAdjustment;
        foreach (var glyph in shaped.Glyphs)
        {
            width += GetWidth(glyph.Glyph) - glyph.Adjustment;
        }

        return width;
    }

    /// <summary>
    /// Finds the text of each glyph of a run shaped elsewhere, from the characters of its text: a glyph shows the character
    /// the font maps to it, or the characters until the one of the next glyph (a ligature, a contextual form).
    /// </summary>
    /// <param name="glyphs">The glyphs, in the order they are painted.</param>
    /// <param name="text">The text, in logical order.</param>
    /// <param name="inOrder"><see langword="true"/> when the glyphs show the characters of the text in its order, so that the text can be extracted without a replacement text.</param>
    /// <returns>The text of the glyphs that show one cluster on their own; empty when the glyphs do not match the text.</returns>
    internal (int Glyph, string Text)[] MapGlyphs(ReadOnlySpan<int> glyphs, string text, out bool inOrder)
    {
        var runes = new List<string>(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            // A soft hyphen alone is the hyphen displayed at the end of a line (ISO 32000-1, 14.8.2.2.3)
            if (!IsInvisible(rune) || text is "\u00AD")
            {
                runes.Add(rune.ToString());
            }
            else if (HasColorGlyphs && runes.Count > 0 && IsEmojiSequenceCharacter(rune.Value))
            {
                // The emoji of a sequence is another one without them: they are read with the character they follow
                runes[^1] += rune.ToString();
            }
        }

        if (TryMapGlyphs(glyphs, runes, reversed: false, out var mappings))
        {
            // A glyph whose text is too long for the ToUnicode CMap needs the replacement text
            inOrder = mappings.Length == glyphs.Length;
            return mappings;
        }

        // Two emoji sequences that follow each other, each one a glyph no character maps to: one glyph for each grapheme
        if (HasColorGlyphs && TryMapGraphemes(glyphs, string.Concat(runes), out mappings))
        {
            inOrder = mappings.Length == glyphs.Length;
            return mappings;
        }

        // A right-to-left run: the glyphs are painted from the end of the text
        inOrder = false;
        runes.Reverse();
        return TryMapGlyphs(glyphs, runes, reversed: true, out mappings) ? mappings : [];
    }

    private static bool TryMapGraphemes(ReadOnlySpan<int> glyphs, string text, out (int Glyph, string Text)[] mappings)
    {
        mappings = [];
        if (PdfContentBuilder.HasDirection(text, rightToLeft: true) || new StringInfo(text).LengthInTextElements != glyphs.Length)
            return false;

        var result = new List<(int Glyph, string Text)>(glyphs.Length);
        var index = 0;
        for (var enumerator = StringInfo.GetTextElementEnumerator(text); enumerator.MoveNext(); index++)
        {
            var grapheme = enumerator.GetTextElement();
            if (grapheme.Length <= MaxMappedTextLength)
            {
                result.Add((glyphs[index], grapheme));
            }
        }

        mappings = [.. result];
        return true;
    }

    private bool TryMapGlyphs(ReadOnlySpan<int> glyphs, List<string> runes, bool reversed, out (int Glyph, string Text)[] mappings)
    {
        var result = new List<(int Glyph, string Text)>(glyphs.Length);
        var position = 0;
        for (var i = 0; i < glyphs.Length; i++)
        {
            if (position >= runes.Count)
            {
                mappings = [];
                return false;
            }

            int length;
            if (Face.MapCodePoint(char.ConvertToUtf32(runes[position], 0)) == glyphs[i])
            {
                length = 1;
            }
            else if (i == glyphs.Length - 1)
            {
                length = runes.Count - position;
            }
            else
            {
                // The characters until the first one the next glyph shows
                length = 1;
                while (position + length < runes.Count && Face.MapCodePoint(char.ConvertToUtf32(runes[position + length], 0)) != glyphs[i + 1])
                {
                    length++;
                }

                if (position + length == runes.Count)
                {
                    mappings = [];
                    return false;
                }
            }

            var range = runes.GetRange(position, length);
            if (reversed)
            {
                range.Reverse();
            }

            var value = string.Concat(range);
            if (value.Length <= MaxMappedTextLength)
            {
                result.Add((glyphs[i], value));
            }

            position += length;
        }

        if (position != runes.Count)
        {
            mappings = [];
            return false;
        }

        mappings = [.. result];
        return true;
    }

    /// <summary>Finds the text of each glyph of a run shaped elsewhere, see <see cref="MapGlyphs(ReadOnlySpan{int}, string, out bool)"/>.</summary>
    internal (int Glyph, string Text)[] MapGlyphs(ReadOnlySpan<ShapedGlyph> glyphs, string text, out bool inOrder)
    {
        if (TryMapCharacters(glyphs, text) is { } characters)
        {
            inOrder = true;
            return characters;
        }

        var identifiers = new int[glyphs.Length];
        for (var i = 0; i < identifiers.Length; i++)
        {
            identifiers[i] = glyphs[i].Glyph;
        }

        return MapGlyphs(identifiers, text, out inOrder);
    }

    /// <summary>Maps the glyphs of the most common texts: each one shows a character of the text, in its order.</summary>
    /// <returns>The text of the glyphs, the same as the general case finds; null when a glyph shows something else.</returns>
    private (int Glyph, string Text)[]? TryMapCharacters(ReadOnlySpan<ShapedGlyph> glyphs, string text)
    {
        if (!ShowsCharacters(glyphs, text))
            return null;

        var mappings = new (int Glyph, string Text)[glyphs.Length];
        for (var i = 0; i < mappings.Length; i++)
        {
            mappings[i] = (glyphs[i].Glyph, GetCharacterText(text[i]));
        }

        return mappings;
    }

    /// <summary>Indicates whether each glyph shows a character of a text, in its order.</summary>
    internal bool ShowsCharacters(ReadOnlySpan<ShapedGlyph> glyphs, string text)
    {
        if (glyphs.Length != text.Length)
            return false;

        for (var i = 0; i < text.Length; i++)
        {
            if (!Rune.TryCreate(text[i], out var rune) || Face.MapCodePoint(rune.Value) != glyphs[i].Glyph || IsInvisible(rune))
                return false;
        }

        return true;
    }

    internal static string GetCharacterText(char character)
    {
        // The threads that create the same string write equal ones, so the last write wins
        if (character < CharacterTexts.Length)
            return CharacterTexts[character] ??= character.ToString();

        return character.ToString();
    }

    internal static double Round(double value)
    {
        var rounded = Math.Round(value, 3, MidpointRounding.AwayFromZero);
        return Math.Abs(rounded) < Epsilon ? 0 : rounded;
    }

    /// <summary>Indicates whether a character is not shown, so that a font without its glyph can still show the text: controls and formatting characters.</summary>
    // The variation selectors the font has no glyph for are not shown, like the format characters: the cmap table maps the
    // sequences it supports (format 14)
    private static bool IsInvisible(Rune rune) => (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format && !IsPrependedConcatenationMark(rune.Value)) || FontFallback.IsVariationSelector(rune.Value);

    // The characters of the emoji sequences that are not shown (UTS #51, 1.4.9): the zero width joiner, the variation selectors
    // that choose between the text and the emoji presentation, and the tags of the flags of the subdivisions
    private static bool IsEmojiSequenceCharacter(int character) => character is 0x200D or 0xFE0E or 0xFE0F or (>= 0xE0020 and <= 0xE007F);

    // The format characters that are shown, around or before the digits that follow them, such as the Arabic number sign (the
    // Prepended_Concatenation_Mark property)
    private static bool IsPrependedConcatenationMark(int character) => character is (>= 0x0600 and <= 0x0605) or 0x06DD or 0x070F or 0x0890 or 0x0891 or 0x08E2 or 0x110BD or 0x110CD;

    internal override bool HasVariationSequences(string text)
    {
        var previous = -1;
        foreach (var rune in text.EnumerateRunes())
        {
            if (FontFallback.IsVariationSelector(rune.Value))
            {
                if (previous < 0 || Face.MapVariation(previous, rune.Value, out _) == CmapVariation.NotFound)
                    return false;
            }

            previous = rune.Value;
        }

        return previous >= 0;
    }

    private ArgumentException CreateMissingGlyphException(Rune rune, string parameterName)
    {
        return new ArgumentException($"The font '{PostScriptName}' has no glyph for the character U+{rune.Value:X4}", parameterName);
    }

    /// <summary>Gets the PostScript name of a face, or a name made of the letters and digits of its family and style.</summary>
    private static string CreatePostScriptName(FontFace face)
    {
        if (!string.IsNullOrEmpty(face.PostScriptName))
            return Sanitize(face.PostScriptName);

        var name = Sanitize(face.FamilyName);
        var style = Sanitize(face.SubfamilyName);
        if (name.Length == 0)
            return "Font";

        return style.Length == 0 ? name : name + "-" + style;
    }

    /// <summary>
    /// Creates the name of an instance of a variable font: the name of the font, then the value and the tag of each axis
    /// (Adobe Technical Note #5902), so that the instances of a font have distinct names. A long name ends with a hash of
    /// the coordinates instead.
    /// </summary>
    private static string CreateInstanceName(FontFace face)
    {
        var suffix = new StringBuilder();
        var coordinates = face.Instance!.UserCoordinates;
        for (var i = 0; i < coordinates.Length; i++)
        {
            var tag = face.Axes[i].Tag;
            suffix.Append('_').Append((coordinates[i] / 65536d).ToString("0.#####", CultureInfo.InvariantCulture));
            suffix.Append((char)(byte)(tag >> 24)).Append((char)(byte)(tag >> 16)).Append((char)(byte)(tag >> 8)).Append((char)(byte)tag);
        }

        const int MaxLength = 63;
        var name = CreatePostScriptName(face);
        var full = Sanitize(suffix.ToString(), int.MaxValue);
        if (name.Length + full.Length > MaxLength)
        {
            full = "-" + Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(full)).AsSpan(0, 8));
            name = name[..Math.Min(name.Length, MaxLength - full.Length)];
        }

        return name + full;
    }

    private static double GetItalicAngle(FontFace face)
    {
        if (face.Instance is { } instance)
        {
            var slant = ((uint)'s' << 24) | ((uint)'l' << 16) | ((uint)'n' << 8) | 't';
            for (var i = 0; i < face.Axes.Length; i++)
            {
                if (face.Axes[i].Tag == slant)
                    return instance.UserCoordinates[i] / 65536d;
            }
        }

        return face.ItalicAngle;
    }

    /// <summary>The storage the font shapes a text with, kept for the next text.</summary>
    private sealed class ShapingState(GlyphBuffer buffer, ShapingCache cache)
    {
        public GlyphBuffer Buffer { get; set; } = buffer;

        public ShapingCache Cache { get; } = cache;
    }

    private static string Sanitize(string value, int maxLength = 63)
    {
        var builder = new StringBuilder(Math.Min(value.Length, maxLength));
        foreach (var c in value)
        {
            if (builder.Length < maxLength && c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_' or '.')
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>Finds whether a glyph has an outline.</summary>
    private sealed class OutlineDetector : OutlineSink
    {
        public bool HasOutline { get; private set; }

        public override void MoveTo(double x, double y) => HasOutline = true;

        public override void LineTo(double x, double y) => HasOutline = true;

        public override void QuadraticTo(double controlX, double controlY, double x, double y) => HasOutline = true;

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y) => HasOutline = true;

        public override void Close()
        {
        }
    }
}
