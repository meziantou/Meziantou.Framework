using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.VectorGraphics;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.VectorGraphics.Internal;

/// <summary>Draws the primitives of a <see cref="Scene"/> with the canvas of <c>Meziantou.Framework.Imaging</c>. Hyperlinks are ignored.</summary>
internal static class SceneRenderer
{

    public static void Draw(DrawingCanvas canvas, Scene scene, PointD position, SceneImageOptions options)
    {
        var context = new DrawContext(options, CreateBrushCache()) { Fonts = scene.Fonts ?? options.Fonts, FontFamily = scene.FontFamily };
        var transform = AffineTransform.CreateScale(options.Scale, options.Scale).Then(AffineTransform.CreateTranslation(position.X, position.Y));
        canvas.Transform(transform, (scene, context), static (canvas, state) =>
        {
            if (state.scene.Background is { } background)
            {
                canvas.FillRectangle(ToBrush(background), ToRectangle(0, 0, state.scene.Width, state.scene.Height));
            }

            DrawChildren(canvas, state.scene.Root, state.context);
        });
    }

    private static readonly Brush Transparent = new SolidBrush(new Rgba32(0, 0, 0, 0));

    // The paint of the silhouettes of the content of a clipping path
    private static readonly Brush Opaque = new SolidBrush(new Rgba32(0, 0, 0, 255));

    internal static Brush ToBrush(SceneColor color) => new SolidBrush(new Rgba32(color.R, color.G, color.B, color.A));

    /// <summary>The largest magnitude of a coordinate or of a length of the canvas: the ones beyond it are brought back to it.</summary>
    internal const double MaxCoordinate = 16777216;

    internal static double Coordinate(double value) => Math.Clamp(value, -MaxCoordinate, MaxCoordinate);

    private static PointD ToPoint(double x, double y) => new(Coordinate(x), Coordinate(y));

    // A rectangle within the limits of the canvas, from one whose size is not negative
    private static RectangleD ToRectangle(double x, double y, double width, double height)
    {
        var (right, bottom) = (x + width, y + height);
        if (Math.Abs(x) <= MaxCoordinate && Math.Abs(y) <= MaxCoordinate && Math.Abs(right) <= MaxCoordinate && Math.Abs(bottom) <= MaxCoordinate)
            return new RectangleD(x, y, width, height);

        var (left, top) = (Coordinate(x), Coordinate(y));
        return new RectangleD(left, top, Coordinate(right) - left, Coordinate(bottom) - top);
    }

    /// <summary>
    /// Converts a path, or returns <see langword="null"/> for a path that draws nothing: without segments, or with a
    /// coordinate that is not finite. As in SVG, a move without a segment after it draws nothing, not even its caps; a
    /// path that does not start with a move starts at the origin.
    /// </summary>
    internal static VectorPath? ToVectorPath(PathData data)
    {
        VectorPathBuilder? builder = null;

        // The current point, the start of its contour, and whether that contour is not in the builder yet
        var (x, y) = (0.0, 0.0);
        var (startX, startY) = (0.0, 0.0);
        var isMoved = true;
        foreach (var command in data.Commands)
        {
            if (!double.IsFinite(command.X) || !double.IsFinite(command.Y) || !double.IsFinite(command.X1) || !double.IsFinite(command.Y1) || !double.IsFinite(command.X2) || !double.IsFinite(command.Y2))
                return null;

            if (command.Kind is PathCommandKind.MoveTo)
            {
                (x, y) = (startX, startY) = (Coordinate(command.X), Coordinate(command.Y));
                isMoved = true;
                continue;
            }

            builder ??= new VectorPathBuilder();
            if (isMoved)
            {
                builder.MoveTo(x, y);
                isMoved = false;
            }

            if (command.Kind is PathCommandKind.Close)
            {
                builder.Close();
                (x, y) = (startX, startY);
                continue;
            }

            if (command.Kind is PathCommandKind.ArcTo)
            {
                AddArc(builder, x, y, command);
            }
            else
            {
                AddSegment(builder, command);
            }

            (x, y) = (Coordinate(command.X), Coordinate(command.Y));
        }

        return builder?.Build();
    }

    private static void AddSegment(VectorPathBuilder builder, PathCommand command)
    {
        switch (command.Kind)
        {
            case PathCommandKind.LineTo:
                builder.LineTo(Coordinate(command.X), Coordinate(command.Y));
                break;
            case PathCommandKind.CubicTo:
                builder.CubicBezierTo(Coordinate(command.X1), Coordinate(command.Y1), Coordinate(command.X2), Coordinate(command.Y2), Coordinate(command.X), Coordinate(command.Y));
                break;
            case PathCommandKind.QuadraticTo:
                builder.QuadraticBezierTo(Coordinate(command.X1), Coordinate(command.Y1), Coordinate(command.X), Coordinate(command.Y));
                break;
        }
    }

    // The sign of the radii is ignored (SVG 2, 9.5.1). The canvas rejects an arc whose ellipse can be beyond its limits,
    // which the radii too small for the ends enlarge: the curves of that arc are drawn instead.
    private static void AddArc(VectorPathBuilder builder, double startX, double startY, PathCommand command)
    {
        var (radiusX, radiusY) = (Math.Abs(command.X1), Math.Abs(command.Y1));
        var (x, y) = (Coordinate(command.X), Coordinate(command.Y));
        var (smallest, largest) = (Math.Min(radiusX, radiusY), Math.Max(radiusX, radiusY));
        if (smallest == 0)
        {
            builder.LineTo(x, y);
            return;
        }

        var chord = Math.Abs(x - startX) + Math.Abs(y - startY);
        var reach = 2 * largest * Math.Max(1, chord / smallest);
        var farthest = Math.Max(Math.Max(Math.Abs(x), Math.Abs(y)), Math.Max(Math.Abs(startX), Math.Abs(startY)));
        if (reach + farthest <= MaxCoordinate)
        {
            builder.ArcTo(radiusX, radiusY, command.X2, command.LargeArc, command.Sweep, x, y);
            return;
        }

        foreach (var curve in new PathBuilder().MoveTo(startX, startY).ArcTo(radiusX, radiusY, command.X2, command.LargeArc, command.Sweep, x, y).Build().ToCubicCurves().Commands)
        {
            AddSegment(builder, curve);
        }
    }

    private static Dictionary<ScenePaint, Brush> CreateBrushCache() => new(ReferenceEqualityComparer.Instance);

    private static void DrawChildren(DrawingCanvas canvas, SceneGroup group, DrawContext context)
    {
        foreach (var child in group.Children)
        {
            DrawElement(canvas, child, context);
        }
    }

    // The effects apply in the order of SVG: the filter, the clips, the mask, then the opacity and the blend mode
    private static void DrawElement(DrawingCanvas canvas, SceneElement element, DrawContext context)
    {
        // Each level of nested groups nests a few callbacks of the canvas: a scene nested too deep is an exception that the
        // application can catch, not a stack overflow
        RuntimeHelpers.EnsureSufficientExecutionStack();
        context.CountMaskElement();
        if (element.Opacity <= 0)
            return;

        var blendMode = ToBlendMode(element.BlendMode);
        if (element.Opacity < 1 || blendMode is not BlendMode.Normal)
        {
            canvas.Layer(Math.Min(element.Opacity, 1), (element, context), static (canvas, state) => DrawMasked(canvas, state.element, state.context), CompositeMode.SourceOver, blendMode);
            return;
        }

        DrawMasked(canvas, element, context);
    }

    private static void DrawMasked(DrawingCanvas canvas, SceneElement element, DrawContext context)
    {
        if (element.Mask is { } mask)
        {
            canvas.Mask(
                (element, mask, context),
                static (canvas, state) =>
                {
                    state.context.MaskDepth++;
                    try
                    {
                        DrawElement(canvas, state.mask.Content, state.context);
                    }
                    finally
                    {
                        state.context.MaskDepth--;
                    }
                },
                static (canvas, state) => DrawUnmasked(canvas, state.element, state.context),
                mask.Mode is SceneMaskMode.Alpha ? MaskMode.Alpha : MaskMode.Luminance);
            return;
        }

        DrawUnmasked(canvas, element, context);
    }

    // The clipping path is in the coordinates of the parent, outside of the filter and of the transform
    private static void DrawUnmasked(DrawingCanvas canvas, SceneElement element, DrawContext context)
    {
        if (element.ClippingPath is { } clippingPath)
        {
            DrawClipped(canvas, clippingPath, (element, context), static (canvas, state) => DrawUnclipped(canvas, state.Element, state.Context), context);
            return;
        }

        DrawUnclipped(canvas, element, context);
    }

    // Draws inside a clipping path: an alpha mask of the silhouettes of its content, cut by the clipping paths that cut it.
    // A clipping path that cuts itself leaves nothing visible.
    private static void DrawClipped(DrawingCanvas canvas, SceneClipPath clipPath, (SceneElement Element, DrawContext Context) state, DrawingAction<(SceneElement Element, DrawContext Context)> action, DrawContext context)
    {
        canvas.Mask(
            (clipPath, state, action, context),
            static (canvas, mask) => DrawClipSilhouette(canvas, mask.clipPath, mask.context),
            static (canvas, mask) => mask.action(canvas, mask.state),
            MaskMode.Alpha);
    }

    private static void DrawClipSilhouette(DrawingCanvas canvas, SceneClipPath clipPath, DrawContext context)
    {
        if (!context.EnterClipPath(clipPath))
            return;

        context.MaskDepth++;
        try
        {
            if (clipPath.ClippingPath is { } outer)
            {
                DrawClipped(canvas, outer, (clipPath.Content, context), static (canvas, state) => DrawSilhouette(canvas, state.Element, state.Context), context);
            }
            else
            {
                DrawSilhouette(canvas, clipPath.Content, context);
            }
        }
        finally
        {
            context.MaskDepth--;
            context.ExitClipPath(clipPath);
        }
    }

    // The geometry an element adds to a clipping path, opaque: the interiors of the shapes, the glyphs of the texts. The
    // clipping path of a shape or a text cuts it, in the coordinates of its parent.
    private static void DrawSilhouette(DrawingCanvas canvas, SceneElement element, DrawContext context)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        context.CountMaskElement();
        if (element is SceneRectangle or SceneCircle or ScenePath or SceneText && element.ClippingPath is { } clippingPath)
        {
            DrawClipped(canvas, clippingPath, (element, context), static (canvas, state) => DrawTransformedSilhouette(canvas, state.Element, state.Context), context);
            return;
        }

        DrawTransformedSilhouette(canvas, element, context);
    }

    private static void DrawTransformedSilhouette(DrawingCanvas canvas, SceneElement element, DrawContext context)
    {
        if (element.Transform is { } transform)
        {
            Transform(canvas, transform, context, (element, context), static (canvas, state) => DrawSilhouetteContent(canvas, state.element, state.context));
            return;
        }

        DrawSilhouetteContent(canvas, element, context);
    }

    private static void DrawSilhouetteContent(DrawingCanvas canvas, SceneElement element, DrawContext context)
    {
        switch (element)
        {
            case SceneGroup group:
                foreach (var child in group.Children)
                {
                    DrawSilhouette(canvas, child, context);
                }

                break;

            case SceneUse use when !use.IsCircular() && context.EnterUse(use):
                try
                {
                    DrawSilhouette(canvas, use.Content, context);
                }
                finally
                {
                    context.ExitUse(use);
                }

                break;

            case SceneShape shape when !IsFinite(shape):
                break;

            case SceneRectangle rectangle when rectangle.Width > 0 && rectangle.Height > 0:
                var bounds = ToRectangle(rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height);
                if (rectangle.CornerRadius > 0)
                {
                    canvas.FillRoundedRectangle(Opaque, bounds, GetCornerRadius(rectangle));
                }
                else
                {
                    canvas.FillRectangle(Opaque, bounds);
                }

                break;

            case SceneCircle circle when circle.Radius > 0:
                canvas.FillCircle(Opaque, ToPoint(circle.CenterX, circle.CenterY), Math.Min(circle.Radius, MaxCoordinate));
                break;

            case ScenePath path when ToVectorPath(path.Data) is { } vector:
                canvas.Fill(Opaque, vector, path.FillRule is SceneFillRule.EvenOdd ? FillRule.EvenOdd : FillRule.NonZero);
                break;

            // The glyphs of a text are drawn opaque, without its stroke
            case SceneText text:
                context.SilhouetteDepth++;
                try
                {
                    DrawText(canvas, text, context);
                }
                finally
                {
                    context.SilhouetteDepth--;
                }

                break;
        }
    }

    // A group applies its clips before its filter, and its transform after it
    private static void DrawUnclipped(DrawingCanvas canvas, SceneElement element, DrawContext context)
    {
        if (element is SceneGroup group)
        {
            DrawGroup(canvas, group, context);
            return;
        }

        DrawFiltered(canvas, element, context, static (canvas, state) => DrawTransformedContent(canvas, state.element, state.context));
    }

    // The transform of an element applies inside its filter, its clips and its mask, as for a group
    private static void DrawTransformedContent(DrawingCanvas canvas, SceneElement element, DrawContext context)
    {
        if (element.Transform is { } transform)
        {
            Transform(canvas, transform, context, (element, context), static (canvas, state) => DrawContent(canvas, state.element, state.context));
            return;
        }

        DrawContent(canvas, element, context);
    }

    // Draws in the coordinates of a transform. Nothing is drawn in coordinates the canvas cannot place.
    private static void Transform<TState>(DrawingCanvas canvas, SceneTransform transform, DrawContext context, TState state, DrawingAction<TState> action)
    {
        var outer = context.Coordinates;
        if (!context.EnterTransform(transform))
            return;

        try
        {
            canvas.Transform(ToTransform(transform), state, action);
        }
        finally
        {
            context.Coordinates = outer;
        }
    }

    private static bool IsFinite(SceneShape shape) => shape switch
    {
        SceneRectangle rectangle => double.IsFinite(rectangle.X) && double.IsFinite(rectangle.Y) && double.IsFinite(rectangle.Width) && double.IsFinite(rectangle.Height),
        SceneCircle circle => double.IsFinite(circle.CenterX) && double.IsFinite(circle.CenterY) && double.IsFinite(circle.Radius),
        SceneLine line => double.IsFinite(line.X1) && double.IsFinite(line.Y1) && double.IsFinite(line.X2) && double.IsFinite(line.Y2),
        _ => true,
    };

    private static double GetCornerRadius(SceneRectangle rectangle) => Math.Min(MaxCoordinate, Math.Min(rectangle.CornerRadius, Math.Min(rectangle.Width, rectangle.Height) / 2));

    private static bool IsFinite(SceneTransform transform) => double.IsFinite(transform.A) && double.IsFinite(transform.B) && double.IsFinite(transform.C) && double.IsFinite(transform.D) && double.IsFinite(transform.E) && double.IsFinite(transform.F);

    private static void DrawFiltered(DrawingCanvas canvas, SceneElement element, DrawContext context, DrawingAction<(SceneElement element, DrawContext context)> action)
    {
        switch (element.Filter)
        {
            case SceneBlurFilter blur when blur.StandardDeviation > 0 && double.IsFinite(blur.StandardDeviation):
                canvas.Blur(Math.Min(blur.StandardDeviation, MaxBlur), (element, context), action);
                break;

            case SceneColorMatrixFilter colorMatrix:
                // A matrix with a constant alpha gives a color to the transparent pixels: as the filter region of SVG,
                // it applies to the bounds of the element only, not to the whole canvas
                if (colorMatrix.Values[19] != 0)
                {
                    // The filter applies inside the clips of the element: its region is what it draws before them
                    if (GetBounds(element, context, applyClips: false) is not { } region)
                        break;

                    canvas.Clip(ToRectangle(region.X - 1, region.Y - 1, region.Width + 2, region.Height + 2), (element, context, colorMatrix, action), static (canvas, state) => canvas.Filter(new ColorMatrix([.. state.colorMatrix.Values]), (state.element, state.context), state.action));
                    break;
                }

                canvas.Filter(new ColorMatrix([.. colorMatrix.Values]), (element, context), action);
                break;

            case SceneDropShadowFilter shadow:
                var deviation = shadow.StandardDeviation > 0 && double.IsFinite(shadow.StandardDeviation) ? Math.Min(shadow.StandardDeviation, MaxBlur) : 0;
                var offset = ToPoint(double.IsFinite(shadow.OffsetX) ? shadow.OffsetX : 0, double.IsFinite(shadow.OffsetY) ? shadow.OffsetY : 0);
                canvas.Shadow(Rgba64.FromRgba32(new Rgba32(shadow.Color.R, shadow.Color.G, shadow.Color.B, shadow.Color.A)), offset, deviation, (element, context), action);
                break;

            // A graph without a region of its own, on an element that draws nothing, draws nothing
            case SceneFilterGraph graph:
                if (SceneFilterGraphs.Create(element, graph, context) is { } filterGraph)
                {
                    canvas.Filter(filterGraph, (element, context), action);
                }

                break;

            default:
                action(canvas, (element, context));
                break;
        }
    }

    /// <summary>Draws an element: its effects, its transform and its content.</summary>
    internal static void DrawSceneElement(DrawingCanvas canvas, SceneElement element, DrawContext context) => DrawElement(canvas, element, context);

    /// <summary>Gets a rectangle that contains what an element draws, with the filters of its children, in the coordinates of its parent.</summary>
    internal static RectangleD? GetBounds(SceneElement element, DrawContext context, bool applyClips)
    {
        var bounds = element.GetBounds(text =>
        {
            // The box of each part, and the ink of its glyphs, which overhang their advance (italic letters) and rise
            // above the ascent (marks), at the position the part is drawn. A character turned around its origin stays
            // within its advance and its height of it.
            if (CreateTextPlan(text, context) is not { } plan)
                return null;

            RectangleD? area = null;
            var placement = plan.Placement;
            for (var i = 0; i < plan.Parts.Count; i++)
            {
                var (layout, _, _, rotation) = plan.Parts[i];
                var (x, baseline, width) = (placement.X[i], placement.Y[i], placement.Width[i]);
                if (!double.IsFinite(x) || !double.IsFinite(baseline) || !double.IsFinite(width))
                    continue;

                var top = baseline - layout.Baseline;
                RectangleD box;
                if (rotation != 0)
                {
                    var reach = Math.Abs(width) + layout.Height;
                    box = new RectangleD(x - reach, baseline - reach, 2 * reach, 2 * reach);
                }
                else
                {
                    box = new RectangleD(Math.Min(x, x + width), top, Math.Abs(width), layout.Height);
                    if (!layout.InkBounds.IsEmpty)
                    {
                        var ink = layout.InkBounds;
                        box = RectangleD.Union(box, new RectangleD(x + (ink.X * placement.Scale), top + ink.Y, ink.Width * placement.Scale, ink.Height));
                    }
                }

                area = area is { } union ? RectangleD.Union(union, box) : box;
            }

            return area is { } value ? new SceneBounds(value.X, value.Y, value.Width, value.Height) : null;
        }, applyClips);

        // A shape of a negative size, or that is not finite, draws nothing
        return bounds is { Width: >= 0, Height: >= 0 } value && double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Width) && double.IsFinite(value.Height)
            ? new RectangleD(value.X, value.Y, value.Width, value.Height)
            : null;
    }

    // The largest standard deviation of the blurs of the canvas
    private const double MaxBlur = 10000;

    internal static BlendMode ToBlendMode(SceneBlendMode mode) => mode switch
    {
        SceneBlendMode.Multiply => BlendMode.Multiply,
        SceneBlendMode.Screen => BlendMode.Screen,
        SceneBlendMode.Overlay => BlendMode.Overlay,
        SceneBlendMode.Darken => BlendMode.Darken,
        SceneBlendMode.Lighten => BlendMode.Lighten,
        SceneBlendMode.ColorDodge => BlendMode.ColorDodge,
        SceneBlendMode.ColorBurn => BlendMode.ColorBurn,
        SceneBlendMode.HardLight => BlendMode.HardLight,
        SceneBlendMode.SoftLight => BlendMode.SoftLight,
        SceneBlendMode.Difference => BlendMode.Difference,
        SceneBlendMode.Exclusion => BlendMode.Exclusion,
        SceneBlendMode.Hue => BlendMode.Hue,
        SceneBlendMode.Saturation => BlendMode.Saturation,
        SceneBlendMode.Color => BlendMode.Color,
        SceneBlendMode.Luminosity => BlendMode.Luminosity,
        _ => BlendMode.Normal,
    };

    private static void DrawContent(DrawingCanvas canvas, SceneElement element, DrawContext context)
    {
        switch (element)
        {

            case SceneShape shape:
                DrawShape(canvas, shape, context);
                break;

            case SceneText text:
                DrawText(canvas, text, context);
                break;

            case SceneImage image:
                DrawImage(canvas, image, context.Options);
                break;

            // A use draws its content again; a use in its own content draws nothing
            case SceneUse use when !use.IsCircular() && context.EnterUse(use):
                try
                {
                    DrawElement(canvas, use.Content, context);
                }
                finally
                {
                    context.ExitUse(use);
                }

                break;
        }
    }

    private enum ShapePart
    {
        Fill,
        Stroke,
        Markers,
    }

    // The fill, the stroke and the markers of a shape, in its paint order. A shape without a position (an empty value of a
    // chart) is not drawn.
    private static void DrawShape(DrawingCanvas canvas, SceneShape shape, DrawContext context)
    {
        if (!IsFinite(shape))
            return;

        var (first, second, third) = shape.PaintOrder switch
        {
            ScenePaintOrder.FillMarkersStroke => (ShapePart.Fill, ShapePart.Markers, ShapePart.Stroke),
            ScenePaintOrder.StrokeFillMarkers => (ShapePart.Stroke, ShapePart.Fill, ShapePart.Markers),
            ScenePaintOrder.StrokeMarkersFill => (ShapePart.Stroke, ShapePart.Markers, ShapePart.Fill),
            ScenePaintOrder.MarkersFillStroke => (ShapePart.Markers, ShapePart.Fill, ShapePart.Stroke),
            ScenePaintOrder.MarkersStrokeFill => (ShapePart.Markers, ShapePart.Stroke, ShapePart.Fill),
            _ => (ShapePart.Fill, ShapePart.Stroke, ShapePart.Markers),
        };

        DrawShapePart(canvas, shape, context, first);
        DrawShapePart(canvas, shape, context, second);
        DrawShapePart(canvas, shape, context, third);
    }

    private static void DrawShapePart(DrawingCanvas canvas, SceneShape shape, DrawContext context, ShapePart part)
    {
        if (part is ShapePart.Markers)
        {
            DrawMarkers(canvas, shape, context);
            return;
        }

        if ((part is ShapePart.Fill ? shape.Fill : shape.Stroke) is null)
            return;

        // A width of 0 is a hairline for the canvas, and no stroke in SVG
        if (part is ShapePart.Stroke && !SceneValues.HasStrokeWidth(shape.StrokeWidth))
            return;

        switch (shape)
        {
            // As in SVG, a rectangle without width or height draws nothing, not even its stroke
            case SceneRectangle rectangle when rectangle.Width > 0 && rectangle.Height > 0:
                {
                    var bounds = ToRectangle(rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height);
                    if (part is ShapePart.Fill)
                    {
                        if (rectangle.CornerRadius > 0)
                        {
                            canvas.FillRoundedRectangle(context.GetBrush(rectangle.Fill!), bounds, GetCornerRadius(rectangle));
                        }
                        else
                        {
                            canvas.FillRectangle(context.GetBrush(rectangle.Fill!), bounds);
                        }
                    }
                    else if (rectangle.CornerRadius > 0)
                    {
                        canvas.StrokeRoundedRectangle(CreatePen(rectangle, context), bounds, GetCornerRadius(rectangle));
                    }
                    else
                    {
                        canvas.StrokeRectangle(CreatePen(rectangle, context), bounds);
                    }

                    break;
                }

            case SceneCircle circle when circle.Radius > 0:
                {
                    var center = ToPoint(circle.CenterX, circle.CenterY);
                    var radius = Math.Min(circle.Radius, MaxCoordinate);
                    if (part is ShapePart.Fill)
                    {
                        canvas.FillCircle(context.GetBrush(circle.Fill!), center, radius);
                    }
                    else
                    {
                        canvas.StrokeCircle(CreatePen(circle, context), center, radius);
                    }

                    break;
                }

            // A line is not filled
            case SceneLine line when part is ShapePart.Stroke:
                canvas.StrokeLine(CreatePen(line, context), ToPoint(line.X1, line.Y1), ToPoint(line.X2, line.Y2));
                break;

            case ScenePath path when ToVectorPath(path.Data) is { } vector:
                if (part is ShapePart.Fill)
                {
                    canvas.Fill(context.GetBrush(path.Fill!), vector, path.FillRule is SceneFillRule.EvenOdd ? FillRule.EvenOdd : FillRule.NonZero);
                }
                else
                {
                    canvas.Stroke(CreatePen(path, context), vector);
                }

                break;
        }
    }

    // The content of each marker is drawn on its vertex, as a group with its own transform and effects. Its context paints
    // are the fill and the stroke of the shape, whose gradients and patterns stay in the coordinates of the shape (SVG 2,
    // 13.2). A marker drawn on a shape of its own content is not drawn again.
    private static void DrawMarkers(DrawingCanvas canvas, SceneShape shape, DrawContext context)
    {
        foreach (var (marker, vertex, isStart) in GetMarkers(shape))
        {
            var transform = marker.GetTransform(vertex, shape.StrokeWidth, isStart);
            if ((transform.A * transform.D) - (transform.B * transform.C) == 0 || !context.EnterMarker(marker))
                continue;

            var outer = context.Coordinates;
            context.Coordinates = outer with { ContextFill = outer.GetContextPaint(shape.Fill), ContextStroke = outer.GetContextPaint(shape.Stroke) };
            try
            {
                Transform(canvas, transform, context, (marker, context), static (canvas, state) => DrawElement(canvas, state.marker.Content, state.context));
            }
            finally
            {
                context.Coordinates = outer;
                context.ExitMarker(marker);
            }
        }
    }

    // The markers of a path or a line, with the vertex each one is drawn on, as SceneGeometry gives them to the bounds
    private static IEnumerable<(SceneMarker Marker, PathPoint Vertex, bool IsStart)> GetMarkers(SceneShape shape)
    {
        var (start, middle, end) = shape switch
        {
            ScenePath path => (path.MarkerStart, path.MarkerMid, path.MarkerEnd),
            SceneLine line => (line.MarkerStart, null, line.MarkerEnd),
            _ => (null, null, null),
        };

        if (start is null && middle is null && end is null)
            yield break;

        var vertices = shape switch
        {
            ScenePath path => path.Data.GetVertices(),
            SceneLine line => new PathBuilder().MoveTo(line.X1, line.Y1).LineTo(line.X2, line.Y2).Build().GetVertices(),
            _ => [],
        };

        for (var i = 0; i < vertices.Count; i++)
        {
            var vertex = vertices[i];
            if (!double.IsFinite(vertex.X) || !double.IsFinite(vertex.Y))
                continue;

            if (i == 0 && start is not null)
            {
                yield return (start, vertex, true);
            }

            if (i > 0 && i < vertices.Count - 1 && middle is not null)
            {
                yield return (middle, vertex, false);
            }

            if (i == vertices.Count - 1 && end is not null)
            {
                yield return (end, vertex, false);
            }
        }
    }

    private static void DrawGroup(DrawingCanvas canvas, SceneGroup group, DrawContext context)
    {
        if (group.Clip is { } clip)
        {
            // A clip without area leaves nothing visible
            if (!SceneValues.HasArea(clip))
                return;

            canvas.Clip(ToRectangle(clip.X, clip.Y, clip.Width, clip.Height), (group, context), static (canvas, state) => DrawClipPath(canvas, state.group, state.context));
            return;
        }

        DrawClipPath(canvas, group, context);
    }

    private static void DrawClipPath(DrawingCanvas canvas, SceneGroup group, DrawContext context)
    {
        if (group.ClipPath is { } clipPath)
        {
            // An empty clip path leaves nothing visible, as in SVG
            if (ToVectorPath(clipPath) is not { } vector)
                return;

            canvas.Clip(vector, (group, context), static (canvas, state) => DrawGroupFiltered(canvas, state.group, state.context), group.ClipRule is SceneFillRule.EvenOdd ? FillRule.EvenOdd : FillRule.NonZero);
            return;
        }

        DrawGroupFiltered(canvas, group, context);
    }

    private static void DrawGroupFiltered(DrawingCanvas canvas, SceneGroup group, DrawContext context)
    {
        DrawFiltered(canvas, group, context, static (canvas, state) => DrawTransformed(canvas, (SceneGroup)state.element, state.context));
    }

    // The inks of the CMYK images (JPEG, TIFF) are converted to colors, as a viewer does
    private static readonly ImageDecodeOptions DecodeOptions = new() { CmykConversion = CmykConversionOptions.Default };

    private static void DrawImage(DrawingCanvas canvas, SceneImage image, SceneImageOptions options)
    {
        if (!(image.Width > 0) || !(image.Height > 0) || !double.IsFinite(image.X) || !double.IsFinite(image.Y) || !double.IsFinite(image.Width) || !double.IsFinite(image.Height))
            return;

        // Each draw decodes its own image: drawing takes an exclusive lease on the pixels of its source, so an image
        // shared by concurrent renders would fail. The canvas reads the pixels during the call.
        Image? decoded = null;
        try
        {
            // As a viewer (image-orientation: from-image), the orientation of a photo turns it before it is placed
            decoded = Image.Load(image.Data.Span, DecodeOptions);
            decoded.AutoOrient();
        }
        catch (ImageException exception)
        {
            // An image that cannot be decoded is not drawn
            decoded?.Dispose();
            options.ImageDecodingFailed?.Invoke(image, exception);
            return;
        }

        using (decoded)
        {
            var frame = decoded.Frames[0];
            var viewport = ToRectangle(image.X, image.Y, image.Width, image.Height);
            if (image.Alignment is SceneAspectRatio.None)
            {
                canvas.DrawImage(frame, viewport);
                return;
            }

            // The image is placed as the view box of its pixels in its rectangle, which cuts it when it covers it
            var viewBox = new SceneViewBox(new SceneBounds(0, 0, frame.Width, frame.Height), new SceneBounds(image.X, image.Y, image.Width, image.Height)) { Alignment = image.Alignment, Slice = image.Slice };
            if (viewBox.GetTransform() is not { } transform)
                return;

            var destination = ToRectangle(transform.E, transform.F, frame.Width * transform.A, frame.Height * transform.D);
            if (image.Slice)
            {
                canvas.Clip(viewport, (frame, destination), static (canvas, state) => canvas.DrawImage(state.frame, state.destination));
            }
            else
            {
                canvas.DrawImage(frame, destination);
            }
        }
    }

    private static void DrawTransformed(DrawingCanvas canvas, SceneGroup group, DrawContext context)
    {
        if (group.Transform is { } transform)
        {
            Transform(canvas, transform, context, (group, context), static (canvas, state) => DrawViewBox(canvas, state.group, state.context));
            return;
        }

        DrawViewBox(canvas, group, context);
    }

    // A view box cuts the children to its viewport and maps them to it; a view box that draws nothing has no children
    private static void DrawViewBox(DrawingCanvas canvas, SceneGroup group, DrawContext context)
    {
        if (group.ViewBox is not { } viewBox)
        {
            DrawChildren(canvas, group, context);
            return;
        }

        if (viewBox.GetTransform() is not { } transform)
            return;

        var viewport = viewBox.Viewport;
        canvas.Clip(ToRectangle(viewport.X, viewport.Y, viewport.Width, viewport.Height), (group, context, transform), static (canvas, state) =>
            Transform(canvas, state.transform, state.context, (state.group, state.context), static (canvas, state) => DrawChildren(canvas, state.group, state.context)));
    }

    private static void DrawText(DrawingCanvas canvas, SceneText text, DrawContext context)
    {
        if (text.Path is null && text.Rotation != 0 && double.IsFinite(text.Rotation))
        {
            if (!(Math.Abs(text.X) <= MaxCoordinate) || !(Math.Abs(text.Y) <= MaxCoordinate))
                return;

            // The paints of the text are created in its coordinates: a context paint is not turned with it
            var outer = context.Coordinates;
            if (!context.EnterTransform(SceneTransform.Rotate(text.Rotation, text.X, text.Y)))
                return;

            try
            {
                canvas.Transform(AffineTransform.CreateRotation(text.Rotation, new PointD(text.X, text.Y)), (text, context), static (canvas, state) => DrawUnrotatedText(canvas, state.text, state.context));
            }
            finally
            {
                context.Coordinates = outer;
            }

            return;
        }

        DrawUnrotatedText(canvas, text, context);
    }

    private static void DrawUnrotatedText(DrawingCanvas canvas, SceneText text, DrawContext context)
    {
        if (CreateTextPlan(text, context) is not { } plan)
            return;

        if (text.Path is { } path)
        {
            DrawTextOnPath(canvas, text, path, plan);
        }
        else
        {
            DrawTextParts(canvas, text, plan);
        }
    }

    // The parts follow the path from where TextPlacement puts them, their baseline moved across it by their shifts. The
    // characters beyond the ends of the path are not drawn, as in SVG.
    private static void DrawTextOnPath(DrawingCanvas canvas, SceneText text, PathData path, TextPlan plan)
    {
        if (ToVectorPath(path) is not { } vector)
            return;

        var strokeFirst = TextPlacement.IsStrokeFirst(text.PaintOrder);
        for (var i = 0; i < plan.Parts.Count; i++)
        {
            var part = plan.Parts[i];
            var (start, offset) = (plan.Placement.X[i], -plan.Placement.Y[i]);
            if (!(Math.Abs(start) <= MaxCoordinate) || !(Math.Abs(offset) <= MaxCoordinate))
                continue;

            var options = new TextPathOptions { StartOffset = start, BaselineOffset = offset, Overflow = TextPathOverflow.Clip };
            if (strokeFirst && part.Stroke is { } firstStroke)
            {
                canvas.StrokeText(firstStroke, part.Layout, vector, options);
            }

            canvas.FillText(part.Fill, part.Layout, vector, options);
            if (!strokeFirst && part.Stroke is { } lastStroke)
            {
                canvas.StrokeText(lastStroke, part.Layout, vector, options);
            }
        }
    }

    // The scene positions a text by its baseline; a layout is drawn from its top-left corner. Each part is drawn where
    // TextPlacement puts it, scaled to the length of the text and turned around its origin on the baseline.
    private static void DrawTextParts(DrawingCanvas canvas, SceneText text, TextPlan plan)
    {
        var strokeFirst = TextPlacement.IsStrokeFirst(text.PaintOrder);
        var scale = plan.Placement.Scale;
        for (var i = 0; i < plan.Parts.Count; i++)
        {
            var part = plan.Parts[i];
            var (x, baseline) = (plan.Placement.X[i], plan.Placement.Y[i]);
            var origin = new PointD(x, baseline - part.Layout.Baseline);
            if (!(Math.Abs(x) <= MaxCoordinate) || !(Math.Abs(baseline) <= MaxCoordinate) || !(Math.Abs(origin.Y) <= MaxCoordinate))
                continue;

            if (part.Rotation == 0 && scale == 1)
            {
                DrawTextPart(canvas, part, origin, strokeFirst);
                continue;
            }

            var center = new PointD(x, baseline);
            var transform = AffineTransform.CreateScale(scale, 1, center).Then(AffineTransform.CreateRotation(part.Rotation, center));
            canvas.Transform(transform, (part, origin, strokeFirst), static (canvas, state) => DrawTextPart(canvas, state.part, state.origin, state.strokeFirst));
        }
    }

    // The fill draws the lines of the text too; the outline is drawn before or after it
    private static void DrawTextPart(DrawingCanvas canvas, TextPart part, PointD origin, bool strokeFirst)
    {
        if (strokeFirst && part.Stroke is { } firstStroke)
        {
            canvas.StrokeText(firstStroke, part.Layout, origin);
        }

        canvas.FillText(part.Fill, part.Layout, origin);
        if (!strokeFirst && part.Stroke is { } lastStroke)
        {
            canvas.StrokeText(lastStroke, part.Layout, origin);
        }
    }

    /// <summary>A part of a text: characters that one layout draws, with the paint of their glyphs, their outline and the rotation of their glyph.</summary>
    private sealed record TextPart(TextLayout Layout, Brush Fill, Pen? Stroke, double Rotation);

    /// <summary>The parts of a text, and where <see cref="TextPlacement"/> puts them.</summary>
    private sealed record TextPlan(List<TextPart> Parts, TextPlacement.Result Placement);

    /// <summary>The characters of a span drawn with one layout, before they are laid out.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TextPiece(int Span, string Text, SceneFont Font, SceneTextDecorations Decorations, Spacing Spacing, Brush Fill, Brush? DecorationFill, Pen? Stroke, double Rotation);

    // The start of the last run of one direction of a text (Unicode Bidirectional Algorithm), whether that run is written
    // from right to left, and whether the paragraph of the text is (its lowest level is odd)
    private static (int Start, bool IsRightToLeft, bool IsParagraphRightToLeft) GetLastRun(string text, TextDirection direction)
    {
        if (text.Length is 0)
            return (0, false, false);

        var levels = new byte[text.Length];
        UnicodeBidi.ResolveLevels(text, direction is TextDirection.RightToLeft ? UnicodeBidiDirection.RightToLeft : UnicodeBidiDirection.Auto, levels);
        var start = levels.Length - 1;
        while (start > 0 && levels[start - 1] == levels[^1])
        {
            start--;
        }

        return (start, (levels[^1] & 1) != 0, (levels.Min() & 1) != 0);
    }

    private static readonly TextLayoutOptions RightToLeftOptions = new() { Direction = TextDirection.RightToLeft };

    /// <summary>
    /// Lays out a text: one layout per span, each with its own style, so that no kerning crosses the spans; one per
    /// grapheme cluster of a span whose characters are turned. A text fitted to its length by its spacing gets no spacing
    /// after its last character.
    /// </summary>
    private static TextPlan? CreateTextPlan(SceneText text, DrawContext context)
    {
        if (text.Text.Length is 0)
            return null;

        var pieces = new List<TextPiece>();
        if (text.Spans.Count is 0)
        {
            AddPieces(-1, null, text.Text, text.Font, text.Decorations, new Spacing(text.LetterSpacing, text.WordSpacing));
        }
        else
        {
            for (var i = 0; i < text.Spans.Count; i++)
            {
                var span = text.Spans[i];
                var font = span.Font ?? text.Font;
                if (span.Text.Length > 0)
                {
                    AddPieces(i, span, span.Text, font, span.Decorations ?? text.Decorations, new Spacing(span.LetterSpacing ?? text.LetterSpacing, span.WordSpacing ?? text.WordSpacing));
                }
            }
        }

        if (pieces.Count is 0)
            return null;

        var direction = text.Direction is SceneTextDirection.RightToLeft ? TextDirection.RightToLeft : TextDirection.Auto;

        // A text fitted to its length by its spacing gets no spacing after its last character. Its last span is shaped
        // whole, so its letters keep their joins. When the span is one run of one direction, the gap after its last
        // character is beyond its width from left to right, and at its left from right to left. A span of several runs is
        // split at the start of its last run, where shaping stops anyway, when that keeps the order of its runs (its
        // paragraph has the direction the parts are placed in); else the last character keeps its gap, and the difference
        // of the length is spread over all the characters.
        var endsRightToLeft = false;
        var spaceLastCluster = false;
        if (TextPlacement.IsFittedBySpacing(text))
        {
            var last = pieces[^1];
            var (runStart, isRightToLeft, isParagraphRightToLeft) = GetLastRun(last.Text, direction);
            endsRightToLeft = isRightToLeft;
            if (runStart > 0)
            {
                if (isParagraphRightToLeft == (text.Direction is SceneTextDirection.RightToLeft))
                {
                    pieces[^1] = last with { Text = last.Text[..runStart] };
                    pieces.Add(last with { Text = last.Text[runStart..] });
                }
                else
                {
                    spaceLastCluster = true;
                }
            }
        }

        var layouts = new TextLayout[pieces.Count];
        var items = new TextPlacement.Item[pieces.Count];
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            layouts[i] = CreateLayout(piece, gapSpacing: 0, direction, context);
            var metrics = GetFonts(piece.Font, context).Primary.GetMetrics(piece.Font.Size);
            items[i] = new TextPlacement.Item(piece.Span, layouts[i].Width, TextPlacement.CountClusters(piece.Text), TextPlacement.GetBaselineOffset(text.Baseline, metrics.Ascent, metrics.Descent, metrics.XHeight));
        }

        var placement = TextPlacement.Place(text, items, spaceLastCluster);
        var parts = new List<TextPart>(pieces.Count);
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            var layout = placement.GapSpacing != 0 ? CreateLayout(piece, placement.GapSpacing, direction, context) : layouts[i];
            parts.Add(new TextPart(layout, piece.Fill, piece.Stroke, piece.Rotation));
        }

        if (placement.GapSpacing != 0 && placement.LastItem == pieces.Count - 1 && endsRightToLeft)
        {
            placement.X[placement.LastItem] -= placement.GapSpacing;
        }

        return new TextPlan(parts, placement);

        void AddPieces(int index, SceneTextSpan? span, string value, SceneFont font, SceneTextDecorations decorations, Spacing spacing)
        {
            // A size that is not valid draws nothing; the largest one is the one of the fonts of the canvas
            if (!(font.Size > 0) || !double.IsFinite(font.Size))
                return;

            if (font.Size > MaxFontSize)
            {
                font = font with { Size = MaxFontSize };
            }

            value = TextPlacement.NormalizeWhiteSpace(value);

            // In the silhouette of a clipping path, the glyphs are opaque, without their outline and their lines
            var silhouette = context.SilhouetteDepth > 0;
            if (silhouette)
            {
                decorations = SceneTextDecorations.None;
            }

            var (fillPaint, fillColor) = TextPlacement.GetFill(text, span);
            var fill = silhouette ? Opaque : fillPaint is null ? ToBrush(fillColor) : context.GetBrush(fillPaint);
            var (decorationPaint, decorationColor) = TextPlacement.GetDecorationFill(text, span);
            var decorationFill = silhouette || TextPlacement.IsSamePaint((decorationPaint, decorationColor), (fillPaint, fillColor))
                ? null
                : decorationPaint is null ? ToBrush(decorationColor) : context.GetBrush(decorationPaint);
            var stroke = !silhouette && TextPlacement.GetStroke(text, span) is { } strokePaint ? CreateTextPen(text, strokePaint, context) : null;
            var rotation = text.Path is null ? TextPlacement.GetGlyphRotation(span) : 0;
            if (rotation == 0)
            {
                pieces.Add(new TextPiece(index, value, font, decorations, spacing, fill, decorationFill, stroke, rotation));
                return;
            }

            foreach (var cluster in TextPlacement.GetClusters(value))
            {
                pieces.Add(new TextPiece(index, cluster, font, decorations, spacing, fill, decorationFill, stroke, rotation));
            }
        }
    }

    private const double MaxFontSize = 65536;

    private static TextLayout CreateLayout(TextPiece piece, double gapSpacing, TextDirection direction, DrawContext context)
    {
        var decorations = ToDecorations(piece.Decorations);
        var spacing = gapSpacing == 0 ? piece.Spacing : new Spacing(piece.Spacing.Letter + gapSpacing, piece.Spacing.Word);
        if (context.Fonts is null && decorations is TextDecorations.None && spacing.IsNone && piece.DecorationFill is null && direction is TextDirection.Auto)
            return TextLayout.Create(piece.Text, context.Options.GetFont(piece.Font), piece.Font.Size);

        var style = CreateStyle(GetFonts(piece.Font, context), piece.Font.Size, decorations, spacing, piece.DecorationFill);
        return TextLayout.Create(piece.Text, style, direction is TextDirection.RightToLeft ? RightToLeftOptions : null);
    }

    private static FontStack GetFonts(SceneFont font, DrawContext context) => context.Fonts is { } collection ? SceneFontCache.GetStack(collection, font, context.FontFamily) : context.Options.GetFont(font);

    // A letter spacing turns the optional ligatures off, as in CSS: the space goes between the letters they would join
    private static readonly FontFeature[] NoLigatures = [new("liga", 0), new("clig", 0), new("dlig", 0)];

    /// <summary>Creates the style of a text: <see cref="ImageTextMeasurer"/> measures the texts with the styles that draw them.</summary>
    internal static TextStyle CreateStyle(FontStack fonts, double size, TextDecorations decorations, Spacing spacing, Brush? decorationBrush = null)
    {
        return new TextStyle(fonts, size)
        {
            Decorations = decorations,
            DecorationBrush = decorationBrush,
            LetterSpacing = spacing.Letter,
            WordSpacing = spacing.Word,
            Features = spacing.Letter is 0 ? [] : NoLigatures,
        };
    }

    private static TextDecorations ToDecorations(SceneTextDecorations decorations)
    {
        return (decorations.HasFlag(SceneTextDecorations.Underline) ? TextDecorations.Underline : TextDecorations.None)
            | (decorations.HasFlag(SceneTextDecorations.Strikethrough) ? TextDecorations.Strikethrough : TextDecorations.None)
            | (decorations.HasFlag(SceneTextDecorations.Overline) ? TextDecorations.Overline : TextDecorations.None);
    }

    /// <summary>The letter spacing and the word spacing of a text: 0 when they are not finite, within the limits of <see cref="TextStyle"/>.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Spacing
    {
        private const double MaxSpacing = 65536;

        public Spacing(double letter, double word)
        {
            Letter = Normalize(letter);
            Word = Normalize(word);
        }

        public double Letter { get; }

        public double Word { get; }

        public bool IsNone => Letter is 0 && Word is 0;

        private static double Normalize(double value) => double.IsFinite(value) ? Math.Clamp(value, -MaxSpacing, MaxSpacing) : 0;
    }

    private static Pen CreatePen(SceneShape shape, DrawContext context)
    {
        // A stroke that does not scale is measured in pixels of the canvas: its width and its dashes are scaled with the scene
        double? nonScalingScale = shape.NonScalingStroke ? context.Options.Scale : null;
        var brush = context.GetBrush(shape.Stroke!);
        if (shape.StrokeDashArray is { } dashes && SceneValues.HasDashes(dashes))
            return CreatePen(brush, shape.StrokeWidth, dashes, shape.StrokeDashOffset, shape.MiterLimit, shape.LineCap, shape.LineJoin, nonScalingScale);

        // Consecutive shapes often have the same stroke (the bars of a chart): they share the pen, which is immutable
        var key = new PenKey(brush, shape.StrokeWidth, shape.StrokeDashOffset, shape.MiterLimit, shape.LineCap, shape.LineJoin, nonScalingScale);
        if (context.LastPen is { } lastPen && context.LastPenKey == key)
            return lastPen;

        var pen = CreatePen(brush, shape.StrokeWidth, dashArray: null, shape.StrokeDashOffset, shape.MiterLimit, shape.LineCap, shape.LineJoin, nonScalingScale);
        (context.LastPen, context.LastPenKey) = (pen, key);
        return pen;
    }

    // The outline of the glyphs of a text, with the width, the dashes and the joins of the text
    private static Pen CreateTextPen(SceneText text, ScenePaint stroke, DrawContext context)
    {
        return CreatePen(context.GetBrush(stroke), text.StrokeWidth, text.StrokeDashArray, text.StrokeDashOffset, text.MiterLimit, text.LineCap, text.LineJoin, nonScalingScale: null);
    }

    // The shortest pattern of dashes of the canvas
    private const double MinDashPatternLength = 1.0 / 1024;

    // With a scale for the strokes that do not scale, the pen is in pixels of the canvas
    private static Pen CreatePen(Brush brush, double width, IReadOnlyList<double>? dashArray, double dashOffset, double miterLimit, SceneLineCap lineCap, SceneLineJoin lineJoin, double? nonScalingScale)
    {
        // Dashes too short for the canvas are drawn as a solid line
        var scale = nonScalingScale ?? 1;
        double[]? dashPattern = null;
        if (dashArray is { } dashes && SceneValues.HasDashes(dashes))
        {
            dashPattern = [.. dashes.Select(dash => Math.Min(dash * scale, MaxCoordinate))];
            if (dashPattern.Sum() < MinDashPatternLength)
            {
                dashPattern = null;
            }
        }

        return new Pen(brush, Math.Min(width * scale, MaxCoordinate))
        {
            DashPattern = dashPattern,
            DashOffset = double.IsFinite(dashOffset) ? dashOffset * scale : 0,
            ScalesWithTransform = nonScalingScale is null,
            MiterLimit = miterLimit >= 1 && double.IsFinite(miterLimit) ? Math.Min(miterLimit, 1048576) : 4,
            LineCap = lineCap switch
            {
                SceneLineCap.Round => LineCap.Round,
                SceneLineCap.Square => LineCap.Square,
                _ => LineCap.Butt,
            },
            LineJoin = lineJoin switch
            {
                SceneLineJoin.Round => LineJoin.Round,
                SceneLineJoin.Bevel => LineJoin.Bevel,
                _ => LineJoin.Miter,
            },
        };
    }

    // As in SVG, a gradient without radius, or whose coordinates are not valid, paints the color of its last stop, and a
    // gradient without stops, or whose transform cannot be inverted, paints nothing. The placement is the transform from
    // the coordinates of the paint to the ones it is drawn in, or null when they are the same.
    private static Brush CreateGradientBrush(SceneGradientPaint gradient, SceneTransform? placement)
    {
        if (gradient.Stops.Count is 0 || GetPaintTransform(gradient.Transform, placement) is not { } transform)
            return Transparent;

        if (!SceneValues.HasFiniteGeometry(gradient) || gradient is RadialGradientPaint { Radius: <= 0 })
            return ToBrush(gradient.Stops[^1].Color);

        var stops = CollectionsMarshal.AsSpan(GetStops(gradient.Stops));
        return gradient switch
        {
            LinearGradientPaint linear => new LinearGradientBrush(ToPoint(linear.X1, linear.Y1), ToPoint(linear.X2, linear.Y2), stops)
            {
                SpreadMode = ToSpreadMode(gradient.Spread),
                Transform = transform,
            },
            RadialGradientPaint radial => new RadialGradientBrush(ToPoint(radial.CenterX, radial.CenterY), Math.Min(radial.Radius, MaxCoordinate), stops)
            {
                FocalPoint = ToPoint(radial.FocalX, radial.FocalY),
                FocalRadius = radial.FocalRadius > 0 && double.IsFinite(radial.FocalRadius) ? Math.Min(radial.FocalRadius, MaxCoordinate) : 0,
                SpreadMode = ToSpreadMode(gradient.Spread),
                Transform = transform,
            },
            _ => throw new NotSupportedException($"The paint '{gradient.GetType()}' is not supported."),
        };
    }

    // The stops with increasing offsets. SVG mixes the color and the opacity of two stops separately, and the brushes mix
    // the colors multiplied by their opacity, which is a curve of the second degree between two stops: stops are added on
    // it, so that a color is within a quarter of a sample of 8 bits.
    private static List<GradientStop> GetStops(IReadOnlyList<SceneGradientStop> stops)
    {
        var result = new List<GradientStop>(stops.Count);
        var (previousOffset, previous) = (0.0, default(SceneColor));
        for (var i = 0; i < stops.Count; i++)
        {
            var color = stops[i].Color;
            var offset = Math.Max(previousOffset, SceneValues.GetStopOffset(stops[i].Offset));
            if (i > 0 && offset > previousOffset && color.A != previous.A)
            {
                var colorDifference = Math.Max(Math.Abs(color.R - previous.R), Math.Max(Math.Abs(color.G - previous.G), Math.Abs(color.B - previous.B)));
                var count = (int)Math.Ceiling(Math.Sqrt(Math.Abs(color.A - previous.A) * colorDifference / 255.0));
                for (var j = 1; j < count; j++)
                {
                    var position = (double)j / count;
                    var mix = new Rgba64(Mix(previous.R, color.R, position), Mix(previous.G, color.G, position), Mix(previous.B, color.B, position), Mix(previous.A, color.A, position));
                    result.Add(new GradientStop(previousOffset + (position * (offset - previousOffset)), mix));
                }
            }

            result.Add(new GradientStop(offset, Rgba64.FromRgba32(new Rgba32(color.R, color.G, color.B, color.A))));
            (previousOffset, previous) = (offset, color);
        }

        return result;

        // The samples of 16 bits are the ones of 8 bits multiplied by 257
        static ushort Mix(byte first, byte second, double position) => (ushort)Math.Round((first + (position * (second - first))) * 257, MidpointRounding.AwayFromZero);
    }

    // The transform of a paint, followed by its placement; null when it is not finite or cannot be inverted: it paints nothing
    private static AffineTransform? GetPaintTransform(SceneTransform? paintTransform, SceneTransform? placement)
    {
        var transform = paintTransform ?? SceneTransform.Identity;
        if (placement is { } value)
        {
            transform = transform.Then(value);
        }

        return IsFinite(transform) && ToTransform(transform) is var result && result.TryInvert(out _) ? result : null;
    }

    private static GradientSpreadMode ToSpreadMode(SceneGradientSpread spread) => spread switch
    {
        SceneGradientSpread.Repeat => GradientSpreadMode.Repeat,
        SceneGradientSpread.Reflect => GradientSpreadMode.Reflect,
        _ => GradientSpreadMode.Pad,
    };

    private static AffineTransform ToTransform(SceneTransform transform) => new(transform.A, transform.B, transform.C, transform.D, transform.E, transform.F);

    /// <summary>What a pen without dashes is created from.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct PenKey(Brush Brush, double Width, double DashOffset, double MiterLimit, SceneLineCap LineCap, SceneLineJoin LineJoin, double? NonScalingScale);

    /// <summary>The paint a context paint stands for, and the transform from the coordinates being drawn in to the ones of the paint.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct ContextPaintValue(ScenePaint? Paint, SceneTransform ToPaint)
    {
        public ContextPaintValue Transform(SceneTransform transform) => Paint is null ? this : this with { ToPaint = transform.Then(ToPaint) };
    }

    /// <summary>The coordinates being drawn in: their transform to the ones of the scene, and the paints of the shape whose marker is being drawn.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct CoordinateState(SceneTransform ToScene, ContextPaintValue ContextFill, ContextPaintValue ContextStroke)
    {
        public static CoordinateState Default => new(SceneTransform.Identity, default, default);

        /// <summary>Gets what a paint of a shape is for the markers of the shape: the paint, or the one a context paint stands for.</summary>
        public ContextPaintValue GetContextPaint(ScenePaint? paint) => paint is ContextPaint context ? (context.IsStroke ? ContextStroke : ContextFill) : new(paint, SceneTransform.Identity);
    }

    internal sealed class DrawContext(SceneImageOptions options, Dictionary<ScenePaint, Brush> brushes)
    {
        public SceneImageOptions Options { get; } = options;

        /// <summary>Gets the fonts that draw the texts, or <see langword="null"/> to draw them with the fonts of each style of <see cref="Options"/>.</summary>
        public SceneFontCollection? Fonts { get; init; }

        /// <summary>Gets the family of the texts that name none (<see cref="Scene.FontFamily"/>).</summary>
        public string? FontFamily { get; init; }

        // The patterns whose content is being drawn: a pattern cannot paint with itself; the same for the markers
        private readonly HashSet<PatternPaint> _drawingPatterns = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<SceneMarker> _drawingMarkers = new(ReferenceEqualityComparer.Instance);

        // The conversion of a color to a paint creates a paint per shape: the brushes of the solid paints, which are
        // immutable, are shared by color, not by paint
        private readonly Dictionary<SceneColor, Brush> _solidBrushes = [];

        /// <summary>Gets or sets the last pen created for a shape without dashes, from <see cref="LastPenKey"/>.</summary>
        public Pen? LastPen { get; set; }

        /// <summary>Gets or sets what <see cref="LastPen"/> was created from.</summary>
        public PenKey LastPenKey { get; set; }

        private readonly HashSet<SceneUse> _drawingUses = new(ReferenceEqualityComparer.Instance);

        public bool EnterUse(SceneUse use) => _drawingUses.Add(use);

        public void ExitUse(SceneUse use) => _drawingUses.Remove(use);

        private readonly HashSet<SceneClipPath> _drawingClipPaths = new(ReferenceEqualityComparer.Instance);

        /// <summary>Gets or sets the coordinates being drawn in.</summary>
        public CoordinateState Coordinates { get; set; } = CoordinateState.Default;

        // The largest factor of the transforms: the product of the largest ones and of the coordinates is finite, and so are
        // their squares
        private const double MaxFactor = 1e100;

        /// <summary>Changes <see cref="Coordinates"/> to the ones of a transform. Returns <see langword="false"/>, without a change, when they are out of the limits of the canvas.</summary>
        public bool EnterTransform(SceneTransform transform)
        {
            var toScene = transform.Then(Coordinates.ToScene);
            ReadOnlySpan<double> factors = [toScene.A, toScene.B, toScene.C, toScene.D, toScene.E, toScene.F];
            foreach (var factor in factors)
            {
                if (!(Math.Abs(factor) <= MaxFactor))
                    return false;
            }

            Coordinates = new CoordinateState(toScene, Coordinates.ContextFill.Transform(transform), Coordinates.ContextStroke.Transform(transform));
            return true;
        }

        /// <summary>Gets or sets the depth of the silhouettes of clipping paths being drawn: every paint is opaque, and the texts are not stroked.</summary>
        public int SilhouetteDepth { get; set; }

        // The clipping paths and the masks nested in each other are drawn for each element they apply to: the work can double
        // at each level.
        private const int MaxNestedMaskElements = 20_000;
        private int _nestedMaskElements;

        /// <summary>Gets or sets the number of masks and of clipping paths, nested in each other, whose content is being drawn.</summary>
        public int MaskDepth
        {
            get;
            set
            {
                field = value;
                if (value == 0)
                {
                    _nestedMaskElements = 0;
                }
            }
        }

        /// <summary>Counts an element that is about to be drawn, when it is in a mask or a clipping path that is in another one.</summary>
        /// <exception cref="InvalidOperationException">The masks and the clipping paths of one element draw too many elements.</exception>
        public void CountMaskElement()
        {
            if (MaskDepth > 1 && ++_nestedMaskElements > MaxNestedMaskElements)
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The clipping paths and the masks nested in the ones of an element draw more than {MaxNestedMaskElements} elements."));
        }

        public bool EnterClipPath(SceneClipPath clipPath) => _drawingClipPaths.Add(clipPath);

        public void ExitClipPath(SceneClipPath clipPath) => _drawingClipPaths.Remove(clipPath);

        // The image primitives of the filters whose element is being drawn: an element that draws itself through its own
        // filter draws nothing there
        private readonly HashSet<SceneImagePrimitive> _drawingFilterImages = new(ReferenceEqualityComparer.Instance);

        public bool EnterFilterImage(SceneImagePrimitive primitive) => _drawingFilterImages.Add(primitive);

        public void ExitFilterImage(SceneImagePrimitive primitive) => _drawingFilterImages.Remove(primitive);

        public bool EnterMarker(SceneMarker marker) => _drawingMarkers.Add(marker);

        public void ExitMarker(SceneMarker marker) => _drawingMarkers.Remove(marker);

        public Brush GetBrush(ScenePaint paint)
        {
            if (SilhouetteDepth > 0)
                return Opaque;

            SceneTransform? placement = null;
            if (paint is ContextPaint)
            {
                var context = Coordinates.GetContextPaint(paint);
                if (context.Paint is null)
                    return Transparent;

                paint = context.Paint;
                if (paint is not SolidPaint)
                {
                    if (!IsFinite(context.ToPaint) || !ToTransform(context.ToPaint).TryInvert(out var inverse))
                        return Transparent;

                    placement = new SceneTransform(inverse.M11, inverse.M12, inverse.M21, inverse.M22, inverse.OffsetX, inverse.OffsetY);
                }
            }

            if (paint is PatternPaint drawing && _drawingPatterns.Contains(drawing))
                return Transparent;

            if (paint is SolidPaint solid)
            {
                if (!_solidBrushes.TryGetValue(solid.Color, out var solidBrush))
                {
                    solidBrush = ToBrush(solid.Color);
                    _solidBrushes.Add(solid.Color, solidBrush);
                }

                return solidBrush;
            }

            // The placement of a context paint is the one of a marker: its brush is not shared
            if (placement is not null)
                return CreateBrush(paint, placement);

            if (!brushes.TryGetValue(paint, out var brush))
            {
                brush = CreateBrush(paint, placement: null);
                brushes.Add(paint, brush);
            }

            return brush;
        }

        private Brush CreateBrush(ScenePaint paint, SceneTransform? placement) => paint switch
        {
            PatternPaint pattern => CreatePatternBrush(pattern, placement),
            SceneGradientPaint gradient => CreateGradientBrush(gradient, placement),
            _ => throw new NotSupportedException($"The paint '{paint.GetType()}' is not supported."),
        };

        // A tile without area, or out of the limits of the canvas, paints nothing
        private Brush CreatePatternBrush(PatternPaint pattern, SceneTransform? placement)
        {
            var tile = pattern.Tile;
            ReadOnlySpan<double> coordinates = [tile.X, tile.Y, tile.Width, tile.Height, tile.Right, tile.Bottom];
            foreach (var coordinate in coordinates)
            {
                if (!double.IsFinite(coordinate) || Math.Abs(coordinate) > MaxCoordinate)
                    return Transparent;
            }

            if (!(tile.Width > 0 && tile.Height > 0) || GetPaintTransform(pattern.Transform, placement) is not { } transform)
                return Transparent;

            return new PatternBrush(new RectangleD(tile.X, tile.Y, tile.Width, tile.Height), canvas => DrawPattern(canvas, pattern))
            {
                Transform = transform,
            };
        }

        private void DrawPattern(DrawingCanvas canvas, PatternPaint pattern)
        {
            if (!_drawingPatterns.Add(pattern))
                return;

            // The content of a pattern has its own coordinates, without a context paint: the brush is shared by the shapes it paints
            var (outer, outerSilhouette) = (Coordinates, SilhouetteDepth);
            (Coordinates, SilhouetteDepth) = (CoordinateState.Default, 0);
            try
            {
                DrawElement(canvas, pattern.Content, this);
            }
            finally
            {
                (Coordinates, SilhouetteDepth) = (outer, outerSilhouette);
                _drawingPatterns.Remove(pattern);
            }
        }
    }
}
