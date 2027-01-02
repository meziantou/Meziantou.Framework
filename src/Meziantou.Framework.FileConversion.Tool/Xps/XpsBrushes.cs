using System.Xml;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>Converts the brushes of a page: colors, gradients, images and drawings (<c>VisualBrush</c>).</summary>
internal sealed class XpsBrushes(PdfDocument document, XpsResources resources)
{
    // A gradient that repeats more often than this is drawn once: its stripes would be thinner than a pixel
    private const int MaxCycles = 1000;

    // The linear interpolations between two stops of a gradient that is mixed in linear light
    private const int LinearLightSteps = 16;

    // The edges of an image can be rounded: a tile that is visible on less than 1/100 of a pixel does not count
    private const double Tolerance = 0.01;

    private readonly Dictionary<XmlElement, PdfForm?> _visuals = [];
    private readonly Dictionary<(XmlElement Brush, PdfMatrix Matrix), PdfPattern> _patterns = [];

    /// <summary>Gets or sets the method that draws the element of a <c>VisualBrush</c>.</summary>
    public Action<XmlElement, XpsTarget> DrawVisual { get; set; } = static (_, _) => { };

    /// <summary>Creates what paints with a brush, or returns null when the brush paints nothing.</summary>
    /// <param name="brush">The brush.</param>
    /// <param name="markup">The markup of the page.</param>
    /// <param name="target">Where the brush paints.</param>
    /// <param name="bounds">The rectangle the brush paints, in the space of the element.</param>
    public XpsPaint? CreatePaint(XpsProperty brush, XpsMarkup markup, XpsTarget target, XpsRect bounds)
    {
        if (brush.Value is { } value)
            return CreateColor(XpsValues.ParseColor(value), opacity: 1);

        if (brush.Element is not { } element)
            return null;

        var opacity = GetOpacity(element);
        switch (element.LocalName)
        {
            case "SolidColorBrush":
                return CreateColor(XpsElement.GetAttribute(element, "Color") is { } color ? XpsValues.ParseColor(color) : null, opacity);
            case "LinearGradientBrush" or "RadialGradientBrush":
                return CreateGradient(element, markup, opacity, bounds) switch
                {
                    { Color: { } solid } => CreateColor(solid, opacity: 1),
                    { } gradient => new XpsPaint
                    {
                        Pattern = CreateGradientPattern(gradient, target, bounds),
                        Alpha = gradient.Alpha,
                        Mask = gradient.AlphaShading is null ? null : CreateMask(gradient, bounds),
                    },
                    null => null,
                };
            case "ImageBrush" or "VisualBrush":
                return ReadTile(element, markup) is { } tile && CreateTilingPattern(element, tile, target, bounds) is { } pattern ? new XpsPaint { Pattern = pattern, Alpha = opacity } : null;
            default:
                return null;
        }

        static XpsPaint? CreateColor(XpsColor? color, double opacity) => color is { } value && value.Alpha * opacity > 0 ? new XpsPaint { Color = value.ToPdfColor(), Alpha = value.Alpha * opacity } : null;
    }

    /// <summary>
    /// Fills a geometry with the image or the drawing of a brush, when it shows only one tile: the image is then drawn as an image of
    /// the page, rather than as a pattern. Returns false when the brush must be painted in another way.
    /// </summary>
    public bool TryDrawTile(XpsProperty brush, XpsMarkup markup, XpsTarget target, XpsGeometry geometry, XpsRect bounds, double alpha)
    {
        if (brush.Element is not { LocalName: "ImageBrush" or "VisualBrush" } element || ReadTile(element, markup) is not { } tile || !tile.Transform.TryInvert(out var inverse))
            return false;

        if (tile.Repeats && !tile.Viewport.Contains(bounds.Transform(inverse), Tolerance))
            return false;

        var opacity = GetOpacity(element) * alpha;
        if (opacity is 0)
            return true;

        var builder = target.Builder;
        builder.SaveGraphicsState();

        // The clips that do not hide anything are left out: between two images side by side, their antialiased edges would show a line
        var tileBounds = tile.Viewport.Transform(tile.Transform);
        if (!geometry.IsRectangle() || geometry.GetBounds()?.Contains(tileBounds, Tolerance) is not true)
        {
            if (!geometry.AppendFill(builder))
            {
                builder.RestoreGraphicsState();
                return true;
            }

            builder.Clip(geometry.FillRule).EndPath();
        }

        if (opacity < 1)
        {
            builder.SetGraphicsState(resources.GetAlphaState(opacity, opacity));
        }

        builder.Transform(tile.Transform);
        if (!tile.Viewbox.Contains(tile.Content, Tolerance))
        {
            builder.Rectangle(tile.Viewport.ToPdfRectangle()).Clip().EndPath();
        }

        builder.Transform(tile.ViewboxToViewport);
        tile.Draw(builder);
        builder.RestoreGraphicsState();
        return true;
    }

    /// <summary>Creates the soft mask of an opacity mask: only the opacity of the brush is used.</summary>
    /// <param name="brush">The brush.</param>
    /// <param name="markup">The markup of the page.</param>
    /// <param name="bounds">The rectangle of what is masked, in the space of the element.</param>
    /// <param name="opacity">The opacity of the whole mask.</param>
    /// <returns>The mask, or null when the opacity is the same everywhere.</returns>
    public PdfSoftMask? CreateOpacityMask(XpsProperty brush, XpsMarkup markup, XpsRect bounds, out double opacity)
    {
        opacity = 1;
        if (brush.Element is { LocalName: "LinearGradientBrush" or "RadialGradientBrush" } element)
        {
            switch (CreateGradient(element, markup, GetOpacity(element), bounds))
            {
                case { Color: { } solid }:
                    opacity = solid.Alpha;
                    return null;
                case { } gradient:
                    opacity = gradient.Alpha;
                    return gradient.AlphaShading is null ? null : CreateMask(gradient, bounds);
                default:
                    opacity = 0;
                    return null;
            }
        }

        var form = document.CreateForm(bounds.ToPdfRectangle(), matrix: null, new PdfTransparencyGroup { ColorSpace = PdfDeviceColorSpace.Rgb, Isolated = true });
        var target = new XpsTarget(form.CreateContentBuilder(), PdfMatrix.Identity, bounds, PageMatrix: null);
        if (CreatePaint(brush, markup, target, bounds) is not { } paint)
        {
            opacity = 0;
            return null;
        }

        opacity = paint.Alpha;
        if (paint.Pattern is null)
            return null;

        paint.SetFill(target.Builder);
        target.Builder.Rectangle(bounds.ToPdfRectangle()).Fill();
        return PdfSoftMask.FromAlpha(form);
    }

    private static double GetOpacity(XmlElement brush) => Math.Clamp(XpsElement.GetNumber(brush, "Opacity") ?? 1, 0, 1);

    private PdfSoftMask CreateMask(Gradient gradient, XpsRect bounds)
    {
        var form = document.CreateForm(bounds.ToPdfRectangle(), matrix: null, new PdfTransparencyGroup { ColorSpace = PdfDeviceColorSpace.Gray, Isolated = true });
        PaintGradient(form.CreateContentBuilder(), gradient, gradient.AlphaShading!, gradient.Background is { } color ? PdfColor.FromGray(color.Alpha) : null, bounds);
        return PdfSoftMask.FromLuminosity(form);
    }

    private PdfPattern CreateGradientPattern(Gradient gradient, XpsTarget target, XpsRect bounds)
    {
        if (gradient.Background is not { } background || bounds.Width <= 0 || bounds.Height <= 0)
            return new PdfShadingPattern(gradient.Shading!, gradient.Matrix * target.Matrix);

        var pattern = document.CreateTilingPattern(bounds.ToPdfRectangle(), bounds.Width * 2, bounds.Height * 2, isColored: true, target.Matrix);
        PaintGradient(pattern.CreateContentBuilder(), gradient, gradient.Shading!, background.ToPdfColor(), bounds);
        return pattern;
    }

    private static void PaintGradient(PdfContentBuilder builder, Gradient gradient, PdfShading shading, PdfColor? background, XpsRect bounds)
    {
        if (background is { } color)
        {
            builder.SetFillColor(color).Rectangle(bounds.ToPdfRectangle()).Fill();
        }

        builder.SaveGraphicsState().Transform(gradient.Matrix).PaintShading(shading).RestoreGraphicsState();
    }

    private PdfPattern? CreateTilingPattern(XmlElement brush, XpsTile tile, XpsTarget target, XpsRect bounds)
    {
        var matrix = tile.Transform * target.Matrix;
        if (!XpsTarget.IsUsable(matrix) || !tile.Transform.TryInvert(out var inverse))
            return null;

        // The pattern of a tile that repeats is the same wherever it paints
        if (tile.Repeats && _patterns.TryGetValue((brush, matrix), out var existing))
            return existing;

        var viewport = tile.Viewport;
        var cell = viewport;
        double stepX;
        double stepY;
        if (tile.Repeats)
        {
            cell = XpsRect.FromSize(viewport.Left, viewport.Top, viewport.Width * (tile.FlipsX ? 2 : 1), viewport.Height * (tile.FlipsY ? 2 : 1));
            (stepX, stepY) = (cell.Width, cell.Height);
        }
        else
        {
            // The next tile is out of what is painted
            var area = bounds.Transform(inverse).Union(viewport);
            (stepX, stepY) = (area.Width * 2, area.Height * 2);
        }

        var pattern = document.CreateTilingPattern(cell.ToPdfRectangle(), stepX, stepY, isColored: true, matrix);
        var builder = pattern.CreateContentBuilder();
        for (var row = 0; row < (tile is { Repeats: true, FlipsY: true } ? 2 : 1); row++)
        {
            for (var column = 0; column < (tile is { Repeats: true, FlipsX: true } ? 2 : 1); column++)
            {
                builder.SaveGraphicsState();
                if (row > 0 || column > 0)
                {
                    // The mirror is the edge between the two tiles
                    builder.Transform(new PdfMatrix(column > 0 ? -1 : 1, 0, 0, row > 0 ? -1 : 1, column > 0 ? 2 * viewport.Right : 0, row > 0 ? 2 * viewport.Bottom : 0));
                }

                // The antialiased edges of a clip would show lines between the tiles
                if (!tile.Viewbox.Contains(tile.Content, Tolerance))
                {
                    builder.Rectangle(viewport.ToPdfRectangle()).Clip().EndPath();
                }

                builder.Transform(tile.ViewboxToViewport);
                tile.Draw(builder);
                builder.RestoreGraphicsState();
            }
        }

        if (tile.Repeats)
        {
            _patterns.Add((brush, matrix), pattern);
        }

        return pattern;
    }

    private XpsTile? ReadTile(XmlElement brush, XpsMarkup markup)
    {
        if (XpsElement.GetAttribute(brush, "Viewport") is not { } viewportValue || XpsValues.ParseRect(viewportValue) is not ({ Width: > 1e-6, Height: > 1e-6 } viewport)
            || XpsElement.GetAttribute(brush, "Viewbox") is not { } viewboxValue || XpsValues.ParseRect(viewboxValue) is not ({ Width: > 1e-6, Height: > 1e-6 } viewbox))
        {
            return null;
        }

        XpsImage? image = null;
        PdfForm? visual = null;
        if (brush.LocalName is "ImageBrush")
        {
            image = XpsElement.GetAttribute(brush, "ImageSource") is { } source ? resources.GetImage(markup.GetPartName(brush), GetImageUri(source)) : null;
            if (image is null)
                return null;
        }
        else
        {
            visual = GetVisual(brush, markup, viewbox);
            if (visual is null)
                return null;
        }

        var (scaleX, scaleY) = (viewport.Width / viewbox.Width, viewport.Height / viewbox.Height);
        var matrix = new PdfMatrix(scaleX, 0, 0, scaleY, viewport.Left - (viewbox.Left * scaleX), viewport.Top - (viewbox.Top * scaleY));
        var transform = markup.GetMatrix(brush, "Transform");
        if (!XpsTarget.IsUsable(matrix) || !XpsTarget.IsUsable(transform))
            return null;

        var tileMode = XpsElement.GetAttribute(brush, "TileMode");
        return new XpsTile(image, visual, viewbox, viewport, matrix, transform)
        {
            Repeats = tileMode is "Tile" or "FlipX" or "FlipY" or "FlipXY",
            FlipsX = tileMode is "FlipX" or "FlipXY",
            FlipsY = tileMode is "FlipY" or "FlipXY",
        };
    }

    /// <summary>Gets the URI of an image, without its color profile: <c>{ColorConvertedBitmap image.tif profile.icc}</c>.</summary>
    private static string GetImageUri(string source)
    {
        const string Prefix = "{ColorConvertedBitmap";
        source = source.Trim();
        return source.StartsWith(Prefix, StringComparison.Ordinal) ? source[Prefix.Length..].TrimEnd('}').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "" : source;
    }

    /// <summary>Gets the drawing of a brush. It is drawn once, whatever the number of elements the brush paints: a drawing can have brushes that have drawings.</summary>
    private PdfForm? GetVisual(XmlElement brush, XpsMarkup markup, XpsRect viewbox)
    {
        if (_visuals.TryGetValue(brush, out var form))
            return form;

        // A brush that paints its own drawing paints nothing
        _visuals.Add(brush, null);
        if (markup.GetProperty(brush, "Visual")?.Element is not { } visual)
            return null;

        form = document.CreateForm(viewbox.ToPdfRectangle(), matrix: null, new PdfTransparencyGroup { ColorSpace = PdfDeviceColorSpace.Rgb, Isolated = true });
        DrawVisual(visual, new XpsTarget(form.CreateContentBuilder(), PdfMatrix.Identity, viewbox, PageMatrix: null));
        _visuals[brush] = form;
        return form;
    }

    /// <summary>Creates the shadings of a gradient, or returns null when it paints nothing.</summary>
    private static Gradient? CreateGradient(XmlElement brush, XpsMarkup markup, double opacity, XpsRect bounds)
    {
        var stops = ReadStops(brush);
        if (stops.Count is 0 || opacity is 0)
            return null;

        var last = stops[^1].Color;
        var solid = new Gradient { Color = last with { Alpha = last.Alpha * opacity } };
        if (stops.Count is 1)
            return solid;

        var transform = markup.GetMatrix(brush, "Transform");
        var isLinear = brush.LocalName is "LinearGradientBrush";
        PdfMatrix matrix;
        (double X, double Y) start;
        (double X, double Y) end;
        if (isLinear)
        {
            if (GetPoint("StartPoint") is not { } startPoint || GetPoint("EndPoint") is not { } endPoint)
                return null;

            (start, end, matrix) = (startPoint, endPoint, transform);
            if (Math.Abs(start.X - end.X) + Math.Abs(start.Y - end.Y) < 1e-9)
                return solid;
        }
        else
        {
            if (GetPoint("Center") is not var (centerX, centerY) || XpsElement.GetNumber(brush, "RadiusX") is not { } radiusX || XpsElement.GetNumber(brush, "RadiusY") is not { } radiusY)
                return null;

            if (radiusX < 1e-9 || radiusY < 1e-9)
                return solid;

            // The ellipse is the unit circle, whose center is the end of the gradient
            matrix = new PdfMatrix(radiusX, 0, 0, radiusY, centerX, centerY) * transform;
            var origin = GetPoint("GradientOrigin") ?? (centerX, centerY);
            start = ((origin.X - centerX) / radiusX, (origin.Y - centerY) / radiusY);
            end = (0, 0);
        }

        if (!XpsTarget.IsUsable(matrix) || !matrix.TryInvert(out var inverse))
            return null;

        // The circles of a radial gradient whose origin is out of the ellipse form a cone, which does not fill the plane and does not repeat
        var isCone = !isLinear && (start.X * start.X) + (start.Y * start.Y) > 0.999;
        var spread = XpsElement.GetAttribute(brush, "SpreadMethod");
        var (first, count) = !isCone && spread is "Repeat" or "Reflect" ? GetCycles(bounds.Transform(inverse), isLinear, start, end) : (0, 1);
        var colors = CreateFunction(stops, color => color.ToPdfColor());
        var hasUniformAlpha = stops.TrueForAll(stop => stop.Color.Alpha == stops[0].Color.Alpha);
        return new Gradient
        {
            Matrix = matrix,
            Background = isCone ? last : null,
            Shading = CreateShading(PdfDeviceColorSpace.Rgb, colors),
            Alpha = hasUniformAlpha ? opacity * stops[0].Color.Alpha : opacity,
            AlphaShading = hasUniformAlpha ? null : CreateShading(PdfDeviceColorSpace.Gray, CreateFunction(stops, color => PdfColor.FromGray(color.Alpha))),
        };

        (double X, double Y)? GetPoint(string name) => XpsElement.GetAttribute(brush, name) is { } value ? XpsValues.ParsePoint(value) : null;

        PdfShading CreateShading(PdfDeviceColorSpace colorSpace, PdfFunction function)
        {
            if (count > 1 || first is not 0)
            {
                var bounds = new double[count - 1];
                var encode = new double[count * 2];
                for (var i = 0; i < count; i++)
                {
                    if (i > 0)
                    {
                        bounds[i - 1] = (double)i / count;
                    }

                    // One cycle of two goes backward
                    var isReversed = spread is "Reflect" && (first + i) % 2 is not 0;
                    (encode[2 * i], encode[(2 * i) + 1]) = isReversed ? (1, 0) : (0, 1);
                }

                function = PdfFunction.Stitching(Enumerable.Repeat(function, count).ToList(), bounds, encode);
            }

            if (isLinear)
            {
                var (deltaX, deltaY) = (end.X - start.X, end.Y - start.Y);
                return PdfShading.Axial(colorSpace, start.X + (first * deltaX), start.Y + (first * deltaY), start.X + ((first + count) * deltaX), start.Y + ((first + count) * deltaY), function, extendStart: true, extendEnd: true);
            }

            if (isCone)
            {
                // A point can be on two circles: the smallest one is visible. PDF shows the last one, so the gradient starts at its end
                return PdfShading.Radial(colorSpace, 0, 0, 1, start.X, start.Y, 0, PdfFunction.Stitching([function], [], [1, 0]), extendStart: true);
            }

            // The circles of the next cycles have the same direction from the origin
            return PdfShading.Radial(colorSpace, start.X, start.Y, 0, start.X * (1 - count), start.Y * (1 - count), count, function, extendStart: true, extendEnd: true);
        }
    }

    /// <summary>Gets the cycles of a gradient that are visible in a rectangle: the first one, and their number.</summary>
    private static (int First, int Count) GetCycles(XpsRect bounds, bool isLinear, (double X, double Y) start, (double X, double Y) end)
    {
        ReadOnlySpan<(double X, double Y)> corners = [(bounds.Left, bounds.Top), (bounds.Right, bounds.Top), (bounds.Left, bounds.Bottom), (bounds.Right, bounds.Bottom)];
        var (minimum, maximum) = (double.PositiveInfinity, double.NegativeInfinity);
        if (isLinear)
        {
            var (deltaX, deltaY) = (end.X - start.X, end.Y - start.Y);
            var squaredLength = (deltaX * deltaX) + (deltaY * deltaY);
            foreach (var (x, y) in corners)
            {
                var position = (((x - start.X) * deltaX) + ((y - start.Y) * deltaY)) / squaredLength;
                minimum = Math.Min(minimum, position);
                maximum = Math.Max(maximum, position);
            }
        }
        else
        {
            var a = 1 - ((start.X * start.X) + (start.Y * start.Y));

            // The circle t has its center at origin * (1 - t), and its radius is t
            minimum = 0;
            foreach (var (x, y) in corners)
            {
                var (qx, qy) = (x - start.X, y - start.Y);
                var b = (qx * start.X) + (qy * start.Y);
                maximum = Math.Max(maximum, (b + Math.Sqrt((b * b) + (a * ((qx * qx) + (qy * qy))))) / a);
            }
        }

        var first = Math.Floor(minimum);
        var count = Math.Max(1, Math.Ceiling(maximum) - first);
        return count <= MaxCycles && Math.Abs(first) <= int.MaxValue / 2 ? ((int)first, (int)count) : (0, 1);
    }

    /// <summary>Reads the stops of a gradient, in order, from 0 to 1. Returns one stop when the gradient has one color.</summary>
    private static List<(double Offset, XpsColor Color)> ReadStops(XmlElement brush)
    {
        var stops = new List<(double Offset, XpsColor Color)>();
        foreach (var container in XpsElement.Children(brush, brush.LocalName + ".GradientStops"))
        {
            foreach (var element in XpsElement.Children(container, "GradientStop"))
            {
                if (XpsElement.GetNumber(element, "Offset") is { } offset && XpsElement.GetAttribute(element, "Color") is { } value && XpsValues.ParseColor(value) is { } color)
                {
                    stops.Add((offset, color));
                }
            }
        }

        if (stops.Count is 0)
            return stops;

        var isLinearLight = XpsElement.GetAttribute(brush, "ColorInterpolationMode") is "ScRgbLinearInterpolation";

        // (A stable sort: two stops at the same offset are a hard edge)
        stops = [.. stops.OrderBy(stop => stop.Offset)];
        if (stops.TrueForAll(stop => stop.Color == stops[0].Color))
            return [stops[0]];

        var result = new List<(double Offset, XpsColor Color)> { (0, GetColor(0, isEnd: false)) };
        for (var i = 0; i < stops.Count; i++)
        {
            if (isLinearLight && i > 0 && stops[i].Offset > stops[i - 1].Offset)
            {
                for (var step = 1; step < LinearLightSteps; step++)
                {
                    var position = (double)step / LinearLightSteps;
                    Add(double.Lerp(stops[i - 1].Offset, stops[i].Offset, position), XpsColor.Interpolate(stops[i - 1].Color, stops[i].Color, position, linearLight: true));
                }
            }

            Add(stops[i].Offset, stops[i].Color);
        }

        result.Add((1, GetColor(1, isEnd: true)));
        return result;

        void Add(double offset, XpsColor color)
        {
            if (offset is > 0 and < 1)
            {
                result.Add((offset, color));
            }
        }

        // The color at an end of the gradient, whose stops can be before 0 or after 1
        XpsColor GetColor(double offset, bool isEnd)
        {
            var next = stops.FindIndex(stop => isEnd ? stop.Offset >= offset : stop.Offset > offset);
            if (next < 0)
                return stops[^1].Color;

            if (next is 0)
                return stops[0].Color;

            var (previous, following) = (stops[next - 1], stops[next]);
            return XpsColor.Interpolate(previous.Color, following.Color, (offset - previous.Offset) / (following.Offset - previous.Offset), isLinearLight);
        }
    }

    private static PdfFunction CreateFunction(List<(double Offset, XpsColor Color)> stops, Func<XpsColor, PdfColor> getColor)
        => PdfFunction.Gradient([.. stops.Select(stop => (stop.Offset, getColor(stop.Color)))]);

    /// <summary>A gradient: one color when <see cref="Color"/> is set, or a shading.</summary>
    private sealed class Gradient
    {
        public XpsColor? Color { get; init; }

        public PdfShading? Shading { get; init; }

        /// <summary>Gets the shading of the opacity, in gray, or null when it is the same everywhere.</summary>
        public PdfShading? AlphaShading { get; init; }

        public double Alpha { get; init; } = 1;

        /// <summary>Gets the color around the shadings, when they do not fill the plane.</summary>
        public XpsColor? Background { get; init; }

        /// <summary>Gets the matrix from the space of the shading to the one of the element.</summary>
        public PdfMatrix Matrix { get; init; }
    }
}
