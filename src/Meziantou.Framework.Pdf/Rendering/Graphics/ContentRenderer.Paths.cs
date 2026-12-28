using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Pdf.Rendering.Graphics;

internal sealed partial class ContentRenderer
{
    // The segments of a path
    private const int MaxPathSegments = 1 << 20;

    // The largest magnitude of a coordinate the canvas draws
    internal const double MaxCoordinate = 1 << 24;

    private VectorPathBuilder? _path;
    private int _pathSegments;

    // The rectangles of the path without width or without height, which its area does not have
    private List<RectangleD>? _thinRectangles;
    private bool _hasCurrentPoint;
    private double _currentX;
    private double _currentY;
    private double _startX;
    private double _startY;
    private FillRule? _pendingClip;
    private PathCombiner.WorkBudget? _combineBudget;

    /// <summary>Gets or initializes the paths that a glyph procedure of a Type 3 font paints in a text clipping mode: they are added to it instead of being painted.</summary>
    public List<VectorPath>? ClipCollector { get; init; }

    private void MoveTo(double x, double y)
    {
        CheckPoint(x, y);
        _path ??= new VectorPathBuilder();
        ChargeSegment();
        _path.MoveTo(x, y);
        (_currentX, _currentY, _startX, _startY) = (x, y, x, y);
        _hasCurrentPoint = true;
    }

    private void LineTo(double x, double y)
    {
        if (!_hasCurrentPoint)
        {
            // A segment without current point starts a subpath (as viewers do)
            MoveTo(x, y);
            return;
        }

        CheckPoint(x, y);
        ChargeSegment();
        _path!.LineTo(x, y);
        (_currentX, _currentY) = (x, y);
    }

    private void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        CheckPoint(x1, y1);
        CheckPoint(x2, y2);
        CheckPoint(x3, y3);
        if (!_hasCurrentPoint)
        {
            MoveTo(x1, y1);
        }

        ChargeSegment();
        _path!.CubicBezierTo(x1, y1, x2, y2, x3, y3);
        (_currentX, _currentY) = (x3, y3);
    }

    private void ClosePath()
    {
        if (!_hasCurrentPoint)
            return;

        _path!.Close();
        (_currentX, _currentY) = (_startX, _startY);
    }

    private void Rectangle(double x, double y, double width, double height)
    {
        MoveTo(x, y);
        LineTo(x + width, y);
        LineTo(x + width, y + height);
        LineTo(x, y + height);
        ClosePath();
        if ((width == 0) != (height == 0))
        {
            _thinRectangles ??= [];
            _thinRectangles.Add(new RectangleD(Math.Min(x, x + width), Math.Min(y, y + height), Math.Abs(width), Math.Abs(height)));
        }
    }

    /// <summary>Creates the path of a rectangle of user space; <see langword="null"/> for a rectangle beyond the coordinates the canvas draws.</summary>
    internal static VectorPath? CreateRectanglePath(PdfRectangle rectangle)
    {
        if (!(Math.Abs(rectangle.Left) <= MaxCoordinate && Math.Abs(rectangle.Right) <= MaxCoordinate && Math.Abs(rectangle.Bottom) <= MaxCoordinate && Math.Abs(rectangle.Top) <= MaxCoordinate))
            return null;

        return new VectorPathBuilder().MoveTo(rectangle.Left, rectangle.Bottom).LineTo(rectangle.Right, rectangle.Bottom).LineTo(rectangle.Right, rectangle.Top).LineTo(rectangle.Left, rectangle.Top).Close().Build();
    }

    /// <summary>Rejects a point beyond the coordinates the canvas draws: the operator that adds it is skipped.</summary>
    private static void CheckPoint(double x, double y)
    {
        // Written so that a value that is not a number is rejected too
        if (!(Math.Abs(x) <= MaxCoordinate && Math.Abs(y) <= MaxCoordinate))
            throw new InvalidPdfContentException("A point of the path is beyond the coordinates that can be drawn");
    }

    private void ChargeSegment()
    {
        if (++_pathSegments > MaxPathSegments)
            throw new PdfResourceLimitException("A path has too many segments");
    }

    /// <summary>Paints the current path, then makes it the clipping path when <c>W</c> came before, and ends it.</summary>
    private void PaintPath(DrawingCanvas canvas, FillRule? fill, bool stroke)
    {
        var builder = _path;
        var clip = _pendingClip;
        var thinRectangles = _thinRectangles;
        _path = null;
        _thinRectangles = null;
        _pathSegments = 0;
        _hasCurrentPoint = false;
        _pendingClip = null;
        if (builder is null)
            return;

        var path = builder.Build();
        if (ClipCollector is not null)
        {
            // The glyph of a Type 3 font in a clipping mode: what it paints is the glyph
            if ((fill is not null || stroke) && !path.IsEmpty && TryGetDeviceTransform(_state.Ctm, out var glyphTransform) && TransformPath(path, glyphTransform) is { } glyphPath)
            {
                ClipCollector.Add(glyphPath);
            }

            return;
        }

        if (path.IsEmpty || !_optionalContent.IsVisible && clip is null)
            return;

        if (_optionalContent.IsVisible)
        {
            if (fill is { } rule && stroke)
            {
                FillAndStrokeUserPath(canvas, path, rule);
            }
            else if (fill is { } fillRule)
            {
                FillUserPath(canvas, path, fillRule);
                if (thinRectangles is not null)
                {
                    FillThinRectangles(canvas, thinRectangles);
                }
            }
            else if (stroke)
            {
                StrokeUserPath(canvas, path);
            }
        }

        if (clip is { } clipRule)
        {
            AddClip(ToDeviceClip(path), clipRule);
        }
    }

    /// <summary>
    /// Transforms a clipping path to device space. A path that cannot be transformed still clips, conservatively: a
    /// matrix that is degenerate or not finite collapses the region to nothing, and a path the matrix takes beyond the
    /// coordinates the canvas draws clips to its bounding box on the device.
    /// </summary>
    private VectorPath ToDeviceClip(VectorPath path)
    {
        if (!TryGetDeviceTransform(_state.Ctm, out var transform))
            return EmptyPath;

        if (TransformPath(path, transform) is { } devicePath)
            return devicePath;

        var bounds = path.Bounds;
        var matrix = _state.Ctm;
        var corners = new[] { matrix.Transform(bounds.X, bounds.Y), matrix.Transform(bounds.X + bounds.Width, bounds.Y), matrix.Transform(bounds.X, bounds.Y + bounds.Height), matrix.Transform(bounds.X + bounds.Width, bounds.Y + bounds.Height) };
        var left = Math.Max(-1, corners.Min(point => point.X));
        var top = Math.Max(-1, corners.Min(point => point.Y));
        var right = Math.Min(DeviceSize.Width + 1, corners.Max(point => point.X));
        var bottom = Math.Min(DeviceSize.Height + 1, corners.Max(point => point.Y));
        if (!(right > left && bottom > top))
            return EmptyPath;

        return CreateDeviceRectangle(left, top, right, bottom);
    }

    private static VectorPath CreateDeviceRectangle(double left, double top, double right, double bottom) => new VectorPathBuilder().MoveTo(left, top).LineTo(right, top).LineTo(right, bottom).LineTo(left, bottom).Close().Build();

    private static VectorPath EmptyPath => new VectorPathBuilder().Build();

    /// <summary>Intersects the clipping region with a path in device space (8.5.4).</summary>
    private void AddClip(VectorPath devicePath, FillRule fillRule)
    {
        var previous = _state.Clip;
        var clip = new ClipPath(devicePath, fillRule, previous);
        if (clip.Rectangle is { } rectangle && TryAddClipRectangle(devicePath, rectangle, previous))
            return;

        if (previous is not null && previous.Depth >= MaxClipDepth)
        {
            // Too many nested clips: the new path is intersected with the innermost one. Paths whose boxes do not overlap
            // have nothing in common, nor has a path and the empty one an earlier intersection left: the intersection is
            // empty without combining them, which costs up to the square of the number of segments of the new path
            if (!previous.Path.Bounds.IntersectsWith(devicePath.Bounds))
            {
                _state.Clip = new ClipPath(EmptyPath, FillRule.NonZero, previous.Previous);
                return;
            }

            try
            {
                // The work of the intersection is charged to the page: it grows with the square of the segments, and the
                // innermost path collects the segments of every path intersected with it
                _combineBudget ??= new PathCombiner.WorkBudget(_cache.Charge);
                var merged = PathCombiner.Combine(previous.Path, devicePath, PathCombineMode.Intersect, previous.FillRule, fillRule, _combineBudget, CancellationToken.None);
                _state.Clip = new ClipPath(merged, FillRule.NonZero, previous.Previous);
                return;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
            }
        }

        _state.Clip = clip;
    }

    /// <summary>
    /// Intersects the clipping region with a rectangle whose sides are those of the device without a clipping path more:
    /// each path is applied to each drawing, and the rectangles of a page, of a frame and of a cell are often nested. The
    /// rectangle is intersected with the innermost clipping path when it is one too, and does nothing when the device is
    /// inside it. Returns <see langword="false"/> when it is a clipping path of its own.
    /// </summary>
    private bool TryAddClipRectangle(VectorPath devicePath, RectangleD rectangle, ClipPath? previous)
    {
        if (previous is null)
            return Contains(rectangle, new RectangleD(0, 0, DeviceSize.Width, DeviceSize.Height));

        if (previous.Rectangle is not { } innermost)
            return false;

        if (Contains(rectangle, innermost))
            return true;

        var path = devicePath;
        if (!Contains(innermost, rectangle))
        {
            var (left, top) = (Math.Max(innermost.Left, rectangle.Left), Math.Max(innermost.Top, rectangle.Top));
            var (right, bottom) = (Math.Min(innermost.Right, rectangle.Right), Math.Min(innermost.Bottom, rectangle.Bottom));
            path = right > left && bottom > top ? CreateDeviceRectangle(left, top, right, bottom) : EmptyPath;
        }

        _state.Clip = new ClipPath(path, FillRule.NonZero, previous.Previous);
        return true;
    }

    private static bool Contains(RectangleD outer, RectangleD inner) => outer.Left <= inner.Left && outer.Top <= inner.Top && outer.Right >= inner.Right && outer.Bottom >= inner.Bottom;

    private void FillUserPath(DrawingCanvas canvas, VectorPath path, FillRule fillRule)
    {
        if (!TryGetDeviceTransform(_state.Ctm, out var transform))
            return;

        _cache.Charge(path.Bounds.Width > 0 ? 4 : 1);
        if (TransformPath(path, transform) is not { } devicePath)
            return;

        Paint(canvas, stroke: false, (Path: devicePath, FillRule: fillRule), static (target, brush, fill) => target.Fill(brush, fill.Path, fill.FillRule), devicePath.Bounds);
    }

    /// <summary>
    /// Fills the rectangles that have no width or no height. A shape paints all the pixels it touches, so that it never
    /// disappears (10.7.4): applications draw the rules of tables this way. They are one pixel thick.
    /// </summary>
    private void FillThinRectangles(DrawingCanvas canvas, List<RectangleD> rectangles)
    {
        if (!TryGetDeviceTransform(_state.Ctm, out var transform))
            return;

        var builder = new VectorPathBuilder();
        var isEmpty = true;
        foreach (var rectangle in rectangles)
        {
            _cache.Charge(4);
            var start = transform.Transform(new PointD(rectangle.Left, rectangle.Top));
            var end = transform.Transform(new PointD(rectangle.Right, rectangle.Bottom));
            var (dx, dy) = (end.X - start.X, end.Y - start.Y);
            var length = double.Hypot(dx, dy);
            if (!(length > 0) || !IsDrawable(start) || !IsDrawable(end))
                continue;

            // The row or the column of pixels that a horizontal or a vertical line is in; the pixels around another line
            var (offsetX, offsetY) = (-dy / length / 2, dx / length / 2);
            if (Math.Abs(dy) < 1e-6)
            {
                start = new PointD(start.X, Math.Floor(start.Y) + 0.5);
                end = new PointD(end.X, start.Y);
            }
            else if (Math.Abs(dx) < 1e-6)
            {
                start = new PointD(Math.Floor(start.X) + 0.5, start.Y);
                end = new PointD(start.X, end.Y);
            }

            builder.MoveTo(start.X + offsetX, start.Y + offsetY).LineTo(end.X + offsetX, end.Y + offsetY).LineTo(end.X - offsetX, end.Y - offsetY).LineTo(start.X - offsetX, start.Y - offsetY).Close();
            isEmpty = false;
        }

        if (isEmpty)
            return;

        var path = builder.Build();
        Paint(canvas, stroke: false, path, static (target, brush, fill) => target.Fill(brush, fill, FillRule.NonZero), path.Bounds);

        static bool IsDrawable(PointD point) => Math.Abs(point.X) < MaxCoordinate && Math.Abs(point.Y) < MaxCoordinate;
    }

    // Apart from PaintPath, whose other operators then allocate no closure
    private void FillAndStrokeUserPath(DrawingCanvas canvas, VectorPath path, FillRule fillRule) => PaintFillAndStroke(canvas, path, target =>
    {
        FillUserPath(target, path, fillRule);
        StrokeUserPath(target, path);
    });

    private void StrokeUserPath(DrawingCanvas canvas, VectorPath path)
    {
        if (!TryGetDeviceTransform(_state.Ctm, out var transform) || TransformPath(path, transform) is not { } devicePath)
            return;

        // The path and the pen are in user space, or in the space of the pen of a thin line
        var pen = CreatePen(_state.LineWidth, transform, scalesWithTransform: true);
        if (TryGetThinPenSpace(transform, out var space, out _) && space.TryInvert(out var inverse) && TransformPath(devicePath, inverse) is { } penPath)
        {
            pen = CreatePen(1, space, scalesWithTransform: true);
            path = penPath;
        }
        else
        {
            space = transform;
            if (_state.DashArray.Length > 0 && !PaintsNothing)
            {
                ChargeDashes(path, transform, GetStrokeMargin(transform));
            }
        }

        Paint(
            canvas,
            stroke: true,
            (target, brush) =>
            {
                if (ToUserSpace(brush, space) is { } userBrush)
                {
                    target.Transform(space, c => c.Stroke(pen(userBrush), path));
                }
            },
            devicePath.Bounds,
            GetStrokeMargin(transform));
    }

    /// <summary>Gets the pixels a line paints around its path: its half width in device space, as far as the miters of its joins and the squares of its caps go.</summary>
    private double GetStrokeMargin(AffineTransform transform)
    {
        if (!TryGetThinPenSpace(transform, out _, out var width))
        {
            width = Math.Max(GetPenWidth(_state.LineWidth, transform) * (Math.Abs(transform.M11) + Math.Abs(transform.M12) + Math.Abs(transform.M21) + Math.Abs(transform.M22)), 1);
        }

        var margin = width / 2 * Math.Max(_state.LineJoin == LineJoin.Miter ? _state.MiterLimit : 1, 1.5);

        // The numbers of a content can give an infinite margin. The path and the device are within MaxCoordinate: beyond
        // twice this distance, the margin has the whole device
        return margin <= 2 * MaxCoordinate ? margin : 2 * MaxCoordinate;
    }

    /// <summary>
    /// Converts a brush in device space to one that a canvas transformed to user space paints at the same place: the canvas
    /// applies its transform to the brushes too. Returns <see langword="null"/> when the transform cannot be inverted.
    /// </summary>
    private static Brush? ToUserSpace(Brush brush, AffineTransform transform)
    {
        if (brush is not ImageBrush image)
            return brush;

        try
        {
            return transform.TryInvert(out var inverse)
                ? new ImageBrush(image.Source) { Transform = image.Transform.Then(inverse), WrapModeX = image.WrapModeX, WrapModeY = image.WrapModeY, Sampling = image.Sampling, Opacity = image.Opacity, BlendMode = image.BlendMode }
                : null;
        }
        catch (ArgumentException)
        {
            // The composition is beyond the values of a transform
            return null;
        }
    }

    /// <summary>Transforms a path to device space; <see langword="null"/> for a path that the transform takes beyond the coordinates the canvas draws (2^24), which is not drawn.</summary>
    internal static VectorPath? TransformPath(VectorPath path, AffineTransform transform)
    {
        try
        {
            return path.Transform(transform);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Gets the space of the pen of a line thinner than a pixel, when the matrix does not scale the axes equally and makes an
    /// ellipse of the pen: a pen of user space as wide as a pixel in the mean would be many pixels wide in one direction. The
    /// ellipse is one pixel wide in this direction, or the width of the line, and thinner than a pixel in the other one,
    /// which antialiasing shows. A line of width 0 is one pixel wide in all the directions (8.4.3.2). A pen of width 1 in the
    /// space is the ellipse in device space.
    /// </summary>
    /// <param name="transform">The transform from user space to device space.</param>
    /// <param name="space">The transform from the space of the pen to device space.</param>
    /// <param name="width">The largest width of the line, in pixels.</param>
    /// <returns><see langword="false"/> when the pen of user space is right: the line is wide enough, the axes have the same scale, or the line is dashed, as the dashes are measured in user space.</returns>
    private bool TryGetThinPenSpace(AffineTransform transform, out AffineTransform space, out double width)
    {
        space = default;
        width = 0;
        if (_state.DashArray.Length > 0)
            return false;

        // The axes of the ellipse that the unit circle becomes, and their half lengths
        var xx = (transform.M11 * transform.M11) + (transform.M21 * transform.M21);
        var yy = (transform.M12 * transform.M12) + (transform.M22 * transform.M22);
        var xy = (transform.M11 * transform.M12) + (transform.M21 * transform.M22);
        var large = Math.Sqrt(((xx + yy) / 2) + double.Hypot((xx - yy) / 2, xy));
        var small = Math.Abs(transform.Determinant) / large;
        if (!double.IsFinite(large) || !(large > small * 1.001) || _state.LineWidth * Math.Sqrt(large * small) >= 1)
            return false;

        width = Math.Clamp(_state.LineWidth * large, 1, MaxCoordinate);
        var smallWidth = _state.LineWidth > 0 ? Math.Max(_state.LineWidth * small, Math.Sqrt(small / large)) : 1;
        var (sin, cos) = Math.SinCos(Math.Atan2(2 * xy, xx - yy) / 2);
        space = new AffineTransform(width * cos, width * sin, -smallWidth * sin, smallWidth * cos, 0, 0);
        return true;
    }

    /// <summary>Gets the width of the pen of a line, in user space: a width of 0 is the thinnest line the device can draw, one pixel (8.4.3.2) for the mean scale of the axes; a width beyond the coordinates the canvas draws (2^24) is drawn as wide as they go.</summary>
    private static double GetPenWidth(double width, AffineTransform transform)
    {
        var scale = (double.Hypot(transform.M11, transform.M12) + double.Hypot(transform.M21, transform.M22)) / 2;
        var minimum = scale > 0 ? 1 / scale : 1;
        return Math.Min(Math.Max(width, minimum), MaxCoordinate);
    }

    /// <summary>Creates the pen of the current line parameters.</summary>
    private Func<Brush, Pen> CreatePen(double width, AffineTransform transform, bool scalesWithTransform)
    {
        var scale = Math.Sqrt(Math.Abs(transform.Determinant));
        var penWidth = GetPenWidth(width, transform);
        var dashes = _state.DashArray;

        // The pen measures the dashes in the units of the path, and uses a pattern of an odd number of lengths twice. A pattern
        // too short for the pen or for the device is drawn as a solid line
        var dashLength = dashes.Sum() * (dashes.Length % 2 == 0 ? 1 : 2);
        var hasDashes = dashes.Length > 0 && dashLength >= 1.0 / 1024 && dashLength * scale > 1.0 / 1024 && dashes.All(value => value <= 16_777_216 && double.IsFinite(value));
        var cap = _state.LineCap;
        var join = _state.LineJoin;

        // The largest limit of a pen: a content can set any number
        var miterLimit = Math.Min(_state.MiterLimit, 1048576);
        var phase = double.IsFinite(_state.DashPhase) ? _state.DashPhase : 0;
        return brush => hasDashes
            ? new Pen(brush, penWidth) { LineCap = cap, LineJoin = join, MiterLimit = miterLimit, ScalesWithTransform = scalesWithTransform, DashPattern = dashes, DashOffset = phase }
            : new Pen(brush, penWidth) { LineCap = cap, LineJoin = join, MiterLimit = miterLimit, ScalesWithTransform = scalesWithTransform };
    }

    /// <summary>Gets the transform of the canvas for a matrix to device space; <see langword="false"/> for a matrix that does not paint (not finite, or degenerate).</summary>
    internal static bool TryGetDeviceTransform(PdfMatrix matrix, out AffineTransform transform)
    {
        transform = default;
        if (!double.IsFinite(matrix.A) || !double.IsFinite(matrix.B) || !double.IsFinite(matrix.C) || !double.IsFinite(matrix.D) || !double.IsFinite(matrix.E) || !double.IsFinite(matrix.F))
            return false;

        var determinant = (matrix.A * matrix.D) - (matrix.B * matrix.C);
        if (Math.Abs(determinant) < 1e-12 || Math.Abs(matrix.E) > 1e9 || Math.Abs(matrix.F) > 1e9)
            return false;

        transform = new AffineTransform(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F);
        return true;
    }
}
