using Meziantou.Framework.Pdf;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

internal sealed partial class DisplayListPdfWriter
{
    /// <summary>The step of a tiling pattern in an axis that is not repeated: the tile is painted once.</summary>
    private const double SingleTileStep = 1_000_000;

    /// <summary>The most repetitions of a repeated gradient over a shape: a shape covering more is rasterized.</summary>
    private const int MaxGradientRepetitions = 256;

    /// <summary>Whether PDF can paint a shader (the others are rasterized).</summary>
    private static bool CanPaint(DisplayShader shader) => shader switch
    {
        LinearGradientShader linear => linear.Stops.Length > 0 && (linear.Start.X != linear.End.X || linear.Start.Y != linear.End.Y),
        RadialGradientShader radial => radial.Stops.Length > 0 && radial.Spread is SpreadMode.Pad && radial.EndRadius >= 0 && radial.StartRadius >= 0,
        ImageShader image => image.SourceRect is null && image.SpreadX is SpreadMode.Repeat or SpreadMode.Decal && image.SpreadY is SpreadMode.Repeat or SpreadMode.Decal && image.Image.Width > 0 && image.Image.Height > 0,
        TiledShader tiled => tiled.SpreadX is not SpreadMode.Reflect && tiled.SpreadY is not SpreadMode.Reflect && tiled.TileSize.Width > 0 && tiled.TileSize.Height > 0 && (tiled.Content is DisplayListShader || CanPaint(tiled.Content)),
        DisplayListShader list => list.Size.Width > 0 && list.Size.Height > 0,
        _ => false,
    };

    /// <summary>
    /// Sets the color or the pattern of a paint for the fill, the stroke or both, and its opacity and blend mode. Returns
    /// false when nothing is painted; <paramref name="restore"/> is true when the graphics state was saved (the caller
    /// restores it after painting).
    /// </summary>
    /// <param name="paint">The paint.</param>
    /// <param name="fill">Whether the fill color is set.</param>
    /// <param name="stroke">Whether the stroke color is set.</param>
    /// <param name="bounds">The bounds of the shape in the coordinates of the items (the area of the soft mask of a gradient with transparent stops), or null for the clip.</param>
    /// <param name="restore">Whether the graphics state was saved.</param>
    private bool BeginPaint(DisplayPaint paint, bool fill, bool stroke, PhysicalRect? bounds, out bool restore)
    {
        restore = false;
        var alpha = float.IsNaN(paint.Color.A) ? 0d : Math.Clamp(paint.Color.A, 0, 1);
        if (alpha <= 0)
            return false;

        PdfPattern? pattern = null;
        PdfSoftMask? softMask = null;
        if (paint.Shader is { } shader)
        {
            var area = bounds ?? GetLocalClip();
            if (area is not { } shapeBounds)
                return false;

            switch (shader)
            {
                case GradientShader gradient:
                {
                    if (CreateGradient(gradient, shapeBounds, _state) is not { } created)
                        return false;

                    pattern = created.Pattern;
                    alpha *= created.Alpha;
                    if (created.AlphaPattern is { } alphaPattern)
                    {
                        if (CreateSoftMask(alphaPattern, shapeBounds) is not { } mask)
                            return false;

                        softMask = mask;
                    }

                    break;
                }

                default:
                    pattern = CreateTilingPattern(shader, _state);
                    if (pattern is null)
                        return false;

                    break;
            }
        }

        var blend = ToPdf(paint.BlendMode);
        if (alpha < 1 || blend != PdfBlendMode.Normal || softMask is not null)
        {
            SaveState();
            restore = true;
            if (softMask is null || PdfGeometry.Invert(_state.ToPageSpace) is not { } toItems)
            {
                _builder.SetGraphicsState(_owner.GetGraphicsState(alpha, blend));
            }
            else
            {
                // The coordinates of a soft mask are those of the graphics state that sets it (11.6.5.2): those of the page
                _builder.Transform(PdfGeometry.ToPdf(toItems));
                _builder.SetGraphicsState(new PdfExtGState { FillAlpha = alpha, StrokeAlpha = alpha, BlendMode = blend, SoftMask = softMask });
                _builder.Transform(PdfGeometry.ToPdf(_state.ToPageSpace));
            }
        }

        if (pattern is not null)
        {
            if (fill)
            {
                _builder.SetFillPattern(pattern);
                _state = _state with { Paint = _state.Paint with { FillColor = null } };
            }

            if (stroke)
            {
                _builder.SetStrokePattern(pattern);
                _state = _state with { Paint = _state.Paint with { StrokeColor = null } };
            }
        }
        else
        {
            var color = ToPdf(paint.Color);
            if (fill && _state.Paint.FillColor != color)
            {
                _builder.SetFillColor(color);
                _state = _state with { Paint = _state.Paint with { FillColor = color } };
            }

            if (stroke && _state.Paint.StrokeColor != color)
            {
                _builder.SetStrokeColor(color);
                _state = _state with { Paint = _state.Paint with { StrokeColor = color } };
            }
        }

        return true;
    }

    internal static PdfColor ToPdf(DisplayColor color) => PdfColor.FromRgb(Clamp(color.R), Clamp(color.G), Clamp(color.B));

    private static double Clamp(float value) => float.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);

    /// <summary>
    /// Creates the shading pattern of a gradient, in the default space of the content stream: the colors of its stops, the
    /// opacity when every stop has the same alpha, else the pattern of the alphas of the stops (a soft mask).
    /// </summary>
    private GradientPatterns? CreateGradient(GradientShader gradient, PhysicalRect shapeBounds, WriterState state)
    {
        if (gradient.Stops.Length == 0)
            return null;

        var functions = _owner.GradientFunctions.Get(gradient);
        var local = gradient.LocalTransform is { Matrix3d: null } transform ? transform : DisplayMatrix.Identity;
        if (gradient is LinearGradientShader linear && linear.Spread is SpreadMode.Repeat or SpreadMode.Reflect)
        {
            // The stops are repeated over the shape, then padded
            if (PdfGeometry.Invert(local) is not { } inverse || GetRepetitions(linear, PdfGeometry.Transform(inverse, shapeBounds)) is not { } repetitions)
                return null;

            var (first, count) = repetitions;
            var alternates = linear.Spread == SpreadMode.Reflect;
            functions = functions.Repeat(count, startsReflected: alternates && ((long)first & 1) != 0, alternates);
            var dx = linear.End.X - linear.Start.X;
            var dy = linear.End.Y - linear.Start.Y;
            var last = first + count;
            gradient = linear with
            {
                Start = new PhysicalOffset(linear.Start.X + (first * dx), linear.Start.Y + (first * dy)),
                End = new PhysicalOffset(linear.Start.X + (last * dx), linear.Start.Y + (last * dy)),
                Spread = SpreadMode.Pad,
            };
        }

        var pattern = new PdfShadingPattern(CreateShading(gradient, PdfDeviceColorSpace.Rgb, functions.Colors), PdfGeometry.ToPdf(state.ToStream.PreConcat(local)));
        if (functions.Alphas is null)
            return new GradientPatterns(pattern, functions.Alpha, AlphaPattern: null);

        // The alphas of the stops are the gray levels of the same gradient, in the soft mask (in the coordinates of the page)
        var alphaPattern = new PdfShadingPattern(CreateShading(gradient, PdfDeviceColorSpace.Gray, functions.Alphas), PdfGeometry.ToPdf(state.ToPageSpace.PreConcat(local)));
        return new GradientPatterns(pattern, functions.Alpha, alphaPattern);
    }

    private static PdfShading CreateShading(GradientShader gradient, PdfDeviceColorSpace colorSpace, PdfFunction function)
    {
        var extend = gradient.Spread == SpreadMode.Pad;
        return gradient switch
        {
            LinearGradientShader linear => PdfShading.Axial(colorSpace, linear.Start.X, linear.Start.Y, linear.End.X, linear.End.Y, function, extend, extend),
            RadialGradientShader radial => PdfShading.Radial(colorSpace, radial.StartCenter.X, radial.StartCenter.Y, radial.StartRadius, radial.EndCenter.X, radial.EndCenter.Y, radial.EndRadius, function, extend, extend),
            _ => throw new ArgumentOutOfRangeException(nameof(gradient)),
        };
    }

    /// <summary>
    /// Returns the periods of a repeating linear gradient that cover the bounds of a shape (in the coordinates of the gradient),
    /// from the first one the shape touches to the last, or null when there are too many of them.
    /// </summary>
    private static (double First, int Count)? GetRepetitions(LinearGradientShader linear, PhysicalRect bounds)
    {
        var dx = linear.End.X - linear.Start.X;
        var dy = linear.End.Y - linear.Start.Y;
        var length = (dx * dx) + (dy * dy);
        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        foreach (var (x, y) in new[] { (bounds.Left, bounds.Top), (bounds.Right, bounds.Top), (bounds.Right, bounds.Bottom), (bounds.Left, bounds.Bottom) })
        {
            var t = (((x - linear.Start.X) * dx) + ((y - linear.Start.Y) * dy)) / length;
            min = Math.Min(min, t);
            max = Math.Max(max, t);
        }

        if (!double.IsFinite(min) || !double.IsFinite(max))
            return null;

        var first = Math.Floor(min);
        var last = Math.Max(first + 1, Math.Ceiling(max));
        var count = last - first;
        return count > MaxGradientRepetitions ? null : (first, (int)count);
    }

    /// <summary>
    /// Creates the soft mask of a gradient whose stops have different alphas: the luminosity of a group that paints the
    /// alphas over the bounds of the shape. Its coordinates are those of the page, not those of the items: the PDF viewers of
    /// macOS clip the group to the numbers of the page box, and show an opaque gradient outside of it.
    /// </summary>
    private PdfSoftMask? CreateSoftMask(PdfShadingPattern alphaPattern, PhysicalRect bounds)
    {
        if (PdfGeometry.TryTransform(_state.ToPageSpace, bounds) is not { } pageBounds)
            return null;

        var area = PdfGeometry.Inflate(pageBounds, 1);
        var form = _owner.Pdf.CreateForm(ToPdfRectangle(area), matrix: null, new PdfTransparencyGroup { ColorSpace = PdfDeviceColorSpace.Gray });
        form.CreateContentBuilder().SetFillPattern(alphaPattern).Rectangle(area.X, area.Y, area.Width, area.Height).Fill();
        return PdfSoftMask.FromLuminosity(form);
    }

    /// <summary>
    /// Creates the tiling pattern of an image, a tile or a display list shader (an SVG image, an SVG pattern): the tile is
    /// drawn with vector graphics, and repeated in the axes that repeat.
    /// </summary>
    private PdfTilingPattern? CreateTilingPattern(DisplayShader shader, WriterState state)
    {
        var local = shader.LocalTransform is { Matrix3d: null } transform ? transform : DisplayMatrix.Identity;
        var matrix = PdfGeometry.ToPdf(state.ToStream.PreConcat(local));
        var toPage = state.ToPage.PreConcat(local);
        switch (shader)
        {
            case ImageShader imageShader:
            {
                if (_owner.GetImage(imageShader.Image) is not { } image)
                    return null;

                var width = imageShader.Image.Width;
                var height = imageShader.Image.Height;
                var pattern = _owner.Pdf.CreateTilingPattern(new PdfRectangle(0, 0, width, height), GetStep(imageShader.SpreadX, width), GetStep(imageShader.SpreadY, height), isColored: true, matrix);
                pattern.CreateContentBuilder().DrawImage(image, 0, height, width, -height);
                return pattern;
            }

            case TiledShader tiled:
            {
                var tile = new PhysicalRect(0, 0, tiled.TileSize.Width, tiled.TileSize.Height);
                var spacingX = double.IsFinite(tiled.Spacing.Width) ? Math.Max(0, tiled.Spacing.Width) : 0;
                var spacingY = double.IsFinite(tiled.Spacing.Height) ? Math.Max(0, tiled.Spacing.Height) : 0;
                var pattern = _owner.Pdf.CreateTilingPattern(ToPdfRectangle(tile), GetStep(tiled.SpreadX, tile.Width + spacingX), GetStep(tiled.SpreadY, tile.Height + spacingY), isColored: true, matrix);
                var writer = new DisplayListPdfWriter(_owner, pattern.CreateContentBuilder(), new WriterState(DisplayMatrix.Identity, toPage, state.PageMatrix, PdfGeometry.Transform(toPage, tile)), taggedPage: null);
                if (tiled.Content is DisplayListShader { LocalTransform: null } list && list.Size == tiled.TileSize)
                {
                    writer.Write(list.Content);
                }
                else
                {
                    writer.WriteItem(new DrawRectItem(tile, new DisplayPaint(DisplayColor.Black) { Shader = tiled.Content }));
                }

                return pattern;
            }

            case DisplayListShader list:
            {
                var tile = new PhysicalRect(0, 0, list.Size.Width, list.Size.Height);
                var pattern = _owner.Pdf.CreateTilingPattern(ToPdfRectangle(tile), SingleTileStep, SingleTileStep, isColored: true, matrix);
                var writer = new DisplayListPdfWriter(_owner, pattern.CreateContentBuilder(), new WriterState(DisplayMatrix.Identity, toPage, state.PageMatrix, PdfGeometry.Transform(toPage, tile)), taggedPage: null);

                // The display list is transparent outside of its rectangle
                writer.WriteClipped(list.Content, tile);
                return pattern;
            }

            default:
                return null;
        }

        static double GetStep(SpreadMode spread, double size) => spread == SpreadMode.Repeat && size > 0 ? size : SingleTileStep;
    }

    /// <summary>Writes a display list clipped to a rectangle.</summary>
    private void WriteClipped(DisplayList displayList, PhysicalRect clip)
    {
        _builder.Rectangle(clip.X, clip.Y, clip.Width, clip.Height).Clip().EndPath();
        Write(displayList);
    }

    /// <summary>The patterns of a gradient: its colors, its opacity, and the pattern of its alphas when they are not uniform.</summary>
    private sealed record GradientPatterns(PdfShadingPattern Pattern, double Alpha, PdfShadingPattern? AlphaPattern);
}
