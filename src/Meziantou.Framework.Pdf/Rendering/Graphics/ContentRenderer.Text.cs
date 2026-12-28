using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering.Fonts;

namespace Meziantou.Framework.Pdf.Rendering.Graphics;

internal sealed partial class ContentRenderer
{
    private PdfMatrix _textMatrix = PdfMatrix.Identity;
    private PdfMatrix _lineMatrix = PdfMatrix.Identity;
    private List<VectorPath>? _textClip;

    private RenderFont? GetFont(PdfDictionary? resources, PdfName name) => resources?.Get<PdfDictionary>(PdfNames.Font)?.Get<PdfDictionary>(name) is { } font ? GetFont(font) : null;

    private RenderFont? GetFont(PdfDictionary font) => _cache.GetOrCreate(font, () => RenderFontFactory.Create(font, _cache));

    private void BeginText()
    {
        _textMatrix = PdfMatrix.Identity;
        _lineMatrix = PdfMatrix.Identity;
    }

    /// <summary>Ends a text object: the glyphs of the clipping modes become the clipping path (9.3.6).</summary>
    private void EndText()
    {
        var clip = _textClip;
        _textClip = null;
        if (clip is null)
            return;

        // The glyphs of the text object, one path
        var builder = new VectorPathBuilder();
        foreach (var path in clip)
        {
            foreach (var segment in path.EnumerateSegments())
            {
                switch (segment.Kind)
                {
                    case PathSegmentKind.MoveTo:
                        builder.MoveTo(segment.Point);
                        break;
                    case PathSegmentKind.LineTo:
                        builder.LineTo(segment.Point);
                        break;
                    case PathSegmentKind.QuadraticBezierTo:
                        builder.QuadraticBezierTo(segment.Control1, segment.Point);
                        break;
                    case PathSegmentKind.CubicBezierTo:
                        builder.CubicBezierTo(segment.Control1, segment.Control2, segment.Point);
                        break;
                    case PathSegmentKind.Close:
                        builder.Close();
                        break;
                }
            }
        }

        AddClip(builder.Build(), FillRule.NonZero);
    }

    private void MoveText(double x, double y)
    {
        _lineMatrix = PdfMatrix.CreateTranslation(x, y) * _lineMatrix;
        _textMatrix = _lineMatrix;
    }

    private void ShowTextArray(DrawingCanvas canvas, PdfArray array, PdfDictionary? resources)
    {
        foreach (var item in array)
        {
            _cache.Charge(1);
            switch (PdfReference.ResolveIfReference(item))
            {
                case PdfString text:
                    ShowText(canvas, text.Span, resources);
                    break;
                case PdfNumber adjustment:
                    {
                        // A number moves the next glyph by thousandths of the font size (9.4.3)
                        var offset = -adjustment.DoubleValue / 1000 * _state.FontSize;
                        _textMatrix = (_state.Font?.IsVertical ?? false)
                            ? PdfMatrix.CreateTranslation(0, offset) * _textMatrix
                            : PdfMatrix.CreateTranslation(offset * _state.HorizontalScaling, 0) * _textMatrix;
                        break;
                    }
            }
        }
    }

    /// <summary>Shows the glyphs of a string (9.4.4): each glyph is painted at the origin of the text space, then the text matrix moves by its width.</summary>
    private void ShowText(DrawingCanvas canvas, ReadOnlySpan<byte> bytes, PdfDictionary? resources)
    {
        // A clipping mode clips to the glyphs shown, even when they have no outline, as most viewers do
        if (_state.TextRenderingMode >= 4 && !bytes.IsEmpty)
        {
            _textClip ??= [];
        }

        var font = _state.Font;
        if (font is null)
            return;

        var mode = _state.TextRenderingMode;
        var paints = _optionalContent.IsVisible && mode is not (3 or 7);
        while (bytes.Length > 0)
        {
            _cache.Charge(1);
            var (code, length) = font.Decoder.ReadCode(bytes);
            bytes = bytes[Math.Max(1, length)..];
            var width = font.GetWidth(code);
            var isSpace = length == 1 && code == 32;

            // The text rendering matrix: text space to device space; a vertical font places the glyph by its position vector
            var rendering = new PdfMatrix(_state.FontSize * _state.HorizontalScaling, 0, 0, _state.FontSize, 0, _state.TextRise) * _textMatrix;
            var (verticalDisplacement, vx, vy) = font.IsVertical ? font.Decoder.GetVerticalMetrics(code) : default;
            if (font.IsVertical)
            {
                rendering = PdfMatrix.CreateTranslation(-vx, -vy) * rendering;
            }

            if (font.Type3 is { } type3)
            {
                if (paints)
                {
                    RenderType3Glyph(canvas, type3, code, rendering, resources, clipCollector: null);
                }

                // The clipping modes: the shapes the glyph procedure paints are the glyph (9.3.6 leaves Type 3 glyphs to the processor)
                if (mode >= 4)
                {
                    RenderType3Glyph(canvas, type3, code, rendering, resources, _textClip ??= []);
                }
            }
            else if (font.GetGlyphPath(code) is { } glyph && (paints || mode >= 4))
            {
                DrawGlyph(canvas, glyph, rendering, mode);
            }

            // The displacement: the width, the character spacing, the word spacing for the single-byte code 32 (9.4.4)
            var spacing = _state.CharacterSpacing + (isSpace ? _state.WordSpacing : 0);
            _textMatrix = font.IsVertical
                ? PdfMatrix.CreateTranslation(0, (verticalDisplacement * _state.FontSize) + spacing) * _textMatrix
                : PdfMatrix.CreateTranslation(((width * _state.FontSize) + spacing) * _state.HorizontalScaling, 0) * _textMatrix;
        }
    }

    /// <summary>Paints a glyph with the text rendering mode: fill, stroke, both, and the clipping modes that add it to the clipping path (9.3.6).</summary>
    private void DrawGlyph(DrawingCanvas canvas, VectorPath glyph, PdfMatrix rendering, int mode)
    {
        if (_optionalContent.IsVisible)
        {
            if (mode is 1 or 2 or 5 or 6)
            {
                _cache.Charge(GlyphStrokeOperations);
            }

            // The outline to stroke, in user space
            var userPath = mode is 1 or 2 or 5 or 6 && TryGetDeviceTransform(rendering, out var toUserTransform) ? TransformPath(glyph, toUserTransform) : null;
            if (mode is not (0 or 2 or 4 or 6))
            {
                if (userPath is not null)
                {
                    StrokeUserPath(canvas, userPath);
                }
            }
            else if (userPath is null)
            {
                FillGlyph(canvas, glyph, rendering);
            }
            else
            {
                FillAndStrokeGlyph(canvas, glyph, rendering, userPath);
            }
        }

        if (mode >= 4 && TryGetDeviceTransform(rendering * _state.Ctm, out var clipTransform) && TransformPath(glyph, clipTransform) is { } clipPath)
        {
            (_textClip ??= []).Add(clipPath);
        }
    }

    // Apart from DrawGlyph, whose other modes then allocate no closure
    private void FillAndStrokeGlyph(DrawingCanvas canvas, VectorPath glyph, PdfMatrix rendering, VectorPath userPath) => PaintFillAndStroke(canvas, userPath, target =>
    {
        FillGlyph(target, glyph, rendering);
        StrokeUserPath(target, userPath);
    });

    private void FillGlyph(DrawingCanvas canvas, VectorPath glyph, PdfMatrix rendering)
    {
        if (!TryGetDeviceTransform(rendering * _state.Ctm, out var toDevice))
            return;

        // PdfGlyphRendering.Cached: the glyph is copied from a mask, its origin moved to the nearest quarter of a pixel
        if (_cache.GlyphMasks is { } masks && TryGetMaskBounds(glyph, toDevice, out var maskBounds))
        {
            Paint(canvas, stroke: false, (Outline: glyph, Transform: toDevice, Cache: masks), static (target, brush, fill) => target.FillGlyphOutline(brush, fill.Outline, fill.Transform, fill.Cache), maskBounds, margin: 1);
        }
        else if (TransformPath(glyph, toDevice) is { } devicePath)
        {
            Paint(canvas, stroke: false, devicePath, static (target, brush, path) => target.Fill(brush, path, FillRule.NonZero), devicePath.Bounds);
        }
    }

    /// <summary>
    /// Gets the box of a glyph on the device from the corners of its box, which contains its points once transformed.
    /// </summary>
    /// <returns>
    /// <see langword="false"/> when a corner is beyond the coordinates a path can have: the glyph is then transformed as a
    /// path, which checks its points.
    /// </returns>
    private static bool TryGetMaskBounds(VectorPath glyph, AffineTransform transform, out RectangleD bounds)
    {
        var box = glyph.Bounds;
        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;
        for (var corner = 0; corner < 4; corner++)
        {
            var x = (corner & 1) == 0 ? box.Left : box.Right;
            var y = (corner & 2) == 0 ? box.Top : box.Bottom;
            var px = (transform.M11 * x) + (transform.M21 * y) + transform.OffsetX;
            var py = (transform.M12 * x) + (transform.M22 * y) + transform.OffsetY;
            minX = Math.Min(minX, px);
            minY = Math.Min(minY, py);
            maxX = Math.Max(maxX, px);
            maxY = Math.Max(maxY, py);
        }

        bounds = default;
        if (!(Math.Abs(minX) <= MaxCoordinate && Math.Abs(maxX) <= MaxCoordinate && Math.Abs(minY) <= MaxCoordinate && Math.Abs(maxY) <= MaxCoordinate))
            return false;

        bounds = RectangleD.FromLTRB(minX, minY, maxX, maxY);
        return true;
    }

    /// <summary>
    /// Runs the glyph procedure of a Type 3 font (9.6.4) with the font matrix and the text rendering matrix as
    /// transformation; with a collector, the paths it paints are added to it instead of being painted.
    /// </summary>
    private void RenderType3Glyph(DrawingCanvas canvas, Type3Glyphs glyphs, uint code, PdfMatrix rendering, PdfDictionary? resources, List<VectorPath>? clipCollector)
    {
        if (glyphs.GetProcedure(code) is not { } procedure || _depth >= MaxDepth)
            return;

        var state = _state.Clone();
        state.Ctm = glyphs.FontMatrix * rendering * _state.Ctm;
        state.Font = null;

        // A text painted with a pattern keeps it, and the text of a stencil has the color of the stencil
        var keepsColor = ForcedColor is not null || _state.FillColorSpace is Colors.RenderColorSpace.PatternSpace;

        // A color that leaves the plate rendered unchanged gives a glyph that takes it nothing to paint
        var paintsPlate = TryGetColor(_state.FillColorSpace, _state.FillColor, stroke: false, out var fill);
        var renderer = new ContentRenderer(_cache, _document, state, _depth + 1, _optionalContent)
        {
            SuppressHalftones = SuppressHalftones,
            ForcedColor = ForcedColor,
            Plate = Plate,
            BaseMatrix = BaseMatrix,
            DeviceSize = DeviceSize,
            StencilColor = keepsColor ? null : fill,
            IsStencilUnpainted = !keepsColor && !paintsPlate,
            PaintsNothing = PaintsNothing,

            // A glyph of a text-showing operator of a knockout group is drawn in the element of the operator
            IsKnockoutContext = IsKnockoutContext,
            Element = _element,
            ClipCollector = clipCollector,
        };
        renderer._activeForms.UnionWith(_activeForms);
        renderer.Run(canvas, procedure, glyphs.Resources ?? resources, isRepeated: true);
    }
}
