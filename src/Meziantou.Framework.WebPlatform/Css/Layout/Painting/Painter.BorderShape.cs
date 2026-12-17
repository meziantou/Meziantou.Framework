using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

// The boxes shaped by border-shape (https://drafts.csswg.org/css-borders-4/#border-shape): their border, shadows and outline
// follow the paths of BorderShapeGeometry instead of the edges of the box.
internal sealed partial class Painter
{
    /// <summary>
    /// Paints the border of a box shaped by <c>border-shape</c> (https://drafts.csswg.org/css-borders-4/#border-shape-syntax):
    /// the stroke of the shape, of the width of the relevant side, or the area between the two shapes, in the border color of
    /// the relevant side. The border styles are not applied (the stroke is solid, as in Blink), and the area between two
    /// shapes is filled whatever the border widths.
    /// </summary>
    private void PaintShapedBorder(BoxFragment fragment, BorderShapeGeometry shape, PhysicalOffset origin)
    {
        var color = GetColor(fragment.Box.Style, shape.RelevantSide switch
        {
            PhysicalSide.Top => "border-top-color",
            PhysicalSide.Right => "border-right-color",
            PhysicalSide.Bottom => "border-bottom-color",
            _ => "border-left-color",
        });
        if (!color.IsTransparent)
        {
            FillBorderArea(shape, origin, color, fragment.Box.Element);
        }
    }

    /// <summary>Fills the area of a border shaped by <c>border-shape</c> with a color (the border, or the mask of <c>background-clip: border-area</c>).</summary>
    private void FillBorderArea(BorderShapeGeometry shape, PhysicalOffset origin, DisplayColor color, Dom.Node? source)
    {
        if (shape.InnerShape is not null)
        {
            FillRing(PathOperations.Translate(shape.Shape, origin), PathOperations.Translate(shape.InnerShape, origin), new DisplayPaint(color), source);
        }
        else if (shape.StrokeWidth > 0 && !shape.OuterPath.IsEmpty)
        {
            if (!shape.IsEllipse && shape.OuterPath.RoundedRect is { } outer && HasCircularCorners(outer))
            {
                // The stroke of a rounded rectangle with circular corners (inset(), rect() or xywh()) is the ring of a border of
                // the width of the stroke, as the border of a box with border radii; the stroke of a circle() or an ellipse() is
                // the stroke of its path, as the stroke of an SVG circle (the backends approximate the curves of a ring and of a
                // stroke differently)
                var color4 = new Sides<DisplayColor>(color, color, color, color);
                BorderPainter.Paint(_builder, outer.Translate(origin), Uniform(shape.StrokeWidth), new Sides<BorderStyle>(BorderStyle.Solid, BorderStyle.Solid, BorderStyle.Solid, BorderStyle.Solid), color4, source, _devicePixelRatio);
            }
            else
            {
                _builder.Add(new DrawPathItem(PathOperations.Translate(shape.Shape, origin), DisplayPaint.ForStroke(color, shape.Stroke)) { Source = source });
            }
        }

        static bool HasCircularCorners(RoundedRect rounded)
            => IsCircular(rounded.Radii.TopLeft) && IsCircular(rounded.Radii.TopRight) && IsCircular(rounded.Radii.BottomRight) && IsCircular(rounded.Radii.BottomLeft);

        static bool IsCircular((double X, double Y) radius) => radius.X <= 0 || radius.Y <= 0 || Math.Abs(radius.X - radius.Y) < 1e-6;
    }

    /// <summary>Whether a rounded rectangle is an ellipse: the radii of its corners are half of its size.</summary>
    private static bool IsEllipse(RoundedRect rounded)
    {
        var (rect, radii) = (rounded.Rect, rounded.Radii);
        return IsHalf(radii.TopLeft.X, rect.Width) && IsHalf(radii.TopRight.X, rect.Width) && IsHalf(radii.BottomRight.X, rect.Width) && IsHalf(radii.BottomLeft.X, rect.Width)
            && IsHalf(radii.TopLeft.Y, rect.Height) && IsHalf(radii.TopRight.Y, rect.Height) && IsHalf(radii.BottomRight.Y, rect.Height) && IsHalf(radii.BottomLeft.Y, rect.Height);

        static bool IsHalf(double radius, double size) => Math.Abs((2 * radius) - size) < 1e-6;
    }

    /// <summary>
    /// Returns the bounds of the box decorations of a fragment that paint over what is below it (in the coordinates of the
    /// fragment), or null when it has none: its border box when it has a background or a border, or the bounds of its border
    /// shaped by <c>border-shape</c>, and the bounds of its outer shadows (the blur extends them by three standard
    /// deviations). They are the area of an occluder of IntersectionObserver.
    /// </summary>
    internal static PhysicalRect? GetDecorationBounds(BoxFragment fragment)
    {
        var style = fragment.Box.Style;
        var shape = BorderShapeGeometry.Get(fragment);
        var edge = shape is null ? fragment.BorderBoxRect : shape.GetBounds();
        PhysicalRect? bounds = null;
        var hasBorder = shape is { InnerShape: not null } || fragment.Border != default;
        if ((hasBorder || HasBackground(style)) && (shape is null || !edge.IsEmpty))
        {
            bounds = edge;
        }

        if (GetShadows(style, "box-shadow") is { } shadows)
        {
            foreach (var shadow in shadows)
            {
                if (shadow.Inset || shadow.Color.IsTransparent)
                    continue;

                var extent = shadow.Spread + (shadow.Blur * 1.5);
                var rect = new PhysicalRect(edge.X + shadow.X - extent, edge.Y + shadow.Y - extent, edge.Width + (2 * extent), edge.Height + (2 * extent));
                if (rect.Width > 0 && rect.Height > 0)
                {
                    bounds = bounds is { } current ? UnionBounds(current, rect) : rect;
                }
            }
        }

        return bounds;

        static PhysicalRect UnionBounds(PhysicalRect a, PhysicalRect b)
        {
            var left = Math.Min(a.Left, b.Left);
            var top = Math.Min(a.Top, b.Top);
            return new PhysicalRect(left, top, Math.Max(a.Right, b.Right) - left, Math.Max(a.Bottom, b.Bottom) - top);
        }
    }

    /// <summary>
    /// Paints the shadows of a box shaped by <c>border-shape</c> (https://drafts.csswg.org/css-borders-4/#border-shape-shadow-interaction):
    /// "An outer box-shadow is cast as if the shape defined by the outer path were opaque. An inner box-shadow is cast as if
    /// everything outside the shape defined by the inner path were opaque. [...] the shadow shape is expanded or contracted by
    /// the spread distance, blurred by the blur radius, and then clipped by the border-shape".
    /// </summary>
    private void PaintShapedBoxShadows(BoxFragment fragment, BorderShapeGeometry shape, List<Shadow> shadows, PhysicalOffset origin, bool inset)
    {
        var source = fragment.Box.Element;
        var edge = inset ? shape.InnerPath : shape.OuterPath;
        if (inset && edge.IsEmpty)
            return;

        var edgeBounds = edge.IsEmpty ? new PhysicalRect(origin, default) : edge.GetBounds().Translate(origin);

        // As for a box without shaped border (see PaintBoxShadows), when the background covers the outer path with an opaque color
        // (a shape without stroke inside of the border box: the background is clipped to the shape), the outer shadows are
        // clipped out one pixel inside of the path, where the background hides them: nothing shows through between the
        // antialiased edges of the shadow and of the background
        var knockout = edge;
        if (!inset && !edge.IsEmpty && shape.InnerShape is null && shape.StrokeWidth == 0 && HasOpaqueBorderBoxBackground(fragment)
            && Contains(new PhysicalRect(origin, fragment.Size), edgeBounds))
        {
            knockout = shape.GetOuterPath(-1);
        }

        // The work of the areas outside of the shape of all the shadows, so that many shadows of a complex shape do not repeat it
        var complementWork = 4 * PathOperations.MaxCombineWork;
        for (var i = shadows.Count - 1; i >= 0; i--)
        {
            var shadow = shadows[i];
            if (shadow.Inset != inset || shadow.Color.IsTransparent)
                continue;

            var paint = new DisplayPaint(shadow.Color) { BlurSigma = shadow.Blur / 2 };
            var extent = (shadow.Blur * 1.5) + Math.Abs(shadow.Spread) + Math.Abs(shadow.X) + Math.Abs(shadow.Y) + 1;
            var offset = origin + new PhysicalOffset(shadow.X, shadow.Y);
            if (!inset)
            {
                var caster = PathOperations.Translate(shape.GetOuterPath(shadow.Spread), offset);
                if (caster.IsEmpty)
                    continue;

                // The shadow is clipped out of the outer path
                _builder.Save();
                if (!knockout.IsEmpty)
                {
                    _builder.Add(new ClipPathItem(CreateComplement(Inflate(edgeBounds.Union(caster.GetBounds()), extent), PathOperations.Translate(knockout, origin), ref complementWork)));
                }

                FillPath(caster, paint, source);
                _builder.Restore();
            }
            else
            {
                // The area of the inner path outside of the hole: the inner path shrunk by the spread distance and offset
                _builder.Save();
                ClipToPath(PathOperations.Translate(edge, origin));
                var hole = PathOperations.Translate(shape.GetInnerPath(-shadow.Spread), offset);
                _builder.Add(new DrawPathItem(CreateComplement(Inflate(edgeBounds, extent), hole, ref complementWork), paint) { Source = source });
                _builder.Restore();
            }
        }
    }

    /// <summary>
    /// Paints the outline of a box shaped by <c>border-shape</c>: it follows the outer edge of the border, at the distance of
    /// <c>outline-offset</c>, as in Blink (css-ui-4 and css-borders-4 do not define the outline of a shaped box). The sides of
    /// a shape cannot be told apart, so the styles are painted along the whole shape:
    /// <list type="bullet">
    /// <item><c>solid</c> and <c>double</c>: one band, or two bands of a third of the width;</item>
    /// <item><c>inset</c> and <c>outset</c>: one band of the darker shade (<c>inset</c>) or of the lighter shade (<c>outset</c>) of the color;</item>
    /// <item><c>groove</c> and <c>ridge</c>: two bands of half the width, the outer one of the darker shade (<c>groove</c>) or
    /// of the lighter shade (<c>ridge</c>), the inner one of the other shade;</item>
    /// <item><c>dotted</c> and <c>dashed</c>: a dashed stroke along the middle of the outline, clipped to the outline. The
    /// dots are evenly spaced along the path from its start: the rightmost point of an ellipse, the bottom end of the left side
    /// of a rounded rectangle (the paths of Blink). The dashes of an ellipse or of a rounded rectangle are the ones of the
    /// outline of a box with border radii.</item>
    /// </list>
    /// The bands of an ellipse or of a rounded rectangle are the borders of a box with border radii.
    /// </summary>
    private void PaintShapedOutline(BoxFragment fragment, BorderShapeGeometry shape, PhysicalOffset origin, double width, double outlineOffset, BorderStyle lineStyle, DisplayColor color)
    {
        if (color.IsTransparent || lineStyle is BorderStyle.None or BorderStyle.Hidden)
            return;

        var source = fragment.Box.Element;
        if (lineStyle is BorderStyle.Double or BorderStyle.Dashed && shape.GetOuterPath(outlineOffset + width).RoundedRect is { } rounded)
        {
            // The double or dashed outline of a rounded rectangle is the one of a box with border radii
            BorderPainter.Paint(_builder, rounded.Translate(origin), Uniform(width), new Sides<BorderStyle>(lineStyle, lineStyle, lineStyle, lineStyle), new Sides<DisplayColor>(color, color, color, color), source, _devicePixelRatio);
            return;
        }

        switch (lineStyle)
        {
            case BorderStyle.Double when Math.Round(width / 3, MidpointRounding.AwayFromZero) >= 1:
            {
                var band = Math.Round(width / 3, MidpointRounding.AwayFromZero);
                PaintBand(outlineOffset + width, outlineOffset + width - band, color);
                PaintBand(outlineOffset + band, outlineOffset, color);
                break;
            }

            case BorderStyle.Dotted or BorderStyle.Dashed:
                PaintShapedDottedOrDashedOutline(shape, origin, width, outlineOffset, lineStyle, color, source);
                break;

            case BorderStyle.Inset or BorderStyle.Outset:
                PaintBand(outlineOffset + width, outlineOffset, BorderPainter.Shade(color, darker: lineStyle == BorderStyle.Inset));
                break;

            case BorderStyle.Groove or BorderStyle.Ridge:
            {
                var half = width / 2;
                var isGroove = lineStyle == BorderStyle.Groove;
                PaintBand(outlineOffset + width, outlineOffset + width - half, BorderPainter.Shade(color, darker: isGroove));
                PaintBand(outlineOffset + half, outlineOffset, BorderPainter.Shade(color, darker: !isGroove));
                break;
            }

            default:
                PaintBand(outlineOffset + width, outlineOffset, color);
                break;
        }

        void PaintBand(double outer, double inner, DisplayColor bandColor)
        {
            var outerPath = shape.GetOuterPath(outer);
            if (outerPath.IsEmpty || bandColor.IsTransparent)
                return;

            if (outerPath.RoundedRect is { } outerRect)
            {
                // The band of a rounded rectangle is the border of a box with border radii
                var colors = new Sides<DisplayColor>(bandColor, bandColor, bandColor, bandColor);
                BorderPainter.Paint(_builder, outerRect.Translate(origin), Uniform(outer - inner), new Sides<BorderStyle>(BorderStyle.Solid, BorderStyle.Solid, BorderStyle.Solid, BorderStyle.Solid), colors, source, _devicePixelRatio);
                return;
            }

            FillRing(PathOperations.Translate(outerPath, origin), PathOperations.Translate(shape.GetOuterPath(inner), origin), new DisplayPaint(bandColor), source);
        }
    }

    /// <summary>
    /// Paints a dotted or dashed outline of a box shaped by <c>border-shape</c>, as in Blink: the stroke of the path in the middle
    /// of the outline, with the dots or dashes of <see cref="BorderPainter.GetPathDashes"/> (their spacing depends on the length
    /// of the path), clipped to the outline.
    /// </summary>
    private void PaintShapedDottedOrDashedOutline(BorderShapeGeometry shape, PhysicalOffset origin, double width, double outlineOffset, BorderStyle lineStyle, DisplayColor color, Dom.Node? source)
    {
        var outer = PathOperations.Translate(shape.GetOuterPath(outlineOffset + width), origin);
        if (outer.IsEmpty)
            return;

        var inner = PathOperations.Translate(shape.GetOuterPath(outlineOffset), origin);
        var center = shape.GetOuterPath(outlineOffset + (width / 2));
        if (center.IsEmpty)
        {
            // A negative outline-offset shrinks the middle of the outline to nothing while its outer edge still has an area:
            // the outline is solid, as a dotted or dashed border too short for its dots
            FillRing(outer, inner, new DisplayPaint(color), source);
            return;
        }

        StrokeStyle stroke;
        if (center.RoundedRect is { Contour: null } rounded)
        {
            center = CreateRoundedRectStrokePath(rounded);
            stroke = BorderPainter.GetPathDashes(lineStyle, width, BorderPainter.GetPerimeter(rounded)) ?? new StrokeStyle(width);
        }
        else
        {
            stroke = lineStyle == BorderStyle.Dotted
                ? new StrokeStyle(width, LineCap.Round, LineJoin.Round, Dashes: [0, 2 * width])
                : new StrokeStyle(width, LineCap.Butt, LineJoin.Miter, shape.Stroke.MiterLimit, Dashes: [3 * width, 3 * width]);
        }

        // The stroke is clipped to the outline (the stroke of an odd width dashed outline is wider, as in Blink)
        _builder.Save();
        ClipToPath(outer);
        if (!inner.IsEmpty)
        {
            _builder.Add(new ClipPathItem(CreateComplement(Inflate(outer.GetBounds(), 1), inner)));
        }

        _builder.Add(new DrawPathItem(PathOperations.Translate(center, origin), DisplayPaint.ForStroke(color, stroke)) { Source = source });
        _builder.Restore();
    }

    /// <summary>
    /// Creates the path of a rounded rectangle that is stroked with dashes, clockwise from the start of the paths of Blink
    /// (Skia): the rightmost point of an ellipse, the bottom end of the left side of another rounded rectangle (the bottom left
    /// corner of a rectangle). <see cref="DisplayPath.RoundedRect"/> is not set: the stroke follows the path.
    /// </summary>
    internal static DisplayPath CreateRoundedRectStrokePath(RoundedRect rounded)
    {
        var rect = rounded.Rect;
        var (tl, tr, br, bl) = (rounded.Radii.TopLeft, rounded.Radii.TopRight, rounded.Radii.BottomRight, rounded.Radii.BottomLeft);

        // The ellipse starts at the start of its right side (its rightmost point), the other shapes at the start of their left
        // side; the segments are the sides and the corners, clockwise from the top side
        var (first, start) = IsEllipse(rounded)
            ?(2, new PhysicalOffset(rect.Right, rect.Top + tr.Y))
            : (6, new PhysicalOffset(rect.Left, rect.Bottom - bl.Y));
        var result = new DisplayPath();
        result.MoveTo(start.X, start.Y);
        for (var i = 0; i < 8; i++)
        {
            switch ((first + i) % 8)
            {
                case 0: result.LineTo(rect.Right - tr.X, rect.Top); break;
                case 1: result.QuarterEllipseTo(rect.Right - tr.X, rect.Top, rect.Right, rect.Top, rect.Right, rect.Top + tr.Y); break;
                case 2: result.LineTo(rect.Right, rect.Bottom - br.Y); break;
                case 3: result.QuarterEllipseTo(rect.Right, rect.Bottom - br.Y, rect.Right, rect.Bottom, rect.Right - br.X, rect.Bottom); break;
                case 4: result.LineTo(rect.Left + bl.X, rect.Bottom); break;
                case 5: result.QuarterEllipseTo(rect.Left + bl.X, rect.Bottom, rect.Left, rect.Bottom, rect.Left, rect.Bottom - bl.Y); break;
                case 6: result.LineTo(rect.Left, rect.Top + tl.Y); break;
                default: result.QuarterEllipseTo(rect.Left, rect.Top + tl.Y, rect.Left, rect.Top, rect.Left + tl.X, rect.Top); break;
            }
        }

        result.Close();
        return result;
    }

    /// <summary>
    /// Fills the area inside of a path and outside of another one: the outside of the inner path, clipped to the outer one (the
    /// curves of the outer path, and the ones of an inner rounded rectangle, are not flattened).
    /// </summary>
    private void FillRing(DisplayPath outer, DisplayPath inner, DisplayPaint paint, Dom.Node? source)
    {
        if (outer.IsEmpty)
            return;

        if (inner.IsEmpty)
        {
            FillPath(outer, paint, source);
            return;
        }

        if (outer.RoundedRect is { Contour: null } outerRect && inner.RoundedRect is { Contour: null } innerRect && Contains(outer, innerRect))
        {
            // The ring between two rounded rectangles (e.g. two circles), as the border of a box with border radii
            _builder.Add(new DrawRingItem(outerRect, innerRect, paint) { Source = source });
            return;
        }

        _builder.Save();
        ClipToPath(outer);
        _builder.Add(new DrawPathItem(CreateComplement(Inflate(outer.GetBounds(), 1), inner), paint) { Source = source });
        _builder.Restore();

        // Whether a rounded rectangle is inside of a path: the ends and the middle of the curves of its corners are
        static bool Contains(DisplayPath path, RoundedRect rounded)
        {
            const double Diagonal = 0.2928932188134524;
            var rect = rounded.Rect;
            var radii = rounded.Radii;
            ReadOnlySpan<PhysicalOffset> points =
            [
                new(rect.Left + radii.TopLeft.X, rect.Top), new(rect.Left, rect.Top + radii.TopLeft.Y), new(rect.Left + (radii.TopLeft.X * Diagonal), rect.Top + (radii.TopLeft.Y * Diagonal)),
                new(rect.Right - radii.TopRight.X, rect.Top), new(rect.Right, rect.Top + radii.TopRight.Y), new(rect.Right - (radii.TopRight.X * Diagonal), rect.Top + (radii.TopRight.Y * Diagonal)),
                new(rect.Right - radii.BottomRight.X, rect.Bottom), new(rect.Right, rect.Bottom - radii.BottomRight.Y), new(rect.Right - (radii.BottomRight.X * Diagonal), rect.Bottom - (radii.BottomRight.Y * Diagonal)),
                new(rect.Left + radii.BottomLeft.X, rect.Bottom), new(rect.Left, rect.Bottom - radii.BottomLeft.Y), new(rect.Left + (radii.BottomLeft.X * Diagonal), rect.Bottom - (radii.BottomLeft.Y * Diagonal)),
            ];
            foreach (var point in points)
            {
                if (!PathOperations.Contains(path, point))
                    return false;
            }

            return true;
        }
    }

    /// <summary>Intersects the clip with the area of a path (as a rounded rectangle when it is one).</summary>
    private void ClipToPath(DisplayPath path)
    {
        if (path.RoundedRect is { Contour: null } rounded)
        {
            _builder.Add(rounded.IsRect ? new ClipRectItem(rounded.Rect, AntiAlias: true) : new ClipRoundedRectItem(rounded));
        }
        else
        {
            _builder.Add(new ClipPathItem(path));
        }
    }

    /// <summary>Fills a path (as a rounded rectangle when it is one: the backends draw and blur them exactly).</summary>
    private void FillPath(DisplayPath path, DisplayPaint paint, Dom.Node? source)
    {
        if (path.RoundedRect is { Contour: null } rounded)
        {
            FillRoundedRect(rounded, paint, source);
        }
        else if (!path.IsEmpty)
        {
            _builder.Add(new DrawPathItem(path, paint) { Source = source });
        }
    }

    /// <summary>
    /// Creates a path that fills the area of <paramref name="bounds"/> outside of a path. When the edges of the path cross each
    /// other too many times to compute the difference, it is the rectangle and the path with the even-odd rule (the same area
    /// when the subpaths of the path do not overlap, as the paths of <see cref="PathOperations.Combine(DisplayPath, DisplayPath, PathOperation)"/>).
    /// </summary>
    private static DisplayPath CreateComplement(PhysicalRect bounds, DisplayPath path)
    {
        var work = PathOperations.MaxCombineWork;
        return CreateComplement(bounds, path, ref work);
    }

    /// <summary>
    /// Same as <see cref="CreateComplement(PhysicalRect, DisplayPath)"/>, within the work left in <paramref name="remainingWork"/>
    /// (shared by the shadows of a box, see <see cref="PathOperations.Combine(DisplayPath, DisplayPath, PathOperation)"/>).
    /// </summary>
    private static DisplayPath CreateComplement(PhysicalRect bounds, DisplayPath path, ref long remainingWork)
    {
        if (path.RoundedRect is { } rounded)
            return DisplayPath.CreateComplement(bounds, rounded);

        var area = new DisplayPath();
        area.AddRect(bounds);
        if (path.IsEmpty)
            return area;

        var work = Math.Min(PathOperations.MaxCombineWork, remainingWork);
        var initialWork = work;
        if (work > 0 && PathOperations.Combine(area, path, PathOperation.Difference, ref work) is { } difference)
        {
            remainingWork -= initialWork - work;
            return difference;
        }

        // The next ones are not tried
        remainingWork = 0;
        area.FillRule = FillRule.EvenOdd;
        area.AddPath(path);
        return area;
    }
}
