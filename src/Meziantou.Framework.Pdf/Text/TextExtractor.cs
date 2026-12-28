using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>
/// Extracts the text of a page: runs the text operators of its content (ISO 32000-2, 9.4) and of its form XObjects,
/// places each glyph with the text and graphics matrices, then joins the glyphs into lines in the order of the content.
/// </summary>
internal sealed partial class TextExtractor : IDisposable
{
    private const int MaxFormDepth = 16;

    // The work a page may do, in units: four bytes of content parsed, an operator, a glyph or an element of a TJ array.
    // A form can paint other forms several times each, so the work grows with the product of the counts of each level,
    // not with the size of the file.
    private const long MaxOperations = 200_000_000;

    // The glyphs are kept until the text is built: their count bounds the memory, apart from the work
    private const int MaxGlyphs = 4_000_000;

    // The characters of the texts of the glyphs, replacement texts included: a text painted many times by forms is
    // counted each time
    private const long MaxTextLength = 32_000_000;

    // The narrowest gap that is a space, in ems
    private const double SpaceWidth = 0.15;

    // How far from the edges of two letters a mark is between them, as a fraction of the font size
    private const double MarkEdgeTolerance = 0.02;

    private readonly PooledList<TextGlyph> _glyphs = new();

    // What the glyphs of the same strings share: the consecutive strings of a line share it too
    private readonly PooledList<GlyphRun> _runs = new();

    // The next glyph is placed by an operator (Td, Tm, cm...), not where the previous one ends
    private bool _isPlaced = true;

    // The boxes of the glyphs, when the positions are extracted
    private readonly PooledList<PdfRectangle>? _bounds;
    private readonly Dictionary<PdfStream, byte[]?> _formData = new(ReferenceEqualityComparer.Instance);
    private long _operations;
    private long _textLength;

    // The index of the operator of the content of the page being run: the glyphs of a form get the index of its Do
    private int _operationIndex = -1;
    private readonly Dictionary<PdfString, string> _actualTexts = new(ReferenceEqualityComparer.Instance);

    // The replacement text of the marked-content sequence being read (14.9.4): its glyphs are replaced by it
    private string? _actualText;
    private int _actualTextStart;
    private int _actualTextRunStart;

    // The last glyph of the replacement text being read, until a TJ adjustment moves the pen back over it
    private GlyphAdvance? _lastGlyph;
    private readonly TextDecoderCache _decoders;
    private readonly bool _expandLigatures;
    private readonly bool _layoutOrder;
    private readonly HashSet<PdfStream> _activeForms = new(ReferenceEqualityComparer.Instance);

    // The decoders of the fonts the page uses. The objects of the document do not change while a page is read, so the
    // cache of the document, which checks that a font has not changed since it was decoded, is asked once for each font
    private readonly Dictionary<PdfDictionary, PdfFontDecoder> _fonts = new(ReferenceEqualityComparer.Instance);
    private int _generation;

    // The items of the line being built, reused from a line to the next
    private readonly List<(int Index, string Text)> _lineItems = [];

    // The glyphs and the words of the line AppendLine makes, and the glyphs of its current word
    private readonly List<PdfTextGlyph> _lineGlyphs = [];
    private readonly List<PdfTextWord> _lineWords = [];
    private readonly List<PdfTextGlyph> _wordGlyphs = [];

    // The cosine and sine of the angle of the last glyph GetOffset measured from
    private bool _hasDirection;
    private long _directionAngleBits;
    private double _directionCos;
    private double _directionSin;

    private TextExtractor(TextDecoderCache decoders, PdfTextExtractionOptions options, bool withBounds)
    {
        _decoders = decoders;
        _expandLigatures = options.ExpandLigatures;
        _layoutOrder = options.ReadingOrder is PdfTextReadingOrder.Layout;
        _bounds = withBounds || _layoutOrder ? new() : null;
    }

    public void Dispose()
    {
        _glyphs.Dispose();
        _runs.Dispose();
        _bounds?.Dispose();
    }

    public static string Extract(PdfPage page, PdfTextExtractionOptions options)
    {
        if (options.ReadingOrder is PdfTextReadingOrder.Layout)
            return ExtractLayout(page, options).Text;

        using var extractor = new TextExtractor(page.Document.TextDecoders, options, withBounds: false);
        extractor.RunPage(page);
        return extractor.BuildText(layout: false).Text;
    }

    /// <summary>Extracts the text of a page with its positions.</summary>
    /// <param name="page">The page.</param>
    /// <param name="options">The options.</param>
    /// <param name="content">The decoded content of the page, when the caller has it.</param>
    public static PdfTextLayout ExtractLayout(PdfPage page, PdfTextExtractionOptions options, byte[]? content = null)
    {
        using var extractor = new TextExtractor(page.Document.TextDecoders, options, withBounds: true);
        extractor.RunPage(page, content);
        var (text, lines) = extractor.BuildText(layout: true);
        if (extractor._layoutOrder)
            return extractor.OrderByLayout(lines!, page.Rotation);

        return new PdfTextLayout(text, lines!, lines!.Count > 0 ? [new PdfTextBlock(lines)] : []);
    }

    /// <summary>Reads the glyphs of a page with their positions, in the order of the content, without making an object for each of them.</summary>
    /// <returns>The extractor, whose lines are read with <see cref="ReadLines"/>. It must be disposed.</returns>
    public static TextExtractor Load(PdfPage page, PdfTextExtractionOptions options)
    {
        var extractor = new TextExtractor(page.Document.TextDecoders, options, withBounds: true);
        try
        {
            extractor.RunPage(page);
        }
        catch
        {
            extractor.Dispose();
            throw;
        }

        return extractor;
    }

    /// <summary>Gets the count of the glyphs, including those without text.</summary>
    public int GlyphCount => _glyphs.Count;

    /// <summary>Calls a method for each line of the text: its text, and its glyphs in the order of the text, with their indexes (-1 for a space between two glyphs). The list of the glyphs is reused.</summary>
    public void ReadLines(Action<string, List<(int Index, string Text)>> readLine) => BuildText(layout: false, readLine);

    /// <summary>Indicates whether the position of a glyph is made of finite numbers.</summary>
    public bool IsFinite(int index)
    {
        ref readonly var glyph = ref _glyphs.AsSpan()[index];
        ref readonly var box = ref _bounds!.AsSpan()[index];
        return double.IsFinite(glyph.X) && double.IsFinite(glyph.Y) && double.IsFinite(glyph.EndX) && double.IsFinite(glyph.EndY)
            && double.IsFinite(box.Left) && double.IsFinite(box.Right) && double.IsFinite(box.Bottom) && double.IsFinite(box.Top)
            && double.IsFinite(box.Width) && double.IsFinite(box.Height) && double.IsFinite(GetDegrees(_runs.AsSpan()[glyph.Run]));
    }

    /// <summary>Creates the public object of a glyph.</summary>
    /// <param name="index">The index of the glyph.</param>
    /// <param name="text">Its text in its line, which can be mirrored.</param>
    public PdfTextGlyph CreateGlyph(int index, string text)
    {
        ref readonly var glyph = ref _glyphs.AsSpan()[index];
        ref readonly var run = ref _runs.AsSpan()[glyph.Run];
        return new PdfTextGlyph(text, new PdfPoint(glyph.X, glyph.Y), new PdfPoint(glyph.EndX, glyph.EndY), _bounds!.AsSpan()[index], run.Size, run.Font?.FontName, GetDegrees(run), run.Font?.IsVertical ?? false) { OperationIndex = run.Operation, IsWidthKnown = run.Font is not { IsVertical: false } font || font.IsWidthKnown(0) };
    }

    private static double GetDegrees(in GlyphRun run) => run.Angle * 180 / Math.PI;

    /// <summary>Counts the glyphs of a page whose font gives no text, such as the codes of a font without encoding information.</summary>
    public static int CountGlyphsWithoutText(PdfPage page)
    {
        using var extractor = new TextExtractor(page.Document.TextDecoders, PdfTextExtractionOptions.Default, withBounds: false);
        extractor.RunPage(page);
        var count = 0;
        foreach (var glyph in extractor._glyphs.AsSpan())
        {
            if (glyph.Text is null)
            {
                count++;
            }
        }

        return count;
    }

    private void RunPage(PdfPage page, byte[]? content = null)
    {
        // The fonts a document that is being built embeds are written when it is saved: their ToUnicode CMaps are written now
        page.Document.WriteEmbeddedFonts();

        // The content streams of a page are one content: an operator and its operands may be in two streams (7.8.2)
        content ??= page.ReadContent(skipUndecodable: true);

        // The pages of a document have similar counts of glyphs: the list starts with the room the largest one needed
        var capacity = _decoders.GlyphCapacityHint;
        _glyphs.EnsureCapacity(capacity);
        _bounds?.EnsureCapacity(capacity);

        var state = new TextGraphicsState();
        Run(content, page.Resources, ref state, depth: 0);
        _decoders.RecordGlyphCount(_glyphs.Count);
    }

    private void Run(ReadOnlyMemory<byte> content, PdfDictionary? resources, ref TextGraphicsState state, int depth)
    {
        Charge((content.Length / 4) + 1);
        var reader = new ContentStreamReader(content);
        var stack = new Stack<TextGraphicsState>();

        // The marked-content sequences of this content, and the one that has the replacement text
        var markedContentDepth = 0;
        var actualTextDepth = -1;
        while (reader.TryRead(out var name))
        {
            Charge(1);
            if (depth == 0)
            {
                _operationIndex++;
            }

            var operands = reader.Operands;
            switch (name)
            {
                case "q":
                    stack.Push(state);
                    break;
                case "Q":
                    if (stack.Count > 0)
                    {
                        state = stack.Pop();
                        _isPlaced = true;
                    }

                    break;
                case "cm" when operands.Length >= 6:
                    state.Ctm = ReadMatrix(operands) * state.Ctm;
                    _isPlaced = true;
                    break;
                case "gs" when operands.Length >= 1 && reader.TryGetName(operands[^1], out var stateName):
                    // The font of a graphics state is set as Tf does (8.4.5)
                    if (resources?.Get<PdfDictionary>(PdfNames.ExtGState)?.Get<PdfDictionary>(stateName) is { } parameters && ExtGStateFont.TryGet(parameters, out var stateFont, out var stateFontSize))
                    {
                        state.FontSize = stateFontSize;
                        state.Font = GetDecoder(stateFont);
                    }

                    break;
                case "BT":
                    state.TextMatrix = PdfMatrix.Identity;
                    state.LineMatrix = PdfMatrix.Identity;
                    _isPlaced = true;
                    break;
                case "Tc" when operands.Length >= 1:
                    state.CharacterSpacing = Number(operands, 0);
                    break;
                case "Tw" when operands.Length >= 1:
                    state.WordSpacing = Number(operands, 0);
                    break;
                case "Tz" when operands.Length >= 1:
                    state.HorizontalScaling = Number(operands, 0) / 100;
                    break;
                case "TL" when operands.Length >= 1:
                    state.Leading = Number(operands, 0);
                    break;
                case "Ts" when operands.Length >= 1:
                    state.Rise = Number(operands, 0);
                    break;
                case "Tf" when operands.Length >= 2:
                    state.FontSize = Number(operands, 1);
                    state.Font = reader.TryGetName(operands[0], out var fontName) ? GetDecoder(resources, fontName) : null;
                    break;
                case "Td" when operands.Length >= 2:
                    MoveText(ref state, Number(operands, 0), Number(operands, 1));
                    break;
                case "TD" when operands.Length >= 2:
                    state.Leading = -Number(operands, 1);
                    MoveText(ref state, Number(operands, 0), Number(operands, 1));
                    break;
                case "Tm" when operands.Length >= 6:
                    state.TextMatrix = ReadMatrix(operands);
                    state.LineMatrix = state.TextMatrix;
                    _isPlaced = true;
                    break;
                case "T*":
                    MoveText(ref state, 0, -state.Leading);
                    break;
                case "Tj" when operands.Length >= 1 && reader.TryGetString(operands[^1], out var text):
                    ShowText(ref state, text);
                    break;
                case "'" when operands.Length >= 1 && reader.TryGetString(operands[^1], out var text):
                    MoveText(ref state, 0, -state.Leading);
                    ShowText(ref state, text);
                    break;
                case "\"" when operands.Length >= 3 && reader.TryGetString(operands[^1], out var text):
                    state.WordSpacing = Number(operands, 0);
                    state.CharacterSpacing = Number(operands, 1);
                    MoveText(ref state, 0, -state.Leading);
                    ShowText(ref state, text);
                    break;
                case "TJ" when operands.Length >= 1 && reader.TryGetArray(operands[^1], out var array):
                    // Whether the array has shown a glyph: the numbers after it move the pen from the end of that glyph
                    var afterText = false;
                    for (var i = 0; i < array.Count; i++)
                    {
                        Charge(1);
                        var item = array[i];
                        if (reader.TryGetString(item, out var segment))
                        {
                            ShowText(ref state, segment);
                            afterText |= !segment.IsEmpty;
                        }
                        else if (item.TryGetNumber(out var adjustment))
                        {
                            // A number moves the next glyph by thousandths of the font size, against the writing direction (9.4.3)
                            var offset = -adjustment / 1000 * state.FontSize;
                            var (offsetX, offsetY) = (state.Font?.IsVertical ?? false) ? (0d, offset) : (offset * state.HorizontalScaling, 0d);
                            if (afterText)
                            {
                                ShortenLastGlyph(offsetX, offsetY);
                            }

                            Advance(ref state, offsetX, offsetY);
                        }
                    }

                    break;
                case "BMC":
                    markedContentDepth++;
                    break;
                case "BDC":
                    markedContentDepth++;
                    if (_actualText is null && GetActualText(resources, reader, operands) is { } actualText)
                    {
                        _actualText = actualText;
                        _actualTextStart = _glyphs.Count;
                        _actualTextRunStart = _runs.Count;
                        _lastGlyph = null;
                        actualTextDepth = markedContentDepth;
                    }

                    break;
                case "EMC" when markedContentDepth > 0:
                    if (markedContentDepth == actualTextDepth)
                    {
                        EndActualText(ref state);
                        actualTextDepth = -1;
                    }

                    markedContentDepth--;
                    break;
                case "Do" when operands.Length >= 1 && reader.TryGetName(operands[^1], out var xobjectName) && depth < MaxFormDepth:
                    _isPlaced = true;
                    RunForm(resources, xobjectName, state, depth);
                    _isPlaced = true;
                    break;
            }
        }

        // A sequence the content does not end ends with it
        if (actualTextDepth >= 0)
        {
            EndActualText(ref state);
        }
    }

    /// <summary>Gets the replacement text of the property list of a <c>BDC</c> operator: inline, or a resource (14.6.2).</summary>
    private string? GetActualText(PdfDictionary? resources, ContentStreamReader reader, ReadOnlySpan<ContentOperand> operands)
    {
        PdfDictionary? properties = null;
        if (operands.Length >= 2)
        {
            if (operands[^1].Object is PdfDictionary dictionary)
            {
                properties = dictionary;
            }
            else if (reader.TryGetName(operands[^1], out var name))
            {
                properties = resources?.Get<PdfDictionary>(PdfNames.Properties)?.Get<PdfDictionary>(name);
            }
        }

        if (properties?.GetResolved(PdfNames.ActualText) is not PdfString text)
            return null;

        // A form painted several times decodes its replacement texts once
        if (!_actualTexts.TryGetValue(text, out var value))
        {
            value = ExpandLigatures(text.ToText())!;
            _actualTexts[text] = value;
        }

        return value;
    }

    /// <summary>Replaces the glyphs of the sequence that has a replacement text by the text, from the start of the first glyph to the end of the last one.</summary>
    private void EndActualText(ref TextGraphicsState state)
    {
        var text = _actualText;
        _actualText = null;
        if (_glyphs.Count > _actualTextStart)
        {
            var run = GetReplacementRun(_glyphs.AsSpan()[_actualTextStart..]);
            var first = _glyphs[_actualTextStart];
            var last = _glyphs[_glyphs.Count - 1];
            var bounds = _bounds is null ? default : Union(_bounds.AsSpan()[_actualTextStart..]);
            _glyphs.RemoveFrom(_actualTextStart);
            _bounds?.RemoveFrom(_actualTextStart);
            _runs.RemoveFrom(_actualTextRunStart);
            var runIndex = -1;
            AddGlyph(new TextGlyph(text, first.X, first.Y, last.EndX, last.EndY, first.IsPlaced, HasWordSpacing: false), run, ref runIndex, bounds);
            return;
        }

        // No glyph: the text is at the current point
        var matrix = state.TextMatrix * state.Ctm;
        var (x, y) = matrix.Transform(0, state.Rise);
        var (sizeX, sizeY) = matrix.TransformVector(0, state.FontSize);
        var (directionX, directionY) = matrix.TransformVector(1, 0);
        var size = Math.Sqrt((sizeX * sizeX) + (sizeY * sizeY)) * (state.Font?.EmSize ?? 1);
        var emptyRunIndex = -1;
        AddGlyph(new TextGlyph(text, x, y, x, y, _isPlaced, HasWordSpacing: false), new GlyphRun(size, size, Math.Atan2(directionY, directionX), CharacterSpacing: 0, WordSpacing: 0, state.Font, _operationIndex) { IsReplacement = true }, ref emptyRunIndex, new PdfRectangle(x, y, x, y));
    }

    /// <summary>
    /// Gets the run of a replacement text from the glyphs it replaces. The first glyph is not always the leftmost one, nor
    /// the last glyph the rightmost one (a vowel point painted over its letter, before or after it): the run has the extent
    /// of the glyphs along the baseline, from which the gaps with the other glyphs are measured.
    /// </summary>
    private GlyphRun GetReplacementRun(ReadOnlySpan<TextGlyph> glyphs)
    {
        ref readonly var first = ref glyphs[0];
        ref readonly var last = ref glyphs[^1];
        var run = _runs[first.Run];
        var spacing = GetSpacing(last);
        if (_lastGlyph is { } shown && shown.Index == _glyphs.Count - 1)
        {
            // The adjustments that shortened the glyph cancel its spacing first
            var (cancelledX, cancelledY) = (shown.EndX - last.EndX, shown.EndY - last.EndY);
            spacing = Math.Max(0, spacing - Math.Sqrt((cancelledX * cancelledX) + (cancelledY * cancelledY)));
        }

        var (sin, cos) = Math.SinCos(run.Angle);
        var firstOrigin = Along(first.X, first.Y);
        var firstAcross = Across(first.X, first.Y);
        var lastEnd = Along(last.EndX, last.EndY) - spacing;
        var lastAcross = Across(last.EndX, last.EndY);
        var start = Math.Min(firstOrigin, lastEnd);
        var end = Math.Max(firstOrigin, lastEnd);
        if (Math.Abs(firstAcross - lastAcross) > run.Size * 0.5)
        {
            // A replacement text on several lines: the extent of its first line for its start, of its last line for its end
            (start, end) = (firstOrigin, lastEnd);
        }

        foreach (ref readonly var glyph in glyphs)
        {
            var origin = Along(glyph.X, glyph.Y);
            var glyphEnd = Along(glyph.EndX, glyph.EndY) - GetSpacing(glyph);
            var across = Across(glyph.X, glyph.Y);
            if (Math.Abs(across - firstAcross) <= run.Size * 0.5)
            {
                start = Math.Min(start, Math.Min(origin, glyphEnd));
            }

            if (Math.Abs(across - lastAcross) <= run.Size * 0.5)
            {
                end = Math.Max(end, Math.Max(origin, glyphEnd));
            }
        }

        // The differences of the largest coordinates can overflow
        var before = firstOrigin - start;
        var after = end - lastEnd;
        return run with { CharacterSpacing = spacing, WordSpacing = 0, ExtentBefore = double.IsFinite(before) ? before : 0, ExtentAfter = double.IsFinite(after) ? after : 0, IsReplacement = true };

        double Along(double x, double y) => (x * cos) + (y * sin);
        double Across(double x, double y) => (y * cos) - (x * sin);
    }

    private void RunForm(PdfDictionary? resources, PdfName name, TextGraphicsState state, int depth)
    {
        if (resources?.Get<PdfDictionary>(PdfNames.XObject)?.Get<PdfStream>(name) is not { } form || form.Dictionary.GetName(PdfNames.Subtype) != PdfNames.Form || !_activeForms.Add(form))
            return;

        try
        {
            if (form.Dictionary.Get<PdfArray>(PdfNames.Matrix) is { Count: 6 } matrix)
            {
                state.Ctm = new PdfMatrix(matrix.GetNumber(0), matrix.GetNumber(1), matrix.GetNumber(2), matrix.GetNumber(3), matrix.GetNumber(4), matrix.GetNumber(5)) * state.Ctm;
            }

            if (!_formData.TryGetValue(form, out var data))
            {
                try
                {
                    data = form.GetDecodedData();
                }
                catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException)
                {
                    data = null;
                }

                _formData[form] = data;
            }

            if (data is null)
                return;

            Run(data, form.Dictionary.Get<PdfDictionary>(PdfNames.Resources) ?? resources, ref state, depth + 1);
        }
        finally
        {
            _activeForms.Remove(form);
        }
    }

    private PdfFontDecoder? GetDecoder(PdfDictionary? resources, PdfName name)
    {
        return resources?.Get<PdfDictionary>(PdfNames.Font)?.Get<PdfDictionary>(name) is { } font ? GetDecoder(font) : null;
    }

    private PdfFontDecoder GetDecoder(PdfDictionary font)
    {
        if (!_fonts.TryGetValue(font, out var decoder))
        {
            decoder = _decoders.Get(font, out var weight);
            Charge(weight);

            // The fonts of the page take too much memory: only the last ones are kept
            if (_generation != _decoders.Generation)
            {
                _generation = _decoders.Generation;
                _fonts.Clear();
            }

            _fonts.Add(font, decoder);
        }

        return decoder;
    }

    /// <summary>
    /// Shows the glyphs of a string (9.4.4): each glyph is painted at the origin of text space transformed by the text
    /// rendering matrix, then the text matrix moves by its displacement. The matrix from text space to user space and the
    /// vectors of the text state do not change within a string: they are computed once, and the displacements are added
    /// up in text space.
    /// </summary>
    private void ShowText(ref TextGraphicsState state, ReadOnlySpan<byte> bytes)
    {
        var font = state.Font;
        if (font is null)
            return;

        var matrix = state.TextMatrix * state.Ctm;
        var vertical = font.IsVertical;
        var (upX, upY) = matrix.TransformVector(0, state.FontSize);
        var size = Math.Sqrt((upX * upX) + (upY * upY)) * font.EmSize;

        // The direction of the writing: a negative font size or horizontal scaling turns the displacements of the glyphs
        // back. Adding 0 makes a negative zero positive: the angle of a direction to the left is always 180 degrees
        var (directionX, directionY) = vertical ? matrix.TransformVector(0, state.FontSize < 0 ? 1 : -1) : matrix.TransformVector(state.FontSize * state.HorizontalScaling < 0 ? -1 : 1, 0);
        var angle = Math.Atan2(directionY + 0d, directionX);

        // The spacing along the writing direction, and the em that the spaces are a fraction of: the gaps of a text that is
        // condensed (a horizontal scaling, or a matrix that scales more along the baseline than across it) are too
        var unit = Math.Sqrt((directionX * directionX) + (directionY * directionY));
        var spacingScale = unit * (vertical ? (state.FontSize < 0 ? 1 : -1) : Math.Abs(state.HorizontalScaling) * (state.FontSize < 0 ? -1 : 1));
        var spaceSize = vertical || state.HorizontalScaling == 0 ? size : Math.Min(size, unit * Math.Abs(state.FontSize * state.HorizontalScaling) * font.EmSize);
        var run = new GlyphRun(size, spaceSize, angle, state.CharacterSpacing * spacingScale, state.WordSpacing * spacingScale, font, _operationIndex);
        var runIndex = -1;

        // The vector across the writing direction the box of a glyph spans: up for horizontal writing, right for vertical writing
        var (acrossX, acrossY) = vertical ? matrix.TransformVector(state.FontSize * state.HorizontalScaling, 0) : (upX, upY);
        var x = 0d;
        var y = 0d;
        while (bytes.Length > 0)
        {
            Charge(1);
            var (code, length) = font.ReadCode(bytes);
            bytes = bytes[Math.Max(1, length)..];

            // The word spacing applies to the single-byte code 32 (9.3.3)
            var hasWordSpacing = length == 1 && code == 32;
            var spacing = state.CharacterSpacing + (hasWordSpacing ? state.WordSpacing : 0);
            double advanceX;
            double advanceY;
            double low;
            double high;
            if (vertical)
            {
                // The vertical displacement (negative downward) and the position vector of the CIDFont (9.7.4.3): the
                // glyph is centered on the vertical origin, the spacing is added to the vertical displacement (9.4.4)
                var (verticalAdvance, originX, _) = font.GetVerticalMetrics(code);
                advanceX = 0;
                advanceY = (verticalAdvance * state.FontSize) + spacing;
                low = -originX;
                high = font.GetWidth(code) - originX;
            }
            else
            {
                advanceX = ((font.GetWidth(code) * state.FontSize) + spacing) * state.HorizontalScaling;
                advanceY = 0;
                low = font.Descent;
                high = font.Ascent;
            }

            var (startX, startY) = matrix.Transform(x, y + state.Rise);
            var (endX, endY) = matrix.Transform(x + advanceX, y + advanceY);
            var count = _glyphs.Count;

            // A glyph that is not on the page is not kept: its text, which is not counted, is not made
            if (double.IsFinite(startX) && double.IsFinite(startY) && double.IsFinite(endX) && double.IsFinite(endY))
            {
                var glyph = new TextGlyph(ExpandLigatures(font.GetText(code)), startX, startY, endX, endY, _isPlaced, hasWordSpacing);
                if (_bounds is null)
                {
                    AddGlyph(glyph, run, ref runIndex, default);
                }
                else
                {
                    // The box: from the origin to the end of the glyph, raised by the text rise, and across the writing direction
                    var (advanceVectorX, advanceVectorY) = matrix.TransformVector(advanceX, advanceY);
                    AddGlyph(glyph, run, ref runIndex, GetBounds(startX, startY, advanceVectorX, advanceVectorY, acrossX, acrossY, low, high));
                }

                _isPlaced = false;
            }

            _lastGlyph = _actualText is not null && _glyphs.Count > count ? new GlyphAdvance(count, startX, startY, endX, endY, matrix, advanceX, advanceY, acrossX, acrossY, low, high, OffsetX: 0, OffsetY: 0) : null;

            x += advanceX;
            y += advanceY;
        }

        state.TextMatrix = PdfMatrix.CreateTranslation(x, y) * state.TextMatrix;
    }

    /// <summary>
    /// Shortens the advance of the last glyph of a replacement text by the TJ adjustments that move the pen back over it, so
    /// that the replacement text ends where the glyphs it replaces end: a glyph whose advance the adjustments cancel (the
    /// glyph of zero advance a font shapes for a variation selector) does not widen it.
    /// </summary>
    private void ShortenLastGlyph(double offsetX, double offsetY)
    {
        if (_lastGlyph is not { } last || _actualText is null || last.Index != _glyphs.Count - 1 || last.Index < _actualTextStart)
            return;

        // The adjustments since the glyph add up: one that moves the pen away and one that moves it back cancel each other
        last = last with { OffsetX = last.OffsetX + offsetX, OffsetY = last.OffsetY + offsetY };
        _lastGlyph = last;
        var advanceX = Shorten(last.AdvanceX, last.OffsetX);
        var advanceY = Shorten(last.AdvanceY, last.OffsetY);

        // The end moves back by the part of the advance that the adjustments cancel. Subtracting the two advances first
        // keeps the end finite when the end of the full advance is
        var (fullX, fullY) = last.Matrix.TransformVector(last.AdvanceX, last.AdvanceY);
        var (vectorX, vectorY) = last.Matrix.TransformVector(advanceX, advanceY);
        var endX = last.EndX - (fullX - vectorX);
        var endY = last.EndY - (fullY - vectorY);
        if (!double.IsFinite(endX) || !double.IsFinite(endY) || !double.IsFinite(vectorX) || !double.IsFinite(vectorY))
            return;

        var glyph = _glyphs[last.Index];
        _glyphs[last.Index] = glyph with { EndX = endX, EndY = endY };
        if (_bounds is not null)
        {
            _bounds[last.Index] = GetBounds(last.StartX, last.StartY, vectorX, vectorY, last.AcrossX, last.AcrossY, last.Low, last.High);
        }

        // An adjustment against the advance shortens it, down to nothing; one along the advance is a gap after the glyph
        static double Shorten(double advance, double offset)
        {
            return advance switch
            {
                > 0 when offset < 0 => Math.Max(0, advance + offset),
                < 0 when offset > 0 => Math.Min(0, advance + offset),
                _ => advance,
            };
        }
    }

    internal static PdfRectangle GetBounds(double x, double y, double advanceX, double advanceY, double acrossX, double acrossY, double low, double high)
    {
        var x1 = x + (acrossX * low);
        var y1 = y + (acrossY * low);
        var x2 = x + (acrossX * high);
        var y2 = y + (acrossY * high);
        var left = Math.Min(Math.Min(x1, x2), Math.Min(x1, x2) + advanceX);
        var right = Math.Max(Math.Max(x1, x2), Math.Max(x1, x2) + advanceX);
        var bottom = Math.Min(Math.Min(y1, y2), Math.Min(y1, y2) + advanceY);
        var top = Math.Max(Math.Max(y1, y2), Math.Max(y1, y2) + advanceY);
        return new PdfRectangle(left, bottom, right, top);
    }

    private static PdfRectangle Union(ReadOnlySpan<PdfRectangle> rectangles)
    {
        var (left, bottom, right, top) = (rectangles[0].Left, rectangles[0].Bottom, rectangles[0].Right, rectangles[0].Top);
        foreach (var rectangle in rectangles[1..])
        {
            left = Math.Min(left, rectangle.Left);
            bottom = Math.Min(bottom, rectangle.Bottom);
            right = Math.Max(right, rectangle.Right);
            top = Math.Max(top, rectangle.Top);
        }

        return new PdfRectangle(left, bottom, right, top);
    }

    /// <summary>Replaces the Latin ligatures of the Alphabetic Presentation Forms block by their letters, when the options ask for it.</summary>
    private string? ExpandLigatures(string? text)
    {
        if (!_expandLigatures || text is null || text.AsSpan().IndexOfAnyInRange('ﬀ', 'ﬆ') < 0)
            return text;

        var builder = new StringBuilder(text.Length + 4);
        foreach (var c in text)
        {
            builder.Append(c switch
            {
                'ﬀ' => "ff",
                'ﬁ' => "fi",
                'ﬂ' => "fl",
                'ﬃ' => "ffi",
                'ﬄ' => "ffl",
                'ﬅ' => "ſt",
                'ﬆ' => "st",
                _ => null,
            } ?? c.ToString());
        }

        return builder.ToString();
    }

    /// <summary>Adds a glyph.</summary>
    /// <param name="glyph">The glyph.</param>
    /// <param name="run">The run of the glyph.</param>
    /// <param name="runIndex">The index of the run, or -1 until its first glyph is added: the run is looked for once for the glyphs of a string.</param>
    /// <param name="bounds">The box of the glyph.</param>
    private void AddGlyph(TextGlyph glyph, in GlyphRun run, ref int runIndex, PdfRectangle bounds)
    {
        // A glyph at an infinite position or of an infinite size (a huge font size or matrix overflows the coordinates) is
        // not on the page: the comparisons of its position with the other glyphs would join every glyph of the page in one line
        if (!double.IsFinite(glyph.X) || !double.IsFinite(glyph.Y) || !double.IsFinite(glyph.EndX) || !double.IsFinite(glyph.EndY) || !double.IsFinite(run.Size) || !double.IsFinite(run.Angle)
            || !double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Bottom) || !double.IsFinite(bounds.Right) || !double.IsFinite(bounds.Top))
            return;

        if (_glyphs.Count >= MaxGlyphs)
            throw new PdfResourceLimitException($"The content of the page shows more than {MaxGlyphs} glyphs");

        _textLength += glyph.Text?.Length ?? 0;
        if (_textLength > MaxTextLength)
            throw new PdfResourceLimitException($"The text of the page is longer than {MaxTextLength} characters");

        if (runIndex < 0)
        {
            runIndex = GetRunIndex(run);
        }

        glyph.Run = runIndex;
        _glyphs.Add(glyph);
        _bounds?.Add(bounds);
    }

    /// <summary>Gets the index of a run: the last one when it is the same, such as the strings of a TJ array.</summary>
    private int GetRunIndex(in GlyphRun run)
    {
        if (_runs.Count == 0 || !_runs.AsSpan()[^1].Equals(run))
        {
            _runs.Add(run);
        }

        return _runs.Count - 1;
    }

    /// <summary>Gets the spacing after a glyph, along the writing direction: 0 when it moves the next glyph over this one.</summary>
    private double GetSpacing(in TextGlyph glyph)
    {
        ref readonly var run = ref _runs.AsSpan()[glyph.Run];
        var spacing = glyph.HasWordSpacing ? run.CharacterSpacing + run.WordSpacing : run.CharacterSpacing;
        return spacing > 0 && double.IsFinite(spacing) ? spacing : 0;
    }

    private void Charge(long count)
    {
        _operations += count;
        if (_operations > MaxOperations)
            throw new PdfResourceLimitException($"The content of the page runs more than {MaxOperations} operators and glyphs");
    }

    private static void Advance(ref TextGraphicsState state, double x, double y) => state.TextMatrix = PdfMatrix.CreateTranslation(x, y) * state.TextMatrix;

    private void MoveText(ref TextGraphicsState state, double x, double y)
    {
        _isPlaced = true;
        state.LineMatrix = PdfMatrix.CreateTranslation(x, y) * state.LineMatrix;
        state.TextMatrix = state.LineMatrix;
    }

    private static PdfMatrix ReadMatrix(ReadOnlySpan<ContentOperand> operands)
    {
        var start = operands.Length - 6;
        return new PdfMatrix(Number(operands, start), Number(operands, start + 1), Number(operands, start + 2), Number(operands, start + 3), Number(operands, start + 4), Number(operands, start + 5));
    }

    private static double Number(ReadOnlySpan<ContentOperand> operands, int index) => index >= 0 && index < operands.Length && operands[index].TryGetNumber(out var value) ? value : 0;

    /// <summary>
    /// Joins the glyphs: a new line when a glyph leaves the baseline, goes back or changes direction, a space when a gap
    /// is wider than a fraction of the font size. The lines, the words (the glyphs between spaces) and the boxes of the
    /// glyphs are made when the positions are extracted.
    /// </summary>
    /// <remarks>
    /// A line that has right-to-left text (Hebrew, Arabic...) does not end when its glyphs go back: the files write it
    /// in the order of the text, each glyph or word to the left of the previous one, or in the order of the display,
    /// from left to right. Its glyphs are sorted from left to right, then put in the order of the text by the Unicode
    /// Bidirectional Algorithm (<see cref="OrderRightToLeftLine"/>).
    /// </remarks>
    private (string Text, List<PdfTextLine>? Lines) BuildText(bool layout, Action<string, List<(int Index, string Text)>>? readLine = null)
    {
        var builder = new StringBuilder();
        var lines = layout ? new List<PdfTextLine>() : null;
        var line = new List<int>();
        var lineIsRightToLeft = false;

        // The glyphs are read in place: a glyph is a large structure, and the lines are built from all of them
        var glyphs = _glyphs.AsSpan();
        var runs = _runs.AsSpan();
        var previous = -1;
        for (var i = 0; i < glyphs.Length; i++)
        {
            ref readonly var glyph = ref glyphs[i];
            if (glyph.Text is null)
                continue;

            var rightToLeft = ContainsRightToLeft(glyph.Text);
            if (previous >= 0)
            {
                ref readonly var last = ref glyphs[previous];
                ref readonly var run = ref runs[glyph.Run];
                ref readonly var lastRun = ref runs[last.Run];
                var (along, across) = GetOffset(last, glyph);
                var size = Math.Max(Math.Max(lastRun.Size, run.Size), 0.001);
                // In the reading order of the layout, a wide gap also ends the line: it can be the gutter between two
                // columns, and the lines are joined again when no blank space of the page separates them
                var goesBack = along < -size * 2 && !(lineIsRightToLeft || rightToLeft);
                if (Math.Abs(across) > size * 0.5 || goesBack || Math.Abs(run.Angle - lastRun.Angle) > 0.01 || (_layoutOrder && along > size * ColumnGap))
                {
                    AppendLine(builder, lines, line, lineIsRightToLeft, readLine);
                    builder.Append('\n');
                    line.Clear();
                    lineIsRightToLeft = false;
                }
            }

            line.Add(i);
            lineIsRightToLeft |= rightToLeft;
            previous = i;
        }

        AppendLine(builder, lines, line, lineIsRightToLeft, readLine);
        return (builder.ToString(), lines);
    }

    /// <summary>
    /// Gets the position of a glyph relative to the end of the previous one, along and across the baseline of the previous
    /// one. The end of the previous glyph includes the character and word spacing when the glyph is shown from there. The
    /// spacing is not a movement on the page when an operator places the glyph: a glyph that is before the end with the
    /// spacing is then measured from the end without it.
    /// </summary>
    private (double Along, double Across) GetOffset(in TextGlyph last, in TextGlyph glyph)
    {
        // The glyphs of a line share their angle: its cosine and sine are computed once for consecutive glyphs (the angle
        // is compared bit for bit, so that -0 and NaN give what they gave)
        var runs = _runs.AsSpan();
        ref readonly var lastRun = ref runs[last.Run];
        ref readonly var run = ref runs[glyph.Run];
        var angleBits = BitConverter.DoubleToInt64Bits(lastRun.Angle);
        if (!_hasDirection || angleBits != _directionAngleBits)
        {
            _directionAngleBits = angleBits;
            _directionCos = Math.Cos(lastRun.Angle);
            _directionSin = Math.Sin(lastRun.Angle);
            _hasDirection = true;
        }

        var cos = _directionCos;
        var sin = _directionSin;
        var dx = glyph.X - last.EndX;
        var dy = glyph.Y - last.EndY;
        var along = (dx * cos) + (dy * sin) - lastRun.ExtentAfter - run.ExtentBefore;
        if (glyph.IsPlaced && along < -SpaceWidth * GetSpaceSize(lastRun, run))
        {
            along += GetSpacing(last);
        }

        return (along, (-dx * sin) + (dy * cos));
    }

    /// <summary>Gets the em that the space between two glyphs is a fraction of (<see cref="SpaceWidth"/>).</summary>
    private static double GetSpaceSize(in GlyphRun last, in GlyphRun run) => Math.Max(Math.Max(last.SpaceSize, run.SpaceSize), 0.001);

    /// <summary>Appends the text of a line, and makes its words and glyphs when the positions are extracted.</summary>
    private void AppendLine(StringBuilder builder, List<PdfTextLine>? lines, List<int> line, bool rightToLeft, Action<string, List<(int Index, string Text)>>? readLine)
    {
        if (line.Count == 0)
            return;

        // The glyphs in the order of the text, and the spaces between them (-1)
        var items = rightToLeft && !line.Exists(index => _runs[_glyphs[index].Run].Font?.IsVertical ?? false) ? OrderRightToLeftLine(line) : AddSpaces(line);
        var lineStart = builder.Length;
        if (lines is null)
        {
            foreach (var (_, text) in items)
            {
                builder.Append(text);
            }

            if (readLine is not null)
            {
                // The lines are read one by one, and their texts are not joined
                readLine(builder.ToString(lineStart, builder.Length - lineStart), items);
                builder.Clear();
            }

            return;
        }

        // The lists are those of every line: the line and its words get copies
        var lineGlyphs = _lineGlyphs;
        var words = _lineWords;
        var wordGlyphs = _wordGlyphs;
        lineGlyphs.Clear();
        words.Clear();
        wordGlyphs.Clear();

        // The texts of the glyphs of a word are appended one after the other: the text of the word is that part of the line
        var wordStart = 0;
        var wordEnd = 0;
        void EndWord()
        {
            if (wordGlyphs.Count > 0)
            {
                words.Add(new PdfTextWord(builder.ToString(wordStart, wordEnd - wordStart), [.. wordGlyphs]));
                wordGlyphs.Clear();
            }
        }

        foreach (var (index, text) in items)
        {
            builder.Append(text);
            if (index < 0)
            {
                EndWord();
                continue;
            }

            var item = CreateGlyph(index, text);
            lineGlyphs.Add(item);
            if (string.IsNullOrWhiteSpace(text))
            {
                EndWord();
            }
            else
            {
                if (wordGlyphs.Count == 0)
                {
                    wordStart = builder.Length - text.Length;
                }

                wordGlyphs.Add(item);
                wordEnd = builder.Length;
            }
        }

        EndWord();
        lines.Add(new PdfTextLine(builder.ToString(lineStart, builder.Length - lineStart), [.. words], [.. lineGlyphs]));
    }

    /// <summary>Keeps the glyphs of a line in the order of the content, with a space where the gap after a glyph is wider than a fraction of the font size.</summary>
    private List<(int Index, string Text)> AddSpaces(List<int> line)
    {
        var result = _lineItems;
        result.Clear();
        var glyphs = _glyphs.AsSpan();
        var runs = _runs.AsSpan();
        var previous = -1;
        for (var i = 0; i < line.Count; i++)
        {
            ref readonly var glyph = ref glyphs[line[i]];
            if (previous >= 0)
            {
                ref readonly var last = ref glyphs[previous];
                var (along, _) = GetOffset(last, glyph);
                if (along > GetSpaceSize(runs[last.Run], runs[glyph.Run]) * SpaceWidth && !EndsWithSpace(result[^1].Text) && glyph.Text is not [' ', ..])
                {
                    result.Add((-1, " "));
                }
            }

            result.Add((line[i], glyph.Text!));

            // The gap after a mark painted over its letter is measured from the letter, when it ends after the mark
            if (previous < 0 || !IsNonspacingMark(glyph.Text!) || !EndsAfter(glyphs[previous], glyph))
            {
                previous = line[i];
            }
        }

        return result;

        bool EndsAfter(in TextGlyph left, in TextGlyph right)
        {
            var (sin, cos) = Math.SinCos(_runs.AsSpan()[left.Run].Angle);
            return ((left.EndX - right.EndX) * cos) + ((left.EndY - right.EndY) * sin) > 0;
        }
    }

    /// <summary>
    /// Orders a line that has right-to-left text: its glyphs are sorted from left to right along the baseline, with a
    /// space where a gap is wider than a fraction of the font size, which gives the line as it is displayed. A nonspacing
    /// mark (a vowel point) stays after the letter it is painted over, as the rule L3 of the Unicode Bidirectional
    /// Algorithm (UAX #9) asks: its own position is over the letter, after or before the start of the letter. The rule L2
    /// of the algorithm applied to the display order gives back the order of the text, as
    /// it reverses the same runs; the brackets of the right-to-left runs get their mirrored character (rule L4), except in
    /// a replacement text (<c>ActualText</c>), which is the text and not a glyph. The
    /// direction of the paragraph is the direction of most of the strong characters of the line.
    /// </summary>
    private List<(int Index, string Text)> OrderRightToLeftLine(List<int> line)
    {
        var glyphs = _glyphs.AsSpan();
        var runs = _runs.AsSpan();
        var (sin, cos) = Math.SinCos(runs[glyphs[line[0]].Run].Angle);

        // The extents of the glyphs along the baseline, without the spacing after them
        var extents = new GlyphExtent[line.Count];
        var letterCount = 0;
        for (var i = 0; i < extents.Length; i++)
        {
            ref readonly var glyph = ref glyphs[line[i]];
            ref readonly var run = ref runs[glyph.Run];
            var origin = (glyph.X * cos) + (glyph.Y * sin);
            var end = (glyph.EndX * cos) + (glyph.EndY * sin) - GetSpacing(glyph);
            var isMark = IsNonspacingMark(glyph.Text!);
            extents[i] = new GlyphExtent(line[i], i, origin, Math.Min(origin - run.ExtentBefore, end), Math.Max(origin, end + run.ExtentAfter), isMark);
            letterCount += isMark ? 0 : 1;
        }

        // The display order of the letters; the glyphs at the same position keep the order of the content
        var letters = new GlyphExtent[letterCount];
        var letterIndex = 0;
        foreach (var extent in extents)
        {
            if (!extent.IsMark)
            {
                letters[letterIndex++] = extent;
            }
        }

        Array.Sort(letters, static (x, y) => x.Start.CompareTo(y.Start) is not 0 and var result ? result : x.Position.CompareTo(y.Position));
        var marks = GetMarks(extents, letters);
        var display = marks is null ? letters : letters.Length > 0 ? letters : extents;
        var items = new List<(int Index, string Text)>(display.Length);
        var itemMarks = marks is not null && letters.Length > 0 ? new List<List<int>?>(display.Length) : null;
        var previous = -1;
        for (var i = 0; i < display.Length; i++)
        {
            var extent = display[i];
            ref readonly var glyph = ref glyphs[extent.Index];
            if (previous >= 0 && !EndsWithSpace(items[^1].Text) && !string.IsNullOrWhiteSpace(glyph.Text) && !char.IsWhiteSpace(glyph.Text[0]) && IsSpace(display[previous], extent))
            {
                items.Add((-1, " "));
                itemMarks?.Add(null);
            }

            items.Add((extent.Index, glyph.Text!));
            itemMarks?.Add(marks!.GetValueOrDefault(extent.Position));

            // A glyph can end before the end of a glyph on its left: the gaps are measured from the largest end so far
            if (previous < 0 || extent.End >= display[previous].End)
            {
                previous = i;
            }
        }

        bool IsSpace(in GlyphExtent last, in GlyphExtent extent)
        {
            // The spans of the method cannot be captured
            var lineGlyphs = _glyphs.AsSpan();
            var lineRuns = _runs.AsSpan();
            ref readonly var lastGlyph = ref lineGlyphs[last.Index];
            ref readonly var glyph = ref lineGlyphs[extent.Index];
            var width = GetSpaceSize(lineRuns[lastGlyph.Run], lineRuns[glyph.Run]) * SpaceWidth;
            var gap = extent.Start - last.End;
            if (gap <= width)
                return false;

            // The spacing after a glyph is not a gap between the letters of a word: when the next glyph is shown at its end,
            // or placed there by an operator
            var spacing = GetSpacing(lastGlyph);
            var isNext = Math.Abs(last.Position - extent.Position) == 1 && !lineGlyphs[Math.Max(last.Index, extent.Index)].IsPlaced;
            return isNext ? gap - spacing > width : Math.Abs(gap - spacing) > width;
        }

        // The levels of the display text, and the level of each item: the level of its first character
        var text = string.Concat(items.Select(item => item.Text));
        var rightToLeft = 0;
        var leftToRight = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            switch (UnicodeProperties.GetBidiClass(rune.Value))
            {
                case UnicodeBidirectionalCategory.RightToLeft or UnicodeBidirectionalCategory.RightToLeftArabic:
                    rightToLeft++;
                    break;
                case UnicodeBidirectionalCategory.LeftToRight:
                    leftToRight++;
                    break;
            }
        }

        var levels = new byte[text.Length];
        var paragraphLevel = rightToLeft >= leftToRight ? (byte)1 : (byte)0;
        UnicodeBidi.ResolveLevels(text, paragraphLevel == 1 ? UnicodeBidiDirection.RightToLeft : UnicodeBidiDirection.LeftToRight, levels);
        var itemLevels = new byte[items.Count];
        var position = 0;
        for (var i = 0; i < items.Count; i++)
        {
            // An item without text, such as an empty replacement text, has the level of the paragraph
            itemLevels[i] = items[i].Text.Length > 0 ? levels[position] : paragraphLevel;
            position += items[i].Text.Length;
        }

        var order = new int[items.Count];
        UnicodeBidi.GetVisualOrder(itemLevels, order);
        var result = new List<(int Index, string Text)>(line.Count + items.Count - display.Length);
        foreach (var index in order)
        {
            var (glyph, itemText) = items[index];
            // A replacement text is the text in logical order, not the glyph that is displayed: it is not mirrored
            if ((itemLevels[index] & 1) != 0 && itemText.Length == 1 && !(glyph >= 0 && _runs[_glyphs[glyph].Run].IsReplacement) && UnicodeProperties.IsBidiMirrored(itemText[0]) && UnicodeProperties.TryGetBidiMirroringGlyph(itemText[0], out var mirrored) && mirrored <= char.MaxValue)
            {
                itemText = ((char)mirrored).ToString();
            }

            result.Add((glyph, itemText));
            if (itemMarks?[index] is { } glyphMarks)
            {
                foreach (var mark in glyphMarks)
                {
                    result.Add((mark, _glyphs[mark].Text!));
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Finds the letter of each nonspacing mark of a line: the letter whose extent contains the origin of the mark, the
    /// one before the mark in the content first, then the one after it. A mark at the start of the letter after it is the
    /// mark of this letter when the letters are drawn in the order of the display, from left to right: this order reverses
    /// the text, so the marks of a letter of a right-to-left script are drawn before it, the last one first.
    /// </summary>
    /// <param name="extents">The glyphs of the line, in the order of the content.</param>
    /// <param name="letters">The glyphs that are not marks, from left to right.</param>
    /// <returns>The marks of each letter, in the order of the text, by the position of the letter; <see langword="null"/> when the line has no mark.</returns>
    private Dictionary<int, List<int>>? GetMarks(GlyphExtent[] extents, GlyphExtent[] letters)
    {
        if (letters.Length == extents.Length)
            return null;

        var result = new Dictionary<int, List<int>>();
        if (letters.Length == 0)
            return result;

        // The letter before each mark in the content is known as the glyphs are read; the one after it is found once for
        // the marks between two letters
        var before = -1;
        var after = 0;
        var displayOrderCount = 0;
        for (var i = 0; i < extents.Length; i++)
        {
            if (!extents[i].IsMark)
            {
                if (displayOrderCount > 0 && result.TryGetValue(i, out var displayMarks) && displayMarks.Count == displayOrderCount)
                {
                    displayMarks.Reverse();
                }

                displayOrderCount = 0;
                before = i;
                continue;
            }

            after = Math.Max(after, i);
            while (after < extents.Length && extents[after].IsMark)
            {
                after++;
            }

            var origin = extents[i].Origin;
            int letter;
            if (IsInDisplayOrder(extents[i], before, after))
            {
                letter = after;
                displayOrderCount++;
            }
            else
            {
                letter = before >= 0 && extents[before].Contains(origin) ? before
                    : after < extents.Length && extents[after].Contains(origin) ? after
                    : FindLetter(letters, origin);
            }

            if (!result.TryGetValue(letter, out var marks))
            {
                marks = [];
                result.Add(letter, marks);
            }

            marks.Add(extents[i].Index);
        }

        return result;

        bool IsInDisplayOrder(in GlyphExtent mark, int previous, int next)
        {
            if (next >= extents.Length)
                return false;

            // The spans of the method cannot be captured. The marks that start before U+0590 are not marks of a
            // right-to-left script: they follow their letter.
            ref readonly var glyph = ref _glyphs.AsSpan()[mark.Index];
            var tolerance = _runs.AsSpan()[glyph.Run].Size * MarkEdgeTolerance;
            var nextExtent = extents[next];
            if (glyph.Text![0] < 0x590 || mark.Origin < nextExtent.Start - tolerance || mark.Origin >= nextExtent.End || !ContainsRightToLeft(_glyphs[nextExtent.Index].Text!))
                return false;

            // The next letter can start before the end of the previous one (kerning): the mark is then at this end
            var isAtStart = mark.Origin <= nextExtent.Start + tolerance;
            if (previous < 0)
                return isAtStart;

            var previousExtent = extents[previous];
            return nextExtent.Start > previousExtent.Start && mark.Origin >= previousExtent.End - tolerance && (isAtStart || previousExtent.Contains(mark.Origin));
        }

        // The last letter that starts before the mark, or the next one when it is closer
        static int FindLetter(GlyphExtent[] letters, double origin)
        {
            var low = 0;
            var high = letters.Length - 1;
            while (low < high)
            {
                var middle = low + ((high - low + 1) / 2);
                if (letters[middle].Start <= origin)
                {
                    low = middle;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return low + 1 < letters.Length && letters[low + 1].Start - origin < origin - letters[low].End ? letters[low + 1].Position : letters[low].Position;
        }
    }

    /// <summary>
    /// Indicates whether a text has only nonspacing marks (general category Mn), such as the vowel points of Hebrew and
    /// Arabic, or the ligatures of two Arabic marks (U+FC5E to U+FC63), which fonts paint over a letter too.
    /// </summary>
    private static bool IsNonspacingMark(string text)
    {
        // The first nonspacing mark is U+0300
        if (text.Length == 0 || text[0] < 0x300)
            return false;

        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.NonSpacingMark && rune.Value is not (>= 0xFC5E and <= 0xFC63))
                return false;
        }

        return true;
    }

    /// <summary>Indicates whether a text has a strong right-to-left character (bidirectional class R or AL).</summary>
    private static bool ContainsRightToLeft(string text)
    {
        // The strong right-to-left characters start at U+0590 (Hebrew): most texts have no character from there, and the
        // surrogates of the supplementary planes are beyond it
        if (!text.AsSpan().ContainsAnyInRange((char)0x590, char.MaxValue))
            return false;

        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value >= 0x590 && UnicodeProperties.GetBidiClass(rune.Value) is UnicodeBidirectionalCategory.RightToLeft or UnicodeBidirectionalCategory.RightToLeftArabic)
                return true;
        }

        return false;
    }

    private static bool EndsWithSpace(string text) => text.Length > 0 && char.IsWhiteSpace(text[^1]);

    /// <summary>
    /// The origin, the end and the advance in text space of a glyph, its box parameters, and the sum of the TJ adjustments
    /// since it, to shorten its advance.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct GlyphAdvance(int Index, double StartX, double StartY, double EndX, double EndY, PdfMatrix Matrix, double AdvanceX, double AdvanceY, double AcrossX, double AcrossY, double Low, double High, double OffsetX, double OffsetY);

    /// <summary>A glyph of the page: its text, its origin, the point where the next glyph is shown, and what it shares with the glyphs of its string (<see cref="GlyphRun"/>).</summary>
    /// <remarks>
    /// <c>IsPlaced</c>: an operator placed the glyph; otherwise it is shown where the previous glyph ends.
    /// <c>HasWordSpacing</c>: the word spacing applies to the glyph (the single-byte code 32).
    /// </remarks>
    [StructLayout(LayoutKind.Auto)]
    private record struct TextGlyph(string? Text, double X, double Y, double EndX, double EndY, bool IsPlaced, bool HasWordSpacing)
    {
        /// <summary>Gets or sets the index of the run of the glyph.</summary>
        public int Run { get; set; }
    }

    /// <summary>What the glyphs of a string share.</summary>
    /// <param name="Size">The font size in user space.</param>
    /// <param name="SpaceSize">The em the width of a space is a fraction of: the font size along the baseline, when the text is condensed.</param>
    /// <param name="Angle">The direction of the writing, in radians.</param>
    /// <param name="CharacterSpacing">The character spacing along the writing direction, in user space.</param>
    /// <param name="WordSpacing">The word spacing along the writing direction, in user space.</param>
    /// <param name="Font">The font.</param>
    /// <param name="Operation">The index of the operator of the content of the page.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct GlyphRun(double Size, double SpaceSize, double Angle, double CharacterSpacing, double WordSpacing, PdfFontDecoder? Font, int Operation)
    {
        /// <summary>Gets a value indicating whether the text is a replacement text (<c>ActualText</c>): the text in logical order, not a glyph.</summary>
        public bool IsReplacement { get; init; }

        /// <summary>Gets how far the glyphs a replacement text replaces extend before its origin.</summary>
        public double ExtentBefore { get; init; }

        /// <summary>Gets how far the glyphs a replacement text replaces extend after its end.</summary>
        public double ExtentAfter { get; init; }
    }

    /// <summary>The extent of a glyph of a line along the baseline.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct GlyphExtent(int Index, int Position, double Origin, double Start, double End, bool IsMark)
    {
        public bool Contains(double value) => value >= Start && value <= End;
    }
}
