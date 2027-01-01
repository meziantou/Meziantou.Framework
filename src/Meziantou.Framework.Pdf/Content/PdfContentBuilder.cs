using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Pdf.Fonts;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// Writes the operators of a content stream (ISO 32000-2, 8 and 9): graphics state, paths, colors, text, images and
/// marked content. The resources the content uses (fonts, images) are added to the resource dictionary of the page.
/// </summary>
/// <remarks>
/// <para>
/// Coordinates are in user space: by default the origin is the lower-left corner of the page, x increases to the right
/// and y upward, in 1/72 inch. The methods return the builder, so that calls can be chained.
/// </para>
/// <para>
/// The builder checks the structure of the content: text operators are only allowed between <see cref="BeginText"/>
/// and <see cref="EndText"/>, <see cref="RestoreGraphicsState"/> and <see cref="EndMarkedContent"/> need a matching
/// call before them, and a text is only shown once a font is set. An operator whose arguments are not valid, such as
/// a number that is not finite, throws before it writes anything: the content and the state of the builder are unchanged.
/// <see cref="Complete"/> checks that the content is balanced:
/// every <see cref="SaveGraphicsState"/>, <see cref="BeginText"/> and <c>BeginMarkedContent</c> call matched.
/// </para>
/// </remarks>
public sealed class PdfContentBuilder
{
    // The control point distance of a quarter circle drawn with one cubic Bezier curve
    private const double Kappa = 0.5522847498307936;

    private readonly PdfDocument _document;
    private readonly PdfDictionary _resources;
    private readonly PdfStream _stream;
    private readonly PdfPage? _page;
    private readonly PdfForm? _form;
    private static readonly PdfName ArtifactName = PdfName.Create("Artifact");
    private static readonly PdfName PaginationName = PdfName.Create("Pagination");
    private static readonly PdfName LayoutName = PdfName.Create("Layout");
    private static readonly PdfName PageName = PdfName.Create("Page");
    private static readonly PdfName BackgroundName = PdfName.Create("Background");

    private readonly PdfByteWriter _buffer = new(256);

    // The glyphs of the run that is being written: the buffer is used again for the next run
    private ShapedGlyph[] _shapedGlyphs = [];
    private int _graphicsStateDepth;
    private int _markedContentDepth;
    private readonly Stack<(PdfFont? Font, double FontSize, double TextRise)> _savedTextStates = new();
    private bool _inText;
    private PdfFont? _font;
    private double _fontSize;
    private double _textRise;
    private bool _completed;
    private Dictionary<PdfName, ResourceIndex>? _resourceIndexes;

    internal PdfContentBuilder(PdfDocument document, PdfDictionary resources, PdfStream stream, PdfPage? page = null, PdfForm? form = null)
    {
        _document = document;
        _resources = resources;
        _stream = stream;
        _page = page;
        _form = form;
    }

    /// <summary>Gets the number of <see cref="SaveGraphicsState"/> calls that are not matched by a <see cref="RestoreGraphicsState"/> call.</summary>
    public int GraphicsStateDepth => _graphicsStateDepth;

    /// <summary>Gets the number of <c>BeginMarkedContent</c>, <see cref="BeginStructureElement"/> and <see cref="BeginArtifact"/> calls that are not matched by an <see cref="EndMarkedContent"/> call.</summary>
    public int MarkedContentDepth => _markedContentDepth;

    /// <summary>Gets a value indicating whether a text object is open: <see cref="BeginText"/> was called, and <see cref="EndText"/> was not.</summary>
    public bool IsInTextObject => _inText;

    /// <summary>
    /// Checks that the content is balanced, and ends it: every <see cref="SaveGraphicsState"/>, <see cref="BeginText"/>
    /// and <c>BeginMarkedContent</c> call is matched. The builder cannot write anymore.
    /// </summary>
    /// <remarks>
    /// A content stream that leaves a graphics state saved or a marked-content sequence open changes the content that
    /// follows it: the content of the next builder of the page, or the pages that paint a form.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A text object, a saved graphics state or a marked-content sequence is still open. The builder can still write to close it.</exception>
    public void Complete()
    {
        if (_completed)
            return;

        if (_inText)
            throw new InvalidOperationException("The content is not balanced: a text object is open (call EndText)");

        if (_graphicsStateDepth > 0)
            throw new InvalidOperationException($"The content is not balanced: {_graphicsStateDepth} graphics state(s) are saved (call RestoreGraphicsState)");

        if (_markedContentDepth > 0)
            throw new InvalidOperationException($"The content is not balanced: {_markedContentDepth} marked-content sequence(s) are open (call EndMarkedContent)");

        _completed = true;
    }

    /// <summary>Saves the graphics state (<c>q</c>).</summary>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SaveGraphicsState()
    {
        EnsureNotCompleted();
        EnsureNotInText();
        _graphicsStateDepth++;
        _savedTextStates.Push((_font, _fontSize, _textRise));
        return Operator("q");
    }

    /// <summary>Restores the graphics state saved by the matching <see cref="SaveGraphicsState"/> call (<c>Q</c>).</summary>
    /// <returns>The builder.</returns>
    /// <exception cref="InvalidOperationException">No graphics state is saved.</exception>
    public PdfContentBuilder RestoreGraphicsState()
    {
        EnsureNotInText();
        if (_graphicsStateDepth == 0)
            throw new InvalidOperationException("No graphics state is saved");

        EnsureNotCompleted();

        _graphicsStateDepth--;
        (_font, _fontSize, _textRise) = _savedTextStates.Pop();
        return Operator("Q");
    }

    /// <summary>Concatenates a matrix with the current transformation matrix (<c>cm</c>).</summary>
    /// <param name="matrix">The matrix.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder Transform(PdfMatrix matrix)
    {
        EnsureNotInText();
        return Operator("cm", matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F);
    }

    /// <summary>Moves the origin of the user space.</summary>
    /// <param name="x">The horizontal translation.</param>
    /// <param name="y">The vertical translation.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder Translate(double x, double y) => Transform(PdfMatrix.CreateTranslation(x, y));

    /// <summary>Scales the user space.</summary>
    /// <param name="x">The horizontal scale.</param>
    /// <param name="y">The vertical scale.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder Scale(double x, double y) => Transform(PdfMatrix.CreateScale(x, y));

    /// <summary>Rotates the user space counterclockwise.</summary>
    /// <param name="degrees">The angle in degrees.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder Rotate(double degrees) => Transform(PdfMatrix.CreateRotation(degrees));

    /// <summary>Sets the line width (<c>w</c>).</summary>
    /// <param name="width">The width, 0 or more.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetLineWidth(double width)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        return Operator("w", width);
    }

    /// <summary>Sets the line cap style (<c>J</c>).</summary>
    /// <param name="cap">The style.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetLineCap(PdfLineCap cap) => Operator("J", (int)cap);

    /// <summary>Sets the line join style (<c>j</c>).</summary>
    /// <param name="join">The style.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetLineJoin(PdfLineJoin join) => Operator("j", (int)join);

    /// <summary>Sets the miter limit (<c>M</c>).</summary>
    /// <param name="limit">The limit, 1 or more.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetMiterLimit(double limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        return Operator("M", limit);
    }

    /// <summary>Sets the dash pattern (<c>d</c>). An empty array draws solid lines.</summary>
    /// <param name="dashArray">The lengths of the dashes and the gaps, alternately.</param>
    /// <param name="phase">The distance into the pattern at which the dashes start.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetDashPattern(ReadOnlySpan<double> dashArray, double phase = 0)
    {
        // Check first: an invalid pattern leaves the content unchanged
        foreach (var length in dashArray)
        {
            if (!(length >= 0))
                throw new ArgumentOutOfRangeException(nameof(dashArray), "The lengths of a dash pattern must not be negative");

            ThrowIfNotFinite(length, nameof(dashArray));
        }

        ThrowIfNotFinite(phase);
        _buffer.WriteByte((byte)'[');
        for (var i = 0; i < dashArray.Length; i++)
        {
            if (i > 0)
            {
                _buffer.WriteSpace();
            }

            _buffer.WriteNumber(dashArray[i]);
        }

        _buffer.WriteAscii("] ");
        return Operator("d", phase);
    }

    /// <summary>Sets the flatness tolerance (<c>i</c>).</summary>
    /// <param name="flatness">The tolerance, from 0 to 100.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetFlatness(double flatness)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(flatness);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(flatness, 100);
        return Operator("i", flatness);
    }

    /// <summary>Sets the color rendering intent (<c>ri</c>), such as <c>RelativeColorimetric</c> or <c>Perceptual</c>.</summary>
    /// <param name="intent">The name of the intent.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetRenderingIntent(string intent)
    {
        ArgumentException.ThrowIfNullOrEmpty(intent);
        WriteName(intent);
        return Operator("ri");
    }

    /// <summary>Begins a new subpath at a point (<c>m</c>).</summary>
    /// <param name="x">The x coordinate.</param>
    /// <param name="y">The y coordinate.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder MoveTo(double x, double y) => PathOperator("m", x, y);

    /// <summary>Appends a straight line to a point (<c>l</c>).</summary>
    /// <param name="x">The x coordinate.</param>
    /// <param name="y">The y coordinate.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder LineTo(double x, double y) => PathOperator("l", x, y);

    /// <summary>Appends a cubic Bezier curve (<c>c</c>).</summary>
    /// <param name="x1">The x coordinate of the first control point.</param>
    /// <param name="y1">The y coordinate of the first control point.</param>
    /// <param name="x2">The x coordinate of the second control point.</param>
    /// <param name="y2">The y coordinate of the second control point.</param>
    /// <param name="x3">The x coordinate of the end point.</param>
    /// <param name="y3">The y coordinate of the end point.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder CurveTo(double x1, double y1, double x2, double y2, double x3, double y3) => PathOperator("c", x1, y1, x2, y2, x3, y3);

    /// <summary>Appends a cubic Bezier curve whose first control point is the current point (<c>v</c>).</summary>
    /// <param name="x2">The x coordinate of the second control point.</param>
    /// <param name="y2">The y coordinate of the second control point.</param>
    /// <param name="x3">The x coordinate of the end point.</param>
    /// <param name="y3">The y coordinate of the end point.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder CurveToFromCurrentPoint(double x2, double y2, double x3, double y3) => PathOperator("v", x2, y2, x3, y3);

    /// <summary>Appends a cubic Bezier curve whose second control point is the end point (<c>y</c>).</summary>
    /// <param name="x1">The x coordinate of the first control point.</param>
    /// <param name="y1">The y coordinate of the first control point.</param>
    /// <param name="x3">The x coordinate of the end point.</param>
    /// <param name="y3">The y coordinate of the end point.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder CurveToEndPoint(double x1, double y1, double x3, double y3) => PathOperator("y", x1, y1, x3, y3);

    /// <summary>Closes the current subpath with a straight line to its start (<c>h</c>).</summary>
    /// <returns>The builder.</returns>
    public PdfContentBuilder ClosePath() => PathOperator("h");

    /// <summary>Appends a rectangle as a closed subpath (<c>re</c>).</summary>
    /// <param name="x">The x coordinate of a corner.</param>
    /// <param name="y">The y coordinate of a corner.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder Rectangle(double x, double y, double width, double height) => PathOperator("re", x, y, width, height);

    /// <summary>Appends a rectangle as a closed subpath (<c>re</c>).</summary>
    /// <param name="rectangle">The rectangle.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder Rectangle(PdfRectangle rectangle) => Rectangle(rectangle.Left, rectangle.Bottom, rectangle.Width, rectangle.Height);

    /// <summary>Appends an ellipse as a closed subpath of four Bezier curves.</summary>
    /// <param name="centerX">The x coordinate of the center.</param>
    /// <param name="centerY">The y coordinate of the center.</param>
    /// <param name="radiusX">The horizontal radius.</param>
    /// <param name="radiusY">The vertical radius.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder Ellipse(double centerX, double centerY, double radiusX, double radiusY)
    {
        // Check first the extreme coordinates, the others are between them: an ellipse that is not valid leaves the path
        // unchanged
        ThrowIfNotFinite(centerX + radiusX, nameof(radiusX));
        ThrowIfNotFinite(centerX - radiusX, nameof(radiusX));
        ThrowIfNotFinite(centerY + radiusY, nameof(radiusY));
        ThrowIfNotFinite(centerY - radiusY, nameof(radiusY));
        var kx = radiusX * Kappa;
        var ky = radiusY * Kappa;
        MoveTo(centerX + radiusX, centerY);
        CurveTo(centerX + radiusX, centerY + ky, centerX + kx, centerY + radiusY, centerX, centerY + radiusY);
        CurveTo(centerX - kx, centerY + radiusY, centerX - radiusX, centerY + ky, centerX - radiusX, centerY);
        CurveTo(centerX - radiusX, centerY - ky, centerX - kx, centerY - radiusY, centerX, centerY - radiusY);
        CurveTo(centerX + kx, centerY - radiusY, centerX + radiusX, centerY - ky, centerX + radiusX, centerY);
        return ClosePath();
    }

    /// <summary>Appends a circle as a closed subpath of four Bezier curves.</summary>
    /// <param name="centerX">The x coordinate of the center.</param>
    /// <param name="centerY">The y coordinate of the center.</param>
    /// <param name="radius">The radius.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder Circle(double centerX, double centerY, double radius) => Ellipse(centerX, centerY, radius, radius);

    /// <summary>Strokes the path (<c>S</c>).</summary>
    /// <returns>The builder.</returns>
    public PdfContentBuilder Stroke() => PathOperator("S");

    /// <summary>Closes and strokes the path (<c>s</c>).</summary>
    /// <returns>The builder.</returns>
    public PdfContentBuilder CloseAndStroke() => PathOperator("s");

    /// <summary>Fills the path (<c>f</c> or <c>f*</c>).</summary>
    /// <param name="rule">The fill rule.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder Fill(PdfFillRule rule = PdfFillRule.NonZero) => PathOperator(rule == PdfFillRule.EvenOdd ? "f*" : "f");

    /// <summary>Fills, then strokes the path (<c>B</c> or <c>B*</c>).</summary>
    /// <param name="rule">The fill rule.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder FillAndStroke(PdfFillRule rule = PdfFillRule.NonZero) => PathOperator(rule == PdfFillRule.EvenOdd ? "B*" : "B");

    /// <summary>Closes, fills, then strokes the path (<c>b</c> or <c>b*</c>).</summary>
    /// <param name="rule">The fill rule.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder CloseFillAndStroke(PdfFillRule rule = PdfFillRule.NonZero) => PathOperator(rule == PdfFillRule.EvenOdd ? "b*" : "b");

    /// <summary>Ends the path without painting it (<c>n</c>), after <see cref="Clip"/>.</summary>
    /// <returns>The builder.</returns>
    public PdfContentBuilder EndPath() => PathOperator("n");

    /// <summary>Intersects the clipping path with the current path (<c>W</c> or <c>W*</c>); the path must then be painted or ended with <see cref="EndPath"/>.</summary>
    /// <param name="rule">The fill rule that decides which points are inside the path.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder Clip(PdfFillRule rule = PdfFillRule.NonZero) => PathOperator(rule == PdfFillRule.EvenOdd ? "W*" : "W");

    /// <summary>Sets the stroking color (<c>G</c>, <c>RG</c> or <c>K</c>).</summary>
    /// <param name="color">The color.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetStrokeColor(PdfColor color) => ColorOperator(color, stroke: true);

    /// <summary>Sets the nonstroking color, used to fill paths and text (<c>g</c>, <c>rg</c> or <c>k</c>).</summary>
    /// <param name="color">The color.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetFillColor(PdfColor color) => ColorOperator(color, stroke: false);

    /// <summary>Sets the stroking color in DeviceGray (<c>G</c>).</summary>
    /// <param name="gray">The gray level, from 0 (black) to 1 (white).</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetStrokeGray(double gray) => SetStrokeColor(PdfColor.FromGray(gray));

    /// <summary>Sets the nonstroking color in DeviceGray (<c>g</c>).</summary>
    /// <param name="gray">The gray level, from 0 (black) to 1 (white).</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetFillGray(double gray) => SetFillColor(PdfColor.FromGray(gray));

    /// <summary>Sets the stroking color in DeviceRGB (<c>RG</c>).</summary>
    /// <param name="red">The red component, from 0 to 1.</param>
    /// <param name="green">The green component, from 0 to 1.</param>
    /// <param name="blue">The blue component, from 0 to 1.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetStrokeRgb(double red, double green, double blue) => SetStrokeColor(PdfColor.FromRgb(red, green, blue));

    /// <summary>Sets the nonstroking color in DeviceRGB (<c>rg</c>).</summary>
    /// <param name="red">The red component, from 0 to 1.</param>
    /// <param name="green">The green component, from 0 to 1.</param>
    /// <param name="blue">The blue component, from 0 to 1.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetFillRgb(double red, double green, double blue) => SetFillColor(PdfColor.FromRgb(red, green, blue));

    /// <summary>Sets the stroking color in DeviceCMYK (<c>K</c>).</summary>
    /// <param name="cyan">The cyan component, from 0 to 1.</param>
    /// <param name="magenta">The magenta component, from 0 to 1.</param>
    /// <param name="yellow">The yellow component, from 0 to 1.</param>
    /// <param name="black">The black component, from 0 to 1.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetStrokeCmyk(double cyan, double magenta, double yellow, double black) => SetStrokeColor(PdfColor.FromCmyk(cyan, magenta, yellow, black));

    /// <summary>Sets the nonstroking color in DeviceCMYK (<c>k</c>).</summary>
    /// <param name="cyan">The cyan component, from 0 to 1.</param>
    /// <param name="magenta">The magenta component, from 0 to 1.</param>
    /// <param name="yellow">The yellow component, from 0 to 1.</param>
    /// <param name="black">The black component, from 0 to 1.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetFillCmyk(double cyan, double magenta, double yellow, double black) => SetFillColor(PdfColor.FromCmyk(cyan, magenta, yellow, black));

    /// <summary>Sets the stroking color space (<c>CS</c>): a device color space name, or the name of a color space of the resources.</summary>
    /// <param name="colorSpace">The name of the color space, such as <c>DeviceRGB</c> or <c>Pattern</c>.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetStrokeColorSpace(string colorSpace)
    {
        ArgumentException.ThrowIfNullOrEmpty(colorSpace);
        WriteName(colorSpace);
        return Operator("CS");
    }

    /// <summary>Sets the nonstroking color space (<c>cs</c>): a device color space name, or the name of a color space of the resources.</summary>
    /// <param name="colorSpace">The name of the color space, such as <c>DeviceRGB</c> or <c>Pattern</c>.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetFillColorSpace(string colorSpace)
    {
        ArgumentException.ThrowIfNullOrEmpty(colorSpace);
        WriteName(colorSpace);
        return Operator("cs");
    }

    /// <summary>Sets the components of the stroking color in the current stroking color space (<c>SCN</c>).</summary>
    /// <param name="components">The components.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetStrokeColorComponents(params ReadOnlySpan<double> components) => Operator("SCN", components);

    /// <summary>Sets the components of the nonstroking color in the current nonstroking color space (<c>scn</c>).</summary>
    /// <param name="components">The components.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetFillColorComponents(params ReadOnlySpan<double> components) => Operator("scn", components);

    /// <summary>Begins a text object (<c>BT</c>): the text matrix is reset to the identity.</summary>
    /// <returns>The builder.</returns>
    /// <exception cref="InvalidOperationException">A text object is already open.</exception>
    public PdfContentBuilder BeginText()
    {
        if (_inText)
            throw new InvalidOperationException("A text object is already open: text objects cannot be nested");

        EnsureNotCompleted();

        _inText = true;
        return Operator("BT");
    }

    /// <summary>Ends the text object (<c>ET</c>).</summary>
    /// <returns>The builder.</returns>
    /// <exception cref="InvalidOperationException">No text object is open.</exception>
    public PdfContentBuilder EndText()
    {
        EnsureNotCompleted();
        EnsureInText();
        _inText = false;
        return Operator("ET");
    }

    /// <summary>Sets the font and the font size (<c>Tf</c>). The font is added to the resources.</summary>
    /// <param name="font">The font.</param>
    /// <param name="size">The font size, in user space units.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetFont(PdfFont font, double size)
    {
        ArgumentNullException.ThrowIfNull(font);
        ThrowIfNotFinite(size);
        EnsureNotCompleted();
        var name = AddResource(PdfNames.Font, "F", font.GetReference(_document));
        _font = font;
        _fontSize = size;
        WriteName(name);
        return Operator("Tf", size);
    }

    /// <summary>Sets the character spacing (<c>Tc</c>), added after each glyph, in unscaled text space units.</summary>
    /// <param name="spacing">The spacing.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetCharacterSpacing(double spacing) => Operator("Tc", spacing);

    /// <summary>Sets the word spacing (<c>Tw</c>), added after each single-byte space character, in unscaled text space units.</summary>
    /// <param name="spacing">The spacing.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetWordSpacing(double spacing) => Operator("Tw", spacing);

    /// <summary>Sets the horizontal scaling of the glyphs (<c>Tz</c>), in percent.</summary>
    /// <param name="percent">The scaling; 100 is the normal width.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetHorizontalScaling(double percent) => Operator("Tz", percent);

    /// <summary>Sets the text leading (<c>TL</c>): the distance between the baselines of consecutive lines.</summary>
    /// <param name="leading">The leading, in unscaled text space units.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetTextLeading(double leading) => Operator("TL", leading);

    /// <summary>Sets the text rendering mode (<c>Tr</c>).</summary>
    /// <param name="mode">The mode.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetTextRenderingMode(PdfTextRenderingMode mode) => Operator("Tr", (int)mode);

    /// <summary>Sets the text rise (<c>Ts</c>): the distance to move the baseline up (superscript) or down (subscript).</summary>
    /// <param name="rise">The rise, in unscaled text space units.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetTextRise(double rise)
    {
        ThrowIfNotFinite(rise);
        EnsureNotCompleted();
        _textRise = rise;
        return Operator("Ts", rise);
    }

    /// <summary>Moves to the start of the next line, offset from the start of the current line (<c>Td</c>).</summary>
    /// <param name="x">The horizontal offset.</param>
    /// <param name="y">The vertical offset.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder MoveTextPosition(double x, double y)
    {
        EnsureInText();
        return Operator("Td", x, y);
    }

    /// <summary>Moves to the start of the next line, offset from the start of the current line, and sets the leading to <c>-y</c> (<c>TD</c>).</summary>
    /// <param name="x">The horizontal offset.</param>
    /// <param name="y">The vertical offset.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder MoveTextPositionAndSetLeading(double x, double y)
    {
        EnsureInText();
        return Operator("TD", x, y);
    }

    /// <summary>Sets the text matrix and the text line matrix (<c>Tm</c>).</summary>
    /// <param name="matrix">The matrix.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetTextMatrix(PdfMatrix matrix)
    {
        EnsureInText();
        return Operator("Tm", matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F);
    }

    /// <summary>Moves to the start of the next line, using the leading (<c>T*</c>).</summary>
    /// <returns>The builder.</returns>
    public PdfContentBuilder MoveToNextLine()
    {
        EnsureInText();
        return Operator("T*");
    }

    /// <summary>Shows a text with the current font (<c>Tj</c>).</summary>
    /// <param name="text">The text.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">A character of the text has no glyph in the font.</exception>
    /// <exception cref="InvalidOperationException">No text object is open, or no font is set.</exception>
    public PdfContentBuilder ShowText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_font is EmbeddedPdfFont)
            return ShowShapedText([text], nextLine: false);

        WriteText(text);
        return Operator("Tj");
    }

    /// <summary>
    /// Shows a text with a font and fallback fonts: each grapheme cluster is shown with the first font that has its glyphs,
    /// such as an emoji with a color font in a text of a font without emojis. The font changes (<c>Tf</c>) where the text
    /// changes font; after the call, the font is <paramref name="font"/>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="font">The font of the text.</param>
    /// <param name="fontSize">The font size, in user space units.</param>
    /// <param name="fallbackFonts">The fonts of the characters <paramref name="font"/> does not have, in order of preference.</param>
    /// <returns>The builder.</returns>
    /// <remarks>Each part of the text is shaped on its own: the characters of a cluster are always shown with one font.</remarks>
    /// <exception cref="ArgumentException">A character of the text has no glyph in any of the fonts.</exception>
    /// <exception cref="InvalidOperationException">No text object is open.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Pdf.Tests/PdfFontTests.cs" ref:region="PdfFont_FallbackFonts" ref:dedent="true">
    /// var text = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
    /// var emoji = PdfFont.Load(RepositoryPaths.Fonts / "noto-color-emoji/Noto-COLRv1.subset.ttf");
    ///
    /// // The emoji is shown with the color font, the rest of the text with Noto Sans
    /// page.CreateContentBuilder()
    ///     .BeginText()
    ///     .MoveTextPosition(10, 40)
    ///     .ShowText("Office \U0001F600 AVATAR", text, 20, [emoji])
    ///     .EndText();
    /// </code>
    /// </example>
    public PdfContentBuilder ShowText(string text, PdfFont font, double fontSize, IReadOnlyList<PdfFont> fallbackFonts)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(fallbackFonts);
        ThrowIfNotFinite(fontSize);
        EnsureInText();
        var parts = FontFallback.Split(text, font, fallbackFonts);

        // Check first: a character no font has leaves the content unchanged
        foreach (var (start, length, partFont) in parts)
        {
            partFont.ValidateText(text.Substring(start, length));
        }

        foreach (var (start, length, partFont) in parts)
        {
            if (!ReferenceEquals(_font, partFont) || _fontSize != fontSize)
            {
                SetFont(partFont, fontSize);
            }

            ShowText(text.Substring(start, length));
        }

        if (!ReferenceEquals(_font, font) || _fontSize != fontSize)
        {
            SetFont(font, fontSize);
        }

        return this;
    }

    /// <summary>Moves to the next line and shows a text (<c>'</c>).</summary>
    /// <param name="text">The text.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">A character of the text has no glyph in the font.</exception>
    /// <exception cref="InvalidOperationException">No text object is open, or no font is set.</exception>
    public PdfContentBuilder ShowTextOnNextLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_font is EmbeddedPdfFont)
            return ShowShapedText([text], nextLine: true);

        WriteText(text);
        return Operator("'");
    }

    /// <summary>Shows texts with individual adjustments of the positions of the glyphs (<c>TJ</c>), for kerning or justification.</summary>
    /// <param name="segments">The texts and the adjustments.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">A character of the text has no glyph in the font.</exception>
    /// <exception cref="InvalidOperationException">No text object is open, or no font is set.</exception>
    public PdfContentBuilder ShowText(params ReadOnlySpan<PdfTextSegment> segments)
    {
        EnsureFont();
        if (_font is EmbeddedPdfFont)
            return ShowShapedText(segments, nextLine: false);

        WriteSegments((StandardPdfFont)_font!, segments);
        return Operator("TJ");
    }

    private void WriteSegments(StandardPdfFont font, ReadOnlySpan<PdfTextSegment> segments)
    {
        const int MaxStackBytes = 1024;
        const int MaxStackSegments = 128;

        // At most one byte per character
        var maxLength = 0;
        foreach (var segment in segments)
        {
            maxLength = checked(maxLength + (segment.Text?.Length ?? 0));
        }

        byte[]? rented = null;
        Span<byte> encoded = maxLength <= MaxStackBytes ? stackalloc byte[MaxStackBytes] : (rented = ArrayPool<byte>.Shared.Rent(maxLength));
        Span<int> lengths = segments.Length <= MaxStackSegments ? stackalloc int[MaxStackSegments] : new int[segments.Length];
        try
        {
            // Encode first: a character the font does not have leaves the content unchanged
            var position = 0;
            for (var i = 0; i < segments.Length; i++)
            {
                if (segments[i].Text is { } text)
                {
                    lengths[i] = font.Encode(text, encoded[position..]);
                    position += lengths[i];
                }
            }

            position = 0;
            _buffer.WriteByte((byte)'[');
            for (var i = 0; i < segments.Length; i++)
            {
                if (i > 0)
                {
                    _buffer.WriteSpace();
                }

                if (segments[i].Text is not null)
                {
                    PdfObjectSerializer.WriteString(_buffer, encoded.Slice(position, lengths[i]), hexadecimal: false);
                    position += lengths[i];
                }
                else
                {
                    _buffer.WriteNumber(segments[i].Adjustment);
                }
            }

            _buffer.WriteAscii("] ");
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    /// <summary>
    /// Shows glyphs at given positions with the current font (<c>TJ</c>), for a text that is already shaped and laid out:
    /// the glyphs are not shaped again. The font must be loaded from a font file (<see cref="PdfFont.Load(ReadOnlySpan{byte}, int)"/>).
    /// </summary>
    /// <param name="glyphs">The glyphs, in the order they are painted, with the positions of their origins from the current text position.</param>
    /// <param name="text">
    /// The text the glyphs show, in logical order, or <see langword="null"/> when it is not known (the glyphs then cannot
    /// be extracted as text). When the glyphs do not show the characters of the text one after the other (a right-to-left
    /// run, a cluster of several glyphs), the text is their replacement text (<c>/ActualText</c>, ISO 32000-2, 14.9.4).
    /// </param>
    /// <returns>The builder.</returns>
    /// <remarks>
    /// The positions assume a character spacing of 0 and a horizontal scaling of 100: change the text matrix to scale the
    /// glyphs. After the call, the text position is after the advance of the last glyph.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">A glyph identifier is not a glyph of the font.</exception>
    /// <exception cref="ArgumentException">A position is not a finite number.</exception>
    /// <exception cref="InvalidOperationException">No text object is open, no font is set, the font is a standard font, or the font size is 0.</exception>
    public PdfContentBuilder ShowGlyphs(ReadOnlySpan<PdfGlyph> glyphs, string? text = null)
    {
        EnsureFont();
        if (_font is not EmbeddedPdfFont font)
            throw new InvalidOperationException("Glyphs can only be shown with a font loaded from a font file: the standard fonts have no glyph identifiers");

        if (_fontSize == 0)
            throw new InvalidOperationException("The font size is 0: the glyphs cannot be moved to their positions");

        // Check first: an invalid glyph leaves the content unchanged
        var glyphCount = font.Face.GlyphCount;
        if (_shapedGlyphs.Length < glyphs.Length)
        {
            _shapedGlyphs = new ShapedGlyph[Math.Max(glyphs.Length, 64)];
        }

        var shaped = _shapedGlyphs.AsSpan(0, glyphs.Length);
        var scale = 1000 / _fontSize;
        var pen = 0d;
        for (var i = 0; i < glyphs.Length; i++)
        {
            var glyph = glyphs[i];
            if ((uint)glyph.GlyphId >= (uint)glyphCount)
                throw new ArgumentOutOfRangeException(nameof(glyphs), glyph.GlyphId, $"The font has {glyphCount} glyphs");

            if (!double.IsFinite(glyph.X) || !double.IsFinite(glyph.Y))
                throw new ArgumentException("The position of a glyph is not a finite number", nameof(glyphs));

            // TJ moves the next glyph by minus the adjustment, in thousandths of the font size (9.4.3)
            var target = glyph.X * scale;
            shaped[i] = new ShapedGlyph(glyph.GlyphId, EmbeddedPdfFont.Round(pen - target), EmbeddedPdfFont.Round(glyph.Y * scale));
            pen = target + font.GetWidth(glyph.GlyphId);
        }

        if (glyphs.IsEmpty)
            return this;

        EnsureFinite(shaped, trailingAdjustment: 0);

        // Each glyph of most texts shows one character: they are recorded without a list of the texts of the glyphs
        if (text is not null && !font.HasColorGlyphs && font.ShowsCharacters(shaped, text))
            return WriteGlyphs(shaped, 0, font.GetUsage(_document).RecordCharacters(shaped, text) ? null : text, nextLine: false);

        var needsActualText = false;
        (int Glyph, string Text)[] mappings = [];
        if (text is not null)
        {
            mappings = font.MapGlyphs(shaped, text, out var inOrder);
            needsActualText = !inOrder;
        }

        var consistent = RecordGlyphs(font, new ShapedText(shaped.ToArray(), 0, mappings, needsActualText));
        needsActualText |= text is not null && !consistent;
        return WriteGlyphs(shaped, 0, needsActualText ? text : null, nextLine: false);
    }

    /// <summary>
    /// Adds a text that is not painted, in its own text object, so that what is drawn at its place as paths or as an image
    /// can be selected, searched and extracted. The text is not shaped and no font needs its characters.
    /// </summary>
    /// <param name="clusters">The parts of the text in logical order, with their positions.</param>
    /// <param name="fontSize">The font size: the height of the selection.</param>
    /// <param name="textMatrix">The text matrix: from the space of the positions to user space.</param>
    /// <returns>The builder.</returns>
    /// <remarks>
    /// The text is shown in the invisible text rendering mode, with a font whose glyph paints nothing. The characters of
    /// a cluster share its width equally, from right to left in a right-to-left word. The control characters and
    /// the characters a <c>ToUnicode</c> CMap cannot have (U+FEFF, U+FFFE, U+FFFF, the unpaired surrogates) are left out.
    /// A cluster of a single mirrored character, such as a bracket, has a replacement text (<c>ActualText</c>), so that it
    /// is not read as its mirror in a right-to-left text, unless the text is only left-to-right.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fontSize"/> is not a positive number.</exception>
    /// <exception cref="ArgumentException">A position or a width is not a finite number, or a width is negative.</exception>
    /// <exception cref="InvalidOperationException">A text object is open.</exception>
    public PdfContentBuilder DrawInvisibleText(ReadOnlySpan<PdfTextCluster> clusters, double fontSize, PdfMatrix textMatrix)
    {
        EnsureNotInText();
        if (!(fontSize > 0) || !double.IsFinite(fontSize))
            throw new ArgumentOutOfRangeException(nameof(fontSize), fontSize, "The font size is not a positive number");

        // Check first: an invalid cluster leaves the content unchanged
        var hasRightToLeft = false;
        foreach (var cluster in clusters)
        {
            ArgumentNullException.ThrowIfNull(cluster.Text, nameof(clusters));
            if (!double.IsFinite(cluster.X) || !double.IsFinite(cluster.Y) || !double.IsFinite(cluster.Width) || cluster.Width < 0)
                throw new ArgumentException("The position or the width of a cluster is not valid", nameof(clusters));

            hasRightToLeft |= HasDirection(cluster.Text, rightToLeft: true);
        }

        // The blank glyph is as wide as the em: the matrix gives it the width of the text, which cannot be 0 as the matrix
        // would not be invertible, and some readers ignore the texts narrower than a hundredth of a point
        const double MinWidth = 0.02;
        var parts = new List<(string[] Texts, PdfMatrix Matrix)>(clusters.Length);
        foreach (var cluster in clusters)
        {
            var texts = GetInvisibleTexts(cluster.Text, hasRightToLeft);
            if (texts.Length == 0)
                continue;

            var width = Math.Max(cluster.Width / texts.Length / fontSize, MinWidth);
            var matrix = new PdfMatrix(width, 0, 0, 1, cluster.X, cluster.Y) * textMatrix;
            var last = new PdfMatrix(1, 0, 0, 1, (texts.Length - 1) * fontSize, 0) * matrix;
            ThrowIfNotFinite([matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F, last.E, last.F], nameof(textMatrix));
            parts.Add((texts, matrix));
        }

        if (parts.Count == 0)
            return this;

        SaveGraphicsState().BeginText();
        SetTextRenderingMode(PdfTextRenderingMode.Invisible).SetCharacterSpacing(0).SetWordSpacing(0).SetHorizontalScaling(100).SetTextRise(0);
        var font = _document.InvisibleTextFont ??= new GlyphlessFont();
        PdfReference? current = null;

        // The brackets of a left-to-right text are not read as their mirror
        var isLeftToRight = !hasRightToLeft && parts.Exists(part => part.Texts.Any(text => HasDirection(text, rightToLeft: false)));
        foreach (var (texts, matrix) in parts)
        {
            SetTextMatrix(matrix);
            var isStringOpen = false;
            foreach (var text in texts)
            {
                var (reference, cid) = font.GetCid(_document, text);

                // The characters of the private use areas have no meaning outside their font: PDF/A needs a replacement
                // text for them (ISO 19005-2, 6.2.11.7.3). A glyph of a mirrored character, such as a bracket, is read as
                // its mirror in a right-to-left text (UAX #9, rule L4), but the text of a cluster is in logical order: the
                // replacement text keeps it.
                var needsActualText = (!isLeftToRight && text is [var single] && UnicodeProperties.IsBidiMirrored(single)) || text.EnumerateRunes().Any(rune => System.Text.Rune.GetUnicodeCategory(rune) is UnicodeCategory.PrivateUse);
                if (isStringOpen && (needsActualText || !reference.Equals(current)))
                {
                    EndString();
                }

                if (!reference.Equals(current))
                {
                    current = reference;
                    WriteName(AddResource(PdfNames.Font, "F", reference));
                    Operator("Tf", fontSize);
                }

                if (needsActualText)
                {
                    WriteName("Span");
                    PdfObjectSerializer.Write(_buffer, new PdfDictionary { [PdfNames.ActualText] = PdfString.FromText(text) }, ReferenceWriter.Identity);
                    _buffer.WriteSpace();
                    Operator("BDC");
                }

                if (!isStringOpen)
                {
                    _buffer.WriteAscii("<");
                    isStringOpen = true;
                }

                _buffer.WriteAscii(cid.ToString("X4", CultureInfo.InvariantCulture));
                if (needsActualText)
                {
                    EndString();
                    Operator("EMC");
                }
            }

            if (isStringOpen)
            {
                EndString();
            }

            void EndString()
            {
                _buffer.WriteAscii("> ");
                Operator("Tj");
                isStringOpen = false;
            }
        }

        return EndText().RestoreGraphicsState();
    }

    /// <summary>Whether a text has a letter of a direction.</summary>
    internal static bool HasDirection(string text, bool rightToLeft)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            var category = UnicodeProperties.GetBidiClass(rune.Value);
            if (rightToLeft ? category is UnicodeBidirectionalCategory.RightToLeft or UnicodeBidirectionalCategory.RightToLeftArabic : category is UnicodeBidirectionalCategory.LeftToRight)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Gets the texts of the glyphs of a cluster, from left to right: its characters without the ones that cannot be shown.
    /// The readers find the spaces between the words, and the order of a right-to-left word, from the glyphs of the
    /// characters. A cluster whose characters have no evident order (a word with letters or digits of both directions) has
    /// one glyph.
    /// </summary>
    /// <param name="value">The text of the cluster.</param>
    /// <param name="hasRightToLeft">Whether a cluster of the text has a right-to-left letter.</param>
    private static string[] GetInvisibleTexts(string value, bool hasRightToLeft)
    {
        var text = new System.Text.StringBuilder(value.Length);
        var (isLeft, isRight, isNumber) = (false, false, false);
        for (var i = 0; i < value.Length;)
        {
            if (System.Text.Rune.DecodeFromUtf16(value.AsSpan(i), out var rune, out var length) is System.Buffers.OperationStatus.Done
                && rune.Value is not (0xFEFF or 0xFFFE or 0xFFFF)
                && !System.Text.Rune.IsControl(rune))
            {
                text.Append(value, i, length);
                var category = UnicodeProperties.GetBidiClass(rune.Value);
                isLeft |= category is UnicodeBidirectionalCategory.LeftToRight;
                isRight |= category is UnicodeBidirectionalCategory.RightToLeft or UnicodeBidirectionalCategory.RightToLeftArabic;
                isNumber |= category is UnicodeBidirectionalCategory.EuropeanNumber or UnicodeBidirectionalCategory.ArabicNumber;
            }

            i += length;
        }

        if (text.Length == 0)
            return [];

        var shown = text.ToString();
        var texts = new List<string>();
        var isSplit = isRight ? !isLeft && !isNumber : isLeft || isNumber || !hasRightToLeft;
        if (isSplit)
        {
            for (var enumerator = StringInfo.GetTextElementEnumerator(shown); enumerator.MoveNext();)
            {
                AddText(texts, enumerator.GetTextElement());
            }
        }
        else
        {
            AddText(texts, shown);
        }

        if (isRight && isSplit)
        {
            texts.Reverse();
        }

        return [.. texts];

        // A text that is too long for a ToUnicode CMap is cut
        static void AddText(List<string> texts, string text)
        {
            const int MaxLength = 64;
            while (text.Length > MaxLength)
            {
                var length = char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
                texts.Add(text[..length]);
                text = text[length..];
            }

            texts.Add(text);
        }
    }

    /// <summary>Shows a line of text at a position, in its own text object: <c>BT</c>, <c>Tf</c>, <c>Td</c>, <c>Tj</c>, <c>ET</c>.</summary>
    /// <param name="text">The text.</param>
    /// <param name="font">The font.</param>
    /// <param name="fontSize">The font size.</param>
    /// <param name="x">The x coordinate of the start of the baseline.</param>
    /// <param name="y">The y coordinate of the baseline.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">A character of the text has no glyph in the font.</exception>
    public PdfContentBuilder DrawText(string text, PdfFont font, double fontSize, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(font);

        // Check first: a character the font does not have, or a number that is not finite, leaves the content unchanged
        font.ValidateText(text);
        ThrowIfNotFinite(fontSize);
        ThrowIfNotFinite(x);
        ThrowIfNotFinite(y);
        return BeginText().SetFont(font, fontSize).MoveTextPosition(x, y).ShowText(text).EndText();
    }

    /// <summary>
    /// Draws a text in a rectangle, broken into lines that fit its width at the break opportunities of the Unicode line
    /// breaking algorithm (UAX #14): after the spaces and the hyphens, between ideographs. A word wider than the rectangle
    /// is broken between its characters. The line feeds of the text start new paragraphs. The lines that do not fit in the
    /// height of the rectangle are not drawn.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="font">The font.</param>
    /// <param name="fontSize">The font size.</param>
    /// <param name="rectangle">The rectangle: the first baseline is below its top by the ascent of the font.</param>
    /// <param name="options">The alignment, the line height and the hyphenation, or <see langword="null"/> for the defaults.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">A character of the text has no glyph in the font. Nothing is drawn.</exception>
    public PdfContentBuilder DrawTextBox(string text, PdfFont font, double fontSize, PdfRectangle rectangle, PdfTextBoxOptions? options = null) => DrawTextBox(text, startIndex: 0, font, fontSize, rectangle, options, out _);

    /// <summary>
    /// Draws a text in a rectangle, broken into lines, and returns the text that does not fit, to draw it in another
    /// rectangle (the next column or page). For a text of many pages, <see cref="DrawTextBox(string, int, PdfFont, double, PdfRectangle, PdfTextBoxOptions?, out int)"/>
    /// does not copy the text that does not fit.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="font">The font.</param>
    /// <param name="fontSize">The font size, more than 0.</param>
    /// <param name="rectangle">The rectangle: the first baseline is below its top by the ascent of the font.</param>
    /// <param name="options">The alignment, the line height and the hyphenation, or <see langword="null"/> for the defaults.</param>
    /// <param name="remainingText">The text of the lines that do not fit in the height of the rectangle, from the start of the first of them; empty when the whole text is drawn.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">A character of the text has no glyph in the font. Nothing is drawn.</exception>
    public PdfContentBuilder DrawTextBox(string text, PdfFont font, double fontSize, PdfRectangle rectangle, PdfTextBoxOptions? options, out string remainingText)
    {
        DrawTextBox(text, startIndex: 0, font, fontSize, rectangle, options, out var nextIndex);
        remainingText = text[nextIndex..];
        return this;
    }

    /// <summary>
    /// Draws a text in a rectangle, broken into lines, from a position of the text, and returns the position of the first
    /// line that does not fit, to continue in another rectangle (the next column or page) without copying the rest of the
    /// text. The lines are those of the text from <paramref name="startIndex"/>: the text before it is not read.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="startIndex">The position where the first line starts: 0, then the value of <paramref name="nextIndex"/> of the previous call.</param>
    /// <param name="font">The font.</param>
    /// <param name="fontSize">The font size, more than 0.</param>
    /// <param name="rectangle">The rectangle: the first baseline is below its top by the ascent of the font.</param>
    /// <param name="options">The alignment, the line height and the hyphenation, or <see langword="null"/> for the defaults.</param>
    /// <param name="nextIndex">
    /// The position of the first line that does not fit in the height of the rectangle, or the length of the text when the
    /// text is drawn to its end. It is <paramref name="startIndex"/> when the rectangle has no room for a line: a larger
    /// rectangle is needed to continue.
    /// </param>
    /// <returns>The builder.</returns>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Pdf.Tests/PdfContentBuilderTests.cs" ref:region="Pdf_TextBoxPages" ref:dedent="true">
    /// var document = new PdfDocument();
    /// var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
    ///
    /// // Each page starts at the first line that did not fit the previous one
    /// var index = 0;
    /// while (index &lt; text.Length)
    /// {
    ///     var builder = document.Pages.Add(PdfSize.A4).CreateContentBuilder();
    ///     builder.DrawTextBox(text, index, font, 11, new PdfRectangle(50, 50, 545, 792), options: null, out index);
    /// }
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException">A character of the text, from <paramref name="startIndex"/>, has no glyph in the font. Nothing is drawn.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="startIndex"/> is negative or greater than the length of the text.</exception>
    public PdfContentBuilder DrawTextBox(string text, int startIndex, PdfFont font, double fontSize, PdfRectangle rectangle, PdfTextBoxOptions? options, out int nextIndex)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(startIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(startIndex, text.Length);
        ArgumentNullException.ThrowIfNull(font);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fontSize);
        ThrowIfNotFinite(fontSize);
        options ??= new PdfTextBoxOptions();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.LineHeight, nameof(options));
        ThrowIfNotFinite(options.LineHeight, nameof(options));
        EnsureNotInText();

        // Lay out first: a character the font does not have leaves the content unchanged. The text after the lines that fit
        // is not laid out, unless it may have such a character, which is an error wherever it is: laying out the rest of a
        // long text for each page it continues on would be quadratic. All the text is laid out when the rectangle has room
        // for more lines than the text has characters: lines can be empty.
        var maxLines = int.MaxValue;
        var length = text.Length - startIndex;
        if (GetFittingLineCount(length, font, fontSize, options.LineHeight, rectangle.Height) is var fittingLines && fittingLines < length && PdfTextWrapper.CanShow(text, startIndex, font))
        {
            maxLines = fittingLines;
        }

        var lines = PdfTextWrapper.Wrap(text, font, fontSize, rectangle.Width, options.Hyphenator, useCharacterWidths: true, usePrefixes: true, maxLines, startIndex, canShowText: maxLines != int.MaxValue);
        var count = GetFittingLineCount(lines.Count, font, fontSize, options.LineHeight, rectangle.Height);
        nextIndex = count < lines.Count ? lines[count].Start : text.Length;
        return DrawLines(lines, PlaceLines(lines, count, font, fontSize, rectangle.Left, rectangle.Width, rectangle.Top, options.Alignment, options.LineHeight), font, fontSize);
    }

    /// <summary>
    /// Draws a table in a rectangle: the rows from the top of the rectangle, as many as fit in its height, with the
    /// borders, the backgrounds and the texts of the cells broken into lines. Call it again with the result to continue
    /// the table in another rectangle (on the next page): the header rows are drawn again at its top.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="rectangle">The rectangle: the table starts at its top left corner, and the widths of its columns are computed from its width.</param>
    /// <param name="previous">The result of the call that drew the previous part of the table, or <see langword="null"/> to draw it from the start.</param>
    /// <returns>Whether the whole table is drawn, the bottom of the part drawn, and where the next part starts.</returns>
    /// <remarks>
    /// A row that does not fit in the height left is drawn in the next rectangle, unless it is the first row of the
    /// rectangle after the header rows: the lines of its cells are then split between the rectangles. When the first
    /// rectangle has no room for a row, nothing is drawn and the table starts in the next one. The widths of the columns
    /// are computed once, and computed again only when the width of the rectangle changes, so that the columns of the
    /// parts are aligned.
    /// </remarks>
    /// <exception cref="ArgumentException">A character of a cell has no glyph in its font, the cells of a row span more columns than the table has, or <paramref name="previous"/> is the result of a complete table. Nothing is drawn.</exception>
    /// <exception cref="InvalidOperationException">The table has no column, or the rectangle is too small for the header rows and a line of the next row.</exception>
    public PdfTableDrawResult DrawTable(PdfTable table, PdfRectangle rectangle, PdfTableDrawResult? previous = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        EnsureNotInText();
        return PdfTableRenderer.Draw(this, table, rectangle, previous);
    }

    internal static int GetFittingLineCount(int lineCount, PdfFont font, double fontSize, double lineHeight, double height)
    {
        var ascent = font.Ascent * fontSize / 1000;
        var descent = font.Descent * fontSize / 1000;
        var count = 0;
        while (count < lineCount && -ascent - (count * lineHeight * fontSize) + descent >= -height - 1e-9)
        {
            count++;
        }

        return count;
    }

    /// <summary>
    /// Places the first lines of a text before anything is written: coordinates that are not finite, or too large, throw.
    /// The adjustment is the one of the spaces of a justified line, in thousandths of the font size, or 0.
    /// </summary>
    internal static (double X, double Y, double Adjustment)[] PlaceLines(List<PdfTextWrapper.Line> lines, int count, PdfFont font, double fontSize, double left, double width, double top, PdfTextAlignment alignment, double lineHeightFactor)
    {
        var ascent = font.Ascent * fontSize / 1000;
        var lineHeight = lineHeightFactor * fontSize;
        var positions = new (double X, double Y, double Adjustment)[count];
        for (var i = 0; i < count; i++)
        {
            var line = lines[i];
            if (line.Text.Length == 0)
                continue;

            var free = width - font.GetTextWidth(line.Text, fontSize);
            var x = alignment switch
            {
                PdfTextAlignment.Center => left + (free / 2),
                PdfTextAlignment.Right => left + free,
                _ => left,
            };
            var y = top - ascent - (i * lineHeight);

            // The space left is shared by the gaps between the words: TJ moves the text by minus the adjustment
            var gaps = alignment == PdfTextAlignment.Justify && !line.EndsParagraph && free > 0 ? line.Text.AsSpan().Count(' ') : 0;
            var adjustment = gaps > 0 ? -free / gaps * 1000 / fontSize : 0;
            ThrowIfNotFinite([x, y, adjustment], "rectangle");
            positions[i] = (x, y, adjustment);
        }

        return positions;
    }

    /// <summary>Draws the first lines of a text at their positions (<see cref="PlaceLines"/>), in one text object.</summary>
    internal PdfContentBuilder DrawLines(List<PdfTextWrapper.Line> lines, (double X, double Y, double Adjustment)[] positions, PdfFont font, double fontSize)
    {
        if (positions.Length == 0)
            return this;

        BeginText().SetFont(font, fontSize);
        for (var i = 0; i < positions.Length; i++)
        {
            var text = lines[i].Text;
            if (text.Length == 0)
                continue;

            var (x, y, adjustment) = positions[i];
            SetTextMatrix(PdfMatrix.CreateTranslation(x, y));
            if (adjustment != 0)
            {
                var words = text.Split(' ');
                var segments = new List<PdfTextSegment>(words.Length * 2);
                for (var w = 0; w < words.Length; w++)
                {
                    segments.Add(PdfTextSegment.FromText(w < words.Length - 1 ? words[w] + " " : words[w]));
                    if (w < words.Length - 1)
                    {
                        segments.Add(PdfTextSegment.FromAdjustment(adjustment));
                    }
                }

                ShowText([.. segments]);
            }
            else
            {
                ShowText(text);
            }
        }

        return EndText();
    }

    /// <summary>Draws an image in a rectangle of the user space: <c>q</c>, <c>cm</c>, <c>Do</c>, <c>Q</c>. The image is added to the resources.</summary>
    /// <param name="image">The image.</param>
    /// <param name="x">The x coordinate of the lower-left corner.</param>
    /// <param name="y">The y coordinate of the lower-left corner.</param>
    /// <param name="width">The width of the image on the page.</param>
    /// <param name="height">The height of the image on the page.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder DrawImage(PdfImage image, double x, double y, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(image);
        ThrowIfNotFinite(x);
        ThrowIfNotFinite(y);
        ThrowIfNotFinite(width);
        ThrowIfNotFinite(height);
        EnsureNotCompleted();
        EnsureNotInText();
        var name = AddResource(PdfNames.XObject, "Im", image.GetReference(_document));
        SaveGraphicsState();
        Transform(new PdfMatrix(width, 0, 0, height, x, y));
        WriteName(name);
        Operator("Do");
        return RestoreGraphicsState();
    }

    /// <summary>Paints a form XObject (<c>Do</c>). The form is added to the resources.</summary>
    /// <param name="form">The form, of the document of the builder.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">The form belongs to another document.</exception>
    public PdfContentBuilder DrawForm(PdfForm form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (form.Document != _document)
            throw new ArgumentException("The form belongs to another document", nameof(form));

        EnsureNotInText();
        WriteName(AddResource(PdfNames.XObject, "Fm", form.Reference));
        return Operator("Do");
    }

    /// <summary>Sets the parameters of a graphics state parameter dictionary (<c>gs</c>), such as the transparency. The dictionary is added to the resources.</summary>
    /// <param name="graphicsState">The parameters.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder SetGraphicsState(PdfExtGState graphicsState)
    {
        ArgumentNullException.ThrowIfNull(graphicsState);
        WriteName(AddResource(PdfNames.ExtGState, "GS", graphicsState.GetReference(_document)));
        return Operator("gs");
    }

    /// <summary>Paints a shading over the clipping region (<c>sh</c>). The shading is added to the resources.</summary>
    /// <param name="shading">The shading, in the current user space.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder PaintShading(PdfShading shading)
    {
        ArgumentNullException.ThrowIfNull(shading);
        EnsureNotInText();
        WriteName(AddResource(PdfNames.Shading, "Sh", shading.GetReference(_document)));
        return Operator("sh");
    }

    /// <summary>Sets a colored pattern as the nonstroking color (<c>/Pattern cs</c>, <c>scn</c>). The pattern is added to the resources.</summary>
    /// <param name="pattern">The pattern: a shading pattern or a colored tiling pattern.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">The pattern is an uncolored tiling pattern, or it belongs to another document.</exception>
    public PdfContentBuilder SetFillPattern(PdfPattern pattern) => SetPattern(pattern, color: null, stroke: false);

    /// <summary>Sets a colored pattern as the stroking color (<c>/Pattern CS</c>, <c>SCN</c>). The pattern is added to the resources.</summary>
    /// <param name="pattern">The pattern: a shading pattern or a colored tiling pattern.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">The pattern is an uncolored tiling pattern, or it belongs to another document.</exception>
    public PdfContentBuilder SetStrokePattern(PdfPattern pattern) => SetPattern(pattern, color: null, stroke: true);

    /// <summary>Sets an uncolored tiling pattern, painted with a color, as the nonstroking color. The pattern is added to the resources.</summary>
    /// <param name="pattern">The uncolored pattern.</param>
    /// <param name="color">The color the cell is painted with.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">The pattern is colored, or it belongs to another document.</exception>
    public PdfContentBuilder SetFillPattern(PdfTilingPattern pattern, PdfColor color) => SetPattern(pattern, color, stroke: false);

    /// <summary>Sets an uncolored tiling pattern, painted with a color, as the stroking color. The pattern is added to the resources.</summary>
    /// <param name="pattern">The uncolored pattern.</param>
    /// <param name="color">The color the cell is painted with.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">The pattern is colored, or it belongs to another document.</exception>
    public PdfContentBuilder SetStrokePattern(PdfTilingPattern pattern, PdfColor color) => SetPattern(pattern, color, stroke: true);

    /// <summary>Paints an external object of the resources by its name (<c>Do</c>).</summary>
    /// <param name="name">The name of the object in the <c>/XObject</c> resources.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder PaintXObject(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        EnsureNotInText();
        WriteName(name);
        return Operator("Do");
    }

    /// <summary>Begins a marked-content sequence (<c>BMC</c>).</summary>
    /// <param name="tag">The tag, such as <c>Span</c> or <c>Artifact</c>.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder BeginMarkedContent(string tag)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        EnsureNotCompleted();
        _markedContentDepth++;
        WriteName(tag);
        return Operator("BMC");
    }

    /// <summary>Begins a marked-content sequence with a property list (<c>BDC</c>), such as <c>&lt;&lt;/MCID 0&gt;&gt;</c>.</summary>
    /// <param name="tag">The tag.</param>
    /// <param name="properties">The property list, written inline. It must not contain references.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder BeginMarkedContent(string tag, PdfDictionary properties)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        ArgumentNullException.ThrowIfNull(properties);
        EnsureNotCompleted();
        WriteTagAndProperties(tag, properties);
        _markedContentDepth++;
        return Operator("BDC");
    }

    /// <summary>
    /// Begins the content of an optional content group, a layer (<c>/OC</c> marked content, ISO 32000-2, 8.11.3.2): the
    /// content until the matching <see cref="EndMarkedContent"/> is shown when the group is on.
    /// </summary>
    /// <param name="group">The group, of the document of the builder (<see cref="PdfOptionalContentProperties.AddGroup(string, bool)"/>).</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentException">The group belongs to another document.</exception>
    public PdfContentBuilder BeginOptionalContent(PdfOptionalContentGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (group.Document != _document)
            throw new ArgumentException("The group belongs to another document", nameof(group));

        return BeginMarkedContentWithResource("OC", group.Reference);
    }

    /// <summary>Begins a marked-content sequence whose property list is a resource of the <c>/Properties</c> category (<c>BDC</c> with a name, ISO 32000-2, 14.6.2), such as an optional content group.</summary>
    internal PdfContentBuilder BeginMarkedContentWithResource(string tag, PdfObject properties)
    {
        var name = AddResource(PdfName.Create("Properties"), "MC", properties);
        _markedContentDepth++;
        WriteName(tag);
        WriteName(name);
        return Operator("BDC");
    }

    /// <summary>
    /// Begins the marked content of an element of the structure tree (<c>BDC</c> with a marked-content identifier, ISO
    /// 32000-2, 14.7.5.2): the content until the matching <see cref="EndMarkedContent"/> belongs to the element.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="InvalidOperationException">The builder writes the content of a pattern, or of a form whose page is not known (see <see cref="PdfForm.CreateContentBuilder(PdfPage)"/>).</exception>
    /// <exception cref="ArgumentException">The element belongs to another document.</exception>
    public PdfContentBuilder BeginStructureElement(PdfStructureElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (_page is null)
            throw new InvalidOperationException("Only the content of a page, or of a form painted on a known page, can be tagged");

        if (element.Tree != _document.StructureTree)
            throw new ArgumentException("The element is in the structure tree of another document", nameof(element));

        EnsureNotCompleted();

        var mcid = element.Tree.AddMarkedContent(element, _page, _form);
        ArgumentException.ThrowIfNullOrEmpty(element.Type, nameof(element));

        // Written without a dictionary: a page has a sequence for each paragraph or cell
        WriteName(element.Dictionary.GetName(PdfNames.S)!);
        _buffer.WriteAscii("<</MCID ");
        _buffer.WriteInteger(mcid);
        _buffer.WriteAscii(">> ");
        _markedContentDepth++;
        return Operator("BDC");
    }

    /// <summary>
    /// Begins an artifact (<c>/Artifact BDC</c>, 14.8.2.2): content that is not part of the logical structure, such as a
    /// page number or a decoration, until the matching <see cref="EndMarkedContent"/>.
    /// </summary>
    /// <param name="type">The kind of artifact.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder BeginArtifact(PdfArtifactType type = PdfArtifactType.Unspecified)
    {
        if (type == PdfArtifactType.Unspecified)
            return BeginMarkedContent("Artifact");

        var name = type switch
        {
            PdfArtifactType.Pagination => PaginationName,
            PdfArtifactType.Layout => LayoutName,
            PdfArtifactType.Page => PageName,
            PdfArtifactType.Background => BackgroundName,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "The artifact type is not valid."),
        };
        EnsureNotCompleted();
        WriteName(ArtifactName);
        _buffer.WriteAscii("<</Type ");
        PdfObjectSerializer.WriteName(_buffer, name);
        _buffer.WriteAscii(">> ");
        _markedContentDepth++;
        return Operator("BDC");
    }

    /// <summary>Ends the marked-content sequence of the matching <c>BeginMarkedContent</c> call (<c>EMC</c>).</summary>
    /// <returns>The builder.</returns>
    /// <exception cref="InvalidOperationException">No marked-content sequence is open.</exception>
    public PdfContentBuilder EndMarkedContent()
    {
        if (_markedContentDepth == 0)
            throw new InvalidOperationException("No marked-content sequence is open");

        EnsureNotCompleted();

        _markedContentDepth--;
        return Operator("EMC");
    }

    /// <summary>Marks a point of the content (<c>MP</c>).</summary>
    /// <param name="tag">The tag.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder MarkPoint(string tag)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        WriteName(tag);
        return Operator("MP");
    }

    /// <summary>Marks a point of the content with a property list (<c>DP</c>).</summary>
    /// <param name="tag">The tag.</param>
    /// <param name="properties">The property list, written inline.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder MarkPoint(string tag, PdfDictionary properties)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        ArgumentNullException.ThrowIfNull(properties);
        WriteTagAndProperties(tag, properties);
        return Operator("DP");
    }

    /// <summary>Appends content as it is, for operators the builder has no method for. The builder does not check it.</summary>
    /// <param name="content">The content, in the syntax of content streams.</param>
    /// <returns>The builder.</returns>
    public PdfContentBuilder AppendRawContent(ReadOnlySpan<byte> content)
    {
        EnsureNotCompleted();
        _stream.AppendData(content);
        if (content.Length > 0 && content[^1] is not ((byte)'\n' or (byte)'\r' or (byte)' '))
        {
            _stream.AppendData("\n"u8);
        }

        return this;
    }

    /// <summary>
    /// Adds an object to a category of the resources and returns its name; an object already there keeps its name. The
    /// names of the objects of a category are indexed, so that a page with many resources does not scan them on each
    /// call; the index is rebuilt when the dictionary changes outside the builder.
    /// </summary>
    internal PdfName AddResource(PdfName category, string prefix, PdfObject reference)
    {
        EnsureNotCompleted();
        if (_resources.Get<PdfDictionary>(category) is not { } dictionary)
        {
            dictionary = new PdfDictionary();
            _resources[category] = dictionary;
        }

        _resourceIndexes ??= [];
        if (!_resourceIndexes.TryGetValue(category, out var index) || !ReferenceEquals(index.Dictionary, dictionary) || index.Version != dictionary.Version)
        {
            index = new ResourceIndex(dictionary);
            _resourceIndexes[category] = index;
        }

        if (index.Names.TryGetValue(reference, out var existing))
            return existing;

        // The first free name of the prefix: the numbers below the last one given are taken
        index.NextNumbers.TryGetValue(prefix, out var number);
        for (number = Math.Max(number, 1); ; number++)
        {
            var name = PdfName.Create(prefix + number.ToString(CultureInfo.InvariantCulture));
            if (!dictionary.ContainsKey(name))
            {
                dictionary[name] = reference;
                index.Names[reference] = name;
                index.NextNumbers[prefix] = number + 1;
                index.Version = dictionary.Version;
                return name;
            }
        }
    }

    /// <summary>
    /// Shows texts with an embedded font: the glyphs the shaping gives, from left to right, in <c>TJ</c> arrays whose
    /// numbers move each glyph to its position, and a text rise (<c>Ts</c>) for the glyphs above or below the baseline.
    /// The text is a replacement text (<c>/ActualText</c>, ISO 32000-2, 14.9.4) when the glyphs cannot give it back.
    /// </summary>
    private PdfContentBuilder ShowShapedText(ReadOnlySpan<PdfTextSegment> segments, bool nextLine)
    {
        EnsureFont();
        var font = (EmbeddedPdfFont)_font!;

        // Shape first: a character the font does not have leaves the content unchanged
        if (segments is [{ Text: { } singleText }])
            return ShowShapedText(singleText, font.Shape(singleText), font, nextLine);

        var glyphs = new List<ShapedGlyph>();
        var pendingAdjustment = 0d;
        var needsActualText = false;
        var shapedTexts = new List<ShapedText>();
        foreach (var segment in segments)
        {
            if (segment.Text is null)
            {
                pendingAdjustment += segment.Adjustment;
                continue;
            }

            var shaped = font.Shape(segment.Text);
            shapedTexts.Add(shaped);
            needsActualText |= shaped.NeedsActualText;
            glyphs.EnsureCapacity(glyphs.Count + shaped.Glyphs.Length);
            foreach (var glyph in shaped.Glyphs)
            {
                glyphs.Add(glyph with { Adjustment = glyph.Adjustment + pendingAdjustment });
                pendingAdjustment = 0;
            }

            pendingAdjustment += shaped.TrailingAdjustment;
        }

        EnsureFinite(CollectionsMarshal.AsSpan(glyphs), pendingAdjustment);
        foreach (var shaped in shapedTexts)
        {
            needsActualText |= !RecordGlyphs(font, shaped);
        }

        // The replacement text is the texts of the segments, made when the glyphs cannot give it back
        string? actualText = null;
        if (needsActualText)
        {
            var text = new System.Text.StringBuilder();
            foreach (var segment in segments)
            {
                text.Append(segment.Text);
            }

            actualText = text.ToString();
        }

        return WriteGlyphs(CollectionsMarshal.AsSpan(glyphs), pendingAdjustment, actualText, nextLine);
    }

    private PdfContentBuilder ShowShapedText(string text, ShapedText shaped, EmbeddedPdfFont font, bool nextLine)
    {
        EnsureFinite(shaped.Glyphs, shaped.TrailingAdjustment);
        var needsActualText = !RecordGlyphs(font, shaped) || shaped.NeedsActualText;
        return WriteGlyphs(shaped.Glyphs, shaped.TrailingAdjustment, needsActualText ? text : null, nextLine);
    }

    /// <summary>Shows a line of text at a position as <see cref="DrawText"/> does, with the glyphs of the text when it was already shaped to measure it.</summary>
    internal PdfContentBuilder DrawShapedText(string text, ShapedText shaped, EmbeddedPdfFont font, double fontSize, double x, double y)
    {
        font.ValidateText(text);
        ThrowIfNotFinite(fontSize);
        ThrowIfNotFinite(x);
        ThrowIfNotFinite(y);
        return BeginText().SetFont(font, fontSize).MoveTextPosition(x, y).ShowShapedText(text, shaped, font, nextLine: false).EndText();
    }

    // The adjustments and the heights of the glyphs, which are sums and products of the numbers of the caller, before any of them
    // is written
    private void EnsureFinite(ReadOnlySpan<ShapedGlyph> glyphs, double trailingAdjustment)
    {
        ThrowIfNotFinite(trailingAdjustment, nameof(glyphs));
        foreach (ref readonly var glyph in glyphs)
        {
            ThrowIfNotFinite(glyph.Adjustment, nameof(glyphs));
            if (glyph.Rise != 0)
            {
                ThrowIfNotFinite(_textRise + (glyph.Rise * _fontSize / 1000), nameof(glyphs));
            }
        }
    }

    /// <summary>
    /// Records the glyphs of a shaped text in the fonts of the document: the outlines in the subset of the font, the
    /// glyphs drawn with their colors in its Type 3 fonts.
    /// </summary>
    /// <returns><see langword="false"/> when a glyph already shows another text in the document.</returns>
    private bool RecordGlyphs(EmbeddedPdfFont font, ShapedText shaped)
    {
        if (!font.HasColorGlyphs)
            return font.GetUsage(_document).Record(shaped);

        var colors = font.GetColorUsage(_document);
        var outlines = new List<ShapedGlyph>(shaped.Glyphs.Length);
        var isType3 = font.FindType3Glyphs(shaped.Glyphs);
        var outlineIdentifiers = new HashSet<int>();
        var colorIdentifiers = new HashSet<int>();
        for (var i = 0; i < shaped.Glyphs.Length; i++)
        {
            var glyph = shaped.Glyphs[i];
            if (isType3[i])
            {
                colors.GetCode(_document, glyph.Glyph);
                colorIdentifiers.Add(glyph.Glyph);
            }
            else
            {
                outlines.Add(glyph);
                outlineIdentifiers.Add(glyph.Glyph);
            }
        }

        var consistent = true;
        var mappings = new List<(int Glyph, string Text)>(shaped.Mappings.Length);
        foreach (var (glyph, text) in shaped.Mappings)
        {
            // A glyph that draws nothing can be shown with both fonts
            if (colorIdentifiers.Contains(glyph))
            {
                consistent &= colors.Record(_document, glyph, text);
            }

            if (outlineIdentifiers.Contains(glyph))
            {
                mappings.Add((glyph, text));
            }
        }

        if (outlines.Count > 0 || mappings.Count > 0)
        {
            consistent &= font.GetUsage(_document).Record(new ShapedText([.. outlines], shaped.TrailingAdjustment, [.. mappings], shaped.NeedsActualText));
        }

        return consistent;
    }

    /// <summary>
    /// Writes glyphs from left to right: <c>TJ</c> arrays whose numbers move each glyph to its position, a text rise
    /// (<c>Ts</c>) for the glyphs above or below the baseline, and the replacement text of the glyphs when there is one.
    /// The glyphs a font draws with their colors are shown with its Type 3 fonts: the font changes (<c>Tf</c>) in the
    /// middle of the text, then the font of the outlines is set again.
    /// </summary>
    private PdfContentBuilder WriteGlyphs(ReadOnlySpan<ShapedGlyph> glyphs, double pendingAdjustment, string? actualText, bool nextLine)
    {
        // The identifiers of the glyphs are formatted in place: a string for each glyph was most of what the text of a page allocated
        // (not with stackalloc: the JIT compiler would optimize this long method the first time it is called)
        InlineArray8<char> hexBuffer = default;
        Span<char> hex = hexBuffer;
        var needsActualText = actualText is not null;
        if (needsActualText)
        {
            WriteName("Span");
            PdfObjectSerializer.Write(_buffer, new PdfDictionary { [PdfNames.ActualText] = PdfString.FromText(actualText!) }, ReferenceWriter.Identity);
            _buffer.WriteSpace();
            Operator("BDC");
        }

        if (nextLine)
        {
            Operator("T*");
        }

        var mixedFont = _font is EmbeddedPdfFont { HasColorGlyphs: true } colorFont ? colorFont : null;
        var isType3 = mixedFont?.FindType3Glyphs(glyphs);
        var baseFont = mixedFont?.GetReference(_document);
        var currentFont = baseFont;
        var rise = 0d;
        var start = 0;
        do
        {
            // The glyphs at one height: one TJ array
            var end = start;
            while (end < glyphs.Length && glyphs[end].Rise == glyphs[start].Rise)
            {
                end++;
            }

            if (end > start && glyphs[start].Rise != rise)
            {
                rise = glyphs[start].Rise;
                Operator("Ts", _textRise + (rise * _fontSize / 1000));
            }

            _buffer.WriteByte((byte)'[');
            var inString = false;
            var isEmpty = true;
            for (var i = start; i < end; i++)
            {
                var glyph = glyphs[i];
                var code = glyph.Glyph;
                var codeFormat = "X4";
                if (mixedFont is not null)
                {
                    PdfReference font;
                    if (isType3![i])
                    {
                        (font, code) = mixedFont.GetColorUsage(_document).GetCode(_document, code);
                        codeFormat = "X2";
                    }
                    else
                    {
                        font = mixedFont.GetUsage(_document).Reference;
                    }

                    if (!font.Equals(currentFont))
                    {
                        EndGlyphArray(ref inString, isEmpty);
                        SelectFont(font);
                        currentFont = font;
                        _buffer.WriteByte((byte)'[');
                    }
                }

                if (glyph.Adjustment != 0)
                {
                    if (inString)
                    {
                        _buffer.WriteByte((byte)'>');
                        inString = false;
                    }

                    _buffer.WriteNumber(glyph.Adjustment);
                }

                if (!inString)
                {
                    _buffer.WriteByte((byte)'<');
                    inString = true;
                }

                code.TryFormat(hex, out var hexLength, codeFormat, CultureInfo.InvariantCulture);
                _buffer.WriteAscii(hex[..hexLength]);
                isEmpty = false;
            }

            if (end == glyphs.Length && pendingAdjustment != 0)
            {
                if (inString)
                {
                    _buffer.WriteByte((byte)'>');
                    inString = false;
                }

                _buffer.WriteNumber(pendingAdjustment);
                isEmpty = false;
            }

            EndGlyphArray(ref inString, isEmpty: isEmpty && mixedFont is not null);
            start = end;
        }
        while (start < glyphs.Length);

        if (baseFont is not null && !baseFont.Equals(currentFont))
        {
            SelectFont(baseFont);
        }

        if (rise != 0)
        {
            Operator("Ts", _textRise);
        }

        if (needsActualText)
        {
            Operator("EMC");
        }

        return this;
    }

    /// <summary>Ends a <c>TJ</c> array; an empty one is left out.</summary>
    private void EndGlyphArray(ref bool inString, bool isEmpty)
    {
        if (inString)
        {
            _buffer.WriteByte((byte)'>');
            inString = false;
        }

        if (isEmpty)
        {
            // The array is the only thing in the buffer: the operators before it are written
            _buffer.Clear();
            return;
        }

        _buffer.WriteAscii("] ");
        Operator("TJ");
    }

    /// <summary>Sets a font of the resources with the current font size (<c>Tf</c>), without changing the font the builder measures with.</summary>
    private void SelectFont(PdfReference font)
    {
        WriteName(AddResource(PdfNames.Font, "F", font));
        Operator("Tf", _fontSize);
    }

    private PdfContentBuilder SetPattern(PdfPattern pattern, PdfColor? color, bool stroke)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var isUncolored = pattern is PdfTilingPattern { IsColored: false };
        if (isUncolored != color.HasValue)
            throw new ArgumentException(isUncolored ? "An uncolored tiling pattern needs a color" : "A colored pattern has its own colors", nameof(pattern));

        if (pattern is PdfTilingPattern tiling && tiling.Document != _document)
            throw new ArgumentException("The pattern belongs to another document", nameof(pattern));

        var name = AddResource(PdfNames.Pattern, "P", pattern.GetReference(_document));
        WriteName(color is { } value ? GetPatternColorSpace(value.ColorSpace) : "Pattern");
        Operator(stroke ? "CS" : "cs");

        // An uncolored pattern is in a pattern color space whose underlying color space is that of the color (8.7.3.3)
        if (color is { } components)
        {
            foreach (var component in components.GetComponents())
            {
                _buffer.WriteNumber(component);
                _buffer.WriteSpace();
            }
        }

        WriteName(name);
        return Operator(stroke ? "SCN" : "scn");
    }

    /// <summary>Gets the name of the color space resource <c>[/Pattern /DeviceX]</c>, adding it when the resources do not have it.</summary>
    private PdfName GetPatternColorSpace(PdfDeviceColorSpace colorSpace)
    {
        var underlying = colorSpace switch
        {
            PdfDeviceColorSpace.Gray => PdfNames.DeviceGray,
            PdfDeviceColorSpace.Rgb => PdfNames.DeviceRGB,
            _ => PdfNames.DeviceCMYK,
        };
        if (_resources.Get<PdfDictionary>(PdfNames.ColorSpace) is { } colorSpaces)
        {
            foreach (var entry in colorSpaces)
            {
                if (PdfReference.ResolveIfReference(entry.Value) is PdfArray { Count: 2 } array && array[0].Equals(PdfNames.Pattern) && array[1].Equals(underlying))
                    return entry.Key.Value;
            }
        }

        return AddResource(PdfNames.ColorSpace, "CS", new PdfArray(PdfNames.Pattern, underlying));
    }

    private void WriteText(string text)
    {
        EnsureFont();
        _font!.WriteString(_buffer, text);
        _buffer.WriteSpace();
    }

    private void WriteTagAndProperties(string tag, PdfDictionary properties)
    {
        WriteName(tag);
        try
        {
            PdfObjectSerializer.Write(_buffer, properties, ReferenceWriter.Identity);
        }
        catch
        {
            // An object that cannot be written leaves the content unchanged
            _buffer.Clear();
            throw;
        }

        _buffer.WriteSpace();
    }

    private void WriteName(string name) => WriteName(PdfName.Create(name));

    private void WriteName(PdfName name)
    {
        PdfObjectSerializer.WriteName(_buffer, name);
        _buffer.WriteSpace();
    }

    private PdfContentBuilder ColorOperator(PdfColor color, bool stroke)
    {
        var name = color.ColorSpace switch
        {
            PdfDeviceColorSpace.Gray => stroke ? "G" : "g",
            PdfDeviceColorSpace.Rgb => stroke ? "RG" : "rg",
            _ => stroke ? "K" : "k",
        };
        return Operator(name, color.GetComponents());
    }

    private PdfContentBuilder PathOperator(string name, params ReadOnlySpan<double> operands)
    {
        EnsureNotInText();
        return Operator(name, operands);
    }

    private PdfContentBuilder Operator(string name, params ReadOnlySpan<double> operands)
    {
        if (_completed)
        {
            _buffer.Clear();
            EnsureNotCompleted();
        }

        // Check first: the operands written before one that is not finite would be read as the ones of the next operator
        foreach (var operand in operands)
        {
            if (!double.IsFinite(operand))
            {
                _buffer.Clear();
                ThrowIfNotFinite(operand, nameof(operands));
            }
        }

        foreach (var operand in operands)
        {
            _buffer.WriteNumber(operand);
            _buffer.WriteSpace();
        }

        _buffer.WriteAscii(name);
        _buffer.WriteNewLine();
        _stream.AppendData(_buffer.WrittenSpan);
        _buffer.Clear();
        return this;
    }

    /// <summary>Checks a number before anything is written or changed: PDF has no infinity and no NaN (7.3.3).</summary>
    internal static void ThrowIfNotFinite(double value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if (!double.IsFinite(value))
            throw new ArgumentOutOfRangeException(paramName, value, "A PDF number must be finite");
    }

    private static void ThrowIfNotFinite(ReadOnlySpan<double> values, string paramName)
    {
        foreach (var value in values)
        {
            ThrowIfNotFinite(value, paramName);
        }
    }

    private void EnsureNotCompleted()
    {
        if (_completed)
            throw new InvalidOperationException("The content is completed: the builder cannot write anymore");
    }

    private void EnsureInText()
    {
        if (!_inText)
            throw new InvalidOperationException("The operator is only allowed in a text object: call BeginText first");
    }

    private void EnsureNotInText()
    {
        if (_inText)
            throw new InvalidOperationException("The operator is not allowed in a text object: call EndText first");
    }

    private void EnsureFont()
    {
        EnsureInText();
        if (_font is null)
            throw new InvalidOperationException("No font is set: call SetFont first");
    }

    /// <summary>The names of the objects of a category of the resources, as of a version of its dictionary.</summary>
    private sealed class ResourceIndex
    {
        public ResourceIndex(PdfDictionary dictionary)
        {
            Dictionary = dictionary;
            Version = dictionary.Version;
            foreach (var entry in dictionary)
            {
                Names.TryAdd(entry.Value, entry.Key);
            }
        }

        public PdfDictionary Dictionary { get; }

        public int Version { get; set; }

        public Dictionary<PdfObject, PdfName> Names { get; } = [];

        public Dictionary<string, int> NextNumbers { get; } = new(StringComparer.Ordinal);
    }
}
