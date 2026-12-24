using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Drawing;

/// <summary>
/// An immutable sequence of contours made of straight segments, Bézier curves and arcs of ellipses, built with a <see cref="VectorPathBuilder"/>
/// and drawn with <see cref="DrawingCanvas.Fill(Brush, VectorPath, FillRule)"/> or <see cref="DrawingCanvas.Stroke(Pen, VectorPath)"/>.
/// </summary>
/// <remarks>
/// A path is thread-safe and independent of any image: create it once and draw it as many times as needed. Coordinates
/// are canvas coordinates (see <see cref="PointD"/>).
/// </remarks>
public sealed class VectorPath
{
    private readonly PathCommand[] _commands;
    private readonly double[] _points;

    internal VectorPath(PathCommand[] commands, double[] points, RectangleD bounds)
    {
        _commands = commands;
        _points = points;
        Bounds = bounds;
    }

    /// <summary>Gets a value indicating whether the path has no element.</summary>
    public bool IsEmpty => _commands.Length == 0;

    /// <summary>
    /// Gets the smallest rectangle containing every point and control point of the path (a curve lies inside the box of
    /// its control points; the control point of an arc of a quarter turn at most is where the tangents at its ends
    /// meet). It does not account for the width of a stroke. Empty for an empty path.
    /// </summary>
    public RectangleD Bounds { get; }

    /// <summary>Creates the path every point of this one becomes when a transformation is applied to it.</summary>
    /// <remarks>
    /// The result is exact: curves are transformed as curves, and an ellipse stays an ellipse, whatever the
    /// transformation. Flattening happens when the result is drawn, so a path that is enlarged stays smooth.
    /// </remarks>
    /// <param name="transform">The transformation.</param>
    /// <returns>The transformed path; this instance when the transformation is the identity.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The magnitude of a coordinate of the result exceeds 16777216.</exception>
    public VectorPath Transform(AffineTransform transform)
    {
        if (transform.IsIdentity || IsEmpty)
            return this;

        // An ellipse keeps its compact form when its axes stay horizontal and vertical and it is not mirrored; otherwise
        // it becomes its center and two half-diameters, two more coordinates. The paths are immutable, so the result
        // shares the commands unless an ellipse changes its form: the renderers transform every path they paint.
        var keepsEllipses = transform.M12 == 0 && transform.M21 == 0 && transform.M11 > 0 && transform.M22 > 0;
        var commands = _commands;
        var source = _points;
        var length = source.Length;
        var ellipses = 0;
        var hasConics = false;
        foreach (var command in commands)
        {
            if (command >= PathCommand.Ellipse)
            {
                hasConics = true;
                if (command == PathCommand.Ellipse)
                {
                    ellipses++;
                }
            }
        }

        // Segments and Bézier curves only (the outlines of glyphs): every coordinate is a point
        if (!hasConics && source.Length > 0)
            return TransformPoints(commands, source, transform);

        if (!keepsEllipses && ellipses > 0)
        {
            commands = [.. commands];
            length += 2 * ellipses;
        }

        var result = new double[length];
        var index = 0;
        var output = 0;
        for (var i = 0; i < commands.Length; i++)
        {
            switch (commands[i])
            {
                case PathCommand.MoveTo or PathCommand.LineTo:
                    AddPoint(result, ref output, transform, source[index], source[index + 1]);
                    index += 2;
                    break;

                case PathCommand.QuadraticTo:
                    AddPoint(result, ref output, transform, source[index], source[index + 1]);
                    AddPoint(result, ref output, transform, source[index + 2], source[index + 3]);
                    index += 4;
                    break;

                case PathCommand.CubicTo:
                    AddPoint(result, ref output, transform, source[index], source[index + 1]);
                    AddPoint(result, ref output, transform, source[index + 2], source[index + 3]);
                    AddPoint(result, ref output, transform, source[index + 4], source[index + 5]);
                    index += 6;
                    break;

                case PathCommand.Ellipse:
                    AddPoint(result, ref output, transform, source[index], source[index + 1]);
                    if (keepsEllipses)
                    {
                        result[output++] = transform.M11 * source[index + 2];
                        result[output++] = transform.M22 * source[index + 3];
                    }
                    else
                    {
                        // The commands are a copy: the path has an ellipse
                        commands[i] = PathCommand.EllipseAxes;
                        AddVector(result, ref output, transform, source[index + 2], 0);
                        AddVector(result, ref output, transform, 0, source[index + 3]);
                    }

                    index += 4;
                    break;

                case PathCommand.EllipseAxes:
                    AddPoint(result, ref output, transform, source[index], source[index + 1]);
                    AddVector(result, ref output, transform, source[index + 2], source[index + 3]);
                    AddVector(result, ref output, transform, source[index + 4], source[index + 5]);
                    index += 6;
                    break;

                case PathCommand.Arc or PathCommand.ArcContinuation:
                    // The unit vectors of the ends of the arc are those of the circle the ellipse is the image of
                    AddPoint(result, ref output, transform, source[index], source[index + 1]);
                    AddVector(result, ref output, transform, source[index + 2], source[index + 3]);
                    AddVector(result, ref output, transform, source[index + 4], source[index + 5]);
                    result[output++] = source[index + 6];
                    result[output++] = source[index + 7];
                    result[output++] = source[index + 8];
                    result[output++] = source[index + 9];
                    AddPoint(result, ref output, transform, source[index + 10], source[index + 11]);
                    index += ArcPiece.CoordinateCount;
                    break;
            }
        }

        foreach (var value in result)
        {
            // Written so that a value that is not a number is rejected too
            if (!(Math.Abs(value) <= DrawingGuard.MaxCoordinate))
                throw new ArgumentOutOfRangeException(nameof(transform), "The magnitude of a coordinate of the transformed path exceeds 16777216.");
        }

        return new VectorPath(commands, result, ComputeBounds(commands, result));

        // The points transformed in one pass, which also gives the bounds as ComputeBounds does (the same operations in the
        // same order) and checks the coordinates: a value that is not a number makes the bounds not numbers, and the
        // largest magnitudes are those of the bounds
        static VectorPath TransformPoints(PathCommand[] commands, double[] source, AffineTransform transform)
        {
            var result = new double[source.Length];
            var minX = double.PositiveInfinity;
            var minY = double.PositiveInfinity;
            var maxX = double.NegativeInfinity;
            var maxY = double.NegativeInfinity;
            for (var i = 0; i + 1 < source.Length; i += 2)
            {
                var x = transform.TransformX(source[i], source[i + 1]);
                var y = transform.TransformY(source[i], source[i + 1]);
                result[i] = x;
                result[i + 1] = y;
                minX = Math.Min(minX, x - 0d);
                minY = Math.Min(minY, y - 0d);
                maxX = Math.Max(maxX, x + 0d);
                maxY = Math.Max(maxY, y + 0d);
            }

            if (!(Math.Abs(minX) <= DrawingGuard.MaxCoordinate) || !(Math.Abs(maxX) <= DrawingGuard.MaxCoordinate) || !(Math.Abs(minY) <= DrawingGuard.MaxCoordinate) || !(Math.Abs(maxY) <= DrawingGuard.MaxCoordinate))
                throw new ArgumentOutOfRangeException(nameof(transform), "The magnitude of a coordinate of the transformed path exceeds 16777216.");

            return new VectorPath(commands, result, RectangleD.FromLTRB(minX, minY, maxX, maxY));
        }

        static void AddPoint(double[] points, ref int output, AffineTransform transform, double x, double y)
        {
            points[output++] = transform.TransformX(x, y);
            points[output++] = transform.TransformY(x, y);
        }

        static void AddVector(double[] points, ref int output, AffineTransform transform, double x, double y)
        {
            points[output++] = (transform.M11 * x) + (transform.M21 * y);
            points[output++] = (transform.M12 * x) + (transform.M22 * y);
        }
    }

    /// <summary>Gets an estimate of the bytes the path holds: its coordinates and its commands.</summary>
    internal long EstimatedBytes => 64 + (8L * _points.Length) + _commands.Length;

    /// <summary>
    /// Checks that the points of a path of segments and Bézier curves stay within the coordinate limits once
    /// transformed, as <see cref="Transform"/> checks them, without building the result.
    /// </summary>
    /// <returns><see langword="false"/> when the path has an ellipse or an arc: <see cref="Transform"/> checks it.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The magnitude of a coordinate of the transformed path exceeds 16777216.</exception>
    internal bool TryValidateTransform(AffineTransform transform)
    {
        foreach (var command in _commands)
        {
            if (command >= PathCommand.Ellipse)
                return false;
        }

        var source = _points;
        for (var i = 0; i + 1 < source.Length; i += 2)
        {
            var x = transform.TransformX(source[i], source[i + 1]);
            var y = transform.TransformY(source[i], source[i + 1]);
            if (!(Math.Abs(x) <= DrawingGuard.MaxCoordinate) || !(Math.Abs(y) <= DrawingGuard.MaxCoordinate))
                throw new ArgumentOutOfRangeException(nameof(transform), "The magnitude of a coordinate of the transformed path exceeds 16777216.");
        }

        return true;
    }

    /// <summary>Gets a value indicating whether a point is inside the path: whether a fill of the path paints it.</summary>
    /// <remarks>
    /// The path is the one that is drawn: its curves are their chords, within 1/16 of a pixel of the curve, and an open
    /// contour is closed by a straight segment. A point on the outline itself may be reported either way.
    /// </remarks>
    /// <param name="point">The point.</param>
    /// <param name="fillRule">The rule deciding what is inside when contours overlap.</param>
    /// <returns><see langword="true"/> if the point is inside; <see langword="false"/> for a point that is not a finite position.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fillRule"/> is not a defined <see cref="FillRule"/>.</exception>
    public bool Contains(PointD point, FillRule fillRule = FillRule.NonZero)
    {
        if (fillRule is not (FillRule.NonZero or FillRule.EvenOdd))
            throw new ArgumentOutOfRangeException(nameof(fillRule), fillRule, "The fill rule is not valid.");

        // Written so that a coordinate that is not a number is outside
        var bounds = Bounds;
        if (!(point.X >= bounds.Left && point.X <= bounds.Right && point.Y >= bounds.Top && point.Y <= bounds.Bottom))
            return false;

        var sink = new WindingSink(point.X, point.Y);
        PathFlattener.Flatten(this, sink);
        return fillRule == FillRule.EvenOdd ? (sink.Winding & 1) != 0 : sink.Winding != 0;
    }

    /// <summary>Gets the length of the path: the sum of the lengths of its contours.</summary>
    /// <remarks>
    /// The path is measured as it is drawn: by the chords of its curves, within 1/16 of a pixel of the curve. A closed
    /// contour includes its closing segment; the gap between two contours is not counted. Each call walks the whole path:
    /// <see cref="VectorPathMeasure"/> walks it once for many questions.
    /// </remarks>
    /// <returns>The length, in pixels.</returns>
    public double GetLength()
    {
        if (IsEmpty)
            return 0;

        var sink = new DistanceSink(double.NaN);
        PathFlattener.Flatten(this, sink);
        return sink.Length;
    }

    /// <summary>Finds the point at a distance from the start of the path, and the direction of the path there.</summary>
    /// <remarks>
    /// The distance is measured as <see cref="GetLength"/> measures the path: the contours follow each other, without
    /// the gap between them. A distance before the start gives the first point, a distance beyond the end the last
    /// one. At a corner, the direction is the one of the segment that starts there. Each call walks the path from its
    /// start: <see cref="VectorPathMeasure"/> walks it once for many distances.
    /// </remarks>
    /// <param name="distance">The distance from the start of the path, in pixels.</param>
    /// <param name="point">The point of the path at that distance.</param>
    /// <param name="tangent">The direction of the path at that point, as a vector of length 1.</param>
    /// <returns><see langword="false"/> when the path has no length: there is no point to find, and no direction.</returns>
    /// <exception cref="ArgumentException"><paramref name="distance"/> is not a number.</exception>
    public bool TryGetPointAtDistance(double distance, out PointD point, out PointD tangent)
    {
        if (double.IsNaN(distance))
            throw new ArgumentException("The distance must be a number.", nameof(distance));

        if (!IsEmpty)
        {
            var sink = new DistanceSink(distance);
            PathFlattener.Flatten(this, sink);
            if (sink.IsFound)
            {
                point = new PointD(sink.PointX, sink.PointY);
                tangent = new PointD(sink.DirectionX, sink.DirectionY);
                return true;
            }
        }

        point = default;
        tangent = default;
        return false;
    }

    /// <summary>
    /// Gets the smallest rectangle containing the path itself: unlike <see cref="Bounds"/>, a curve counts for the points
    /// it reaches, not for its control points.
    /// </summary>
    /// <remarks>
    /// The rectangle is computed from the curves, not from their chords: it contains everything a fill of the path
    /// paints. It does not account for the width of a stroke: see <see cref="Widen"/>. Empty for an empty path.
    /// </remarks>
    /// <returns>The rectangle.</returns>
    public RectangleD GetTightBounds() => PathBounds.ComputeTight(_commands, _points);

    /// <summary>Gets a rectangle that contains everything a pen paints when it strokes the path.</summary>
    /// <remarks>
    /// <para>
    /// The rectangle is <see cref="GetTightBounds"/> spread by how far the stroke can reach from the path: half the width
    /// of the pen, its miters up to <see cref="Pen.MiterLimit"/> (with <see cref="LineJoin.Miter"/>), and the corners of
    /// square caps. It contains the stroke without computing it, and is larger than the stroke where the path has no
    /// sharp corner at its extremes; <see cref="Widen"/> then <see cref="GetTightBounds"/> gives the exact one. A pen with
    /// markers is widened: the result is then exact, and computing it allocates.
    /// </para>
    /// <para>
    /// The stroke of <see cref="PenAlignment.Inside"/> stays within what the path fills; the one of
    /// <see cref="PenAlignment.Outside"/> reaches a whole width beyond the path. The units are those of the path: a pen
    /// that does not scale with the transformation of the canvas (<see cref="Pen.ScalesWithTransform"/>), and a hairline
    /// (a width of 0, one pixel of the canvas), reach that far only when the canvas is not scaled.
    /// </para>
    /// </remarks>
    /// <param name="pen">The stroke. Its brush is not used.</param>
    /// <returns>The rectangle; an empty rectangle when the path is empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pen"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The stroke goes beyond the largest coordinate (16777216).</exception>
    public RectangleD GetBounds(Pen pen)
    {
        ArgumentNullException.ThrowIfNull(pen);
        if (IsEmpty)
            return RectangleD.Empty;

        if (pen.HasMarkers)
            return Widen(pen).GetTightBounds();

        return pen.GetStrokeBounds(GetTightBounds());
    }

    /// <summary>Creates the path a pen draws when it strokes this path: filling the result paints what the stroke paints.</summary>
    /// <remarks>
    /// <para>
    /// The result is the stroke as the library draws it: one closed convex contour for each segment, each join and
    /// each cap. The contours overlap and all turn the same way: fill them with <see cref="FillRule.NonZero"/>. It is not
    /// the outline of the stroke as a single contour, so stroking the result outlines every piece: <see cref="Simplify"/>
    /// makes that outline of it.
    /// </para>
    /// <para>
    /// Curves are widened along their chords, which stay within 1/16 of a pixel of the curve at the size the path has:
    /// transform a path before widening it, not after. The brush of the pen is not used.
    /// </para>
    /// <para>
    /// A dashed pen gives the contours of every dash: the size of the result grows with the length of the path divided by
    /// the length of the pattern, and nothing limits it.
    /// </para>
    /// <para>
    /// The markers of the pen are contours of the result, like the pieces of the stroke. With an
    /// <see cref="Pen.Alignment"/> that is not <see cref="PenAlignment.Center"/>, the result is the outline of the side
    /// of the stroke that is kept (what <see cref="Combine(VectorPath, PathCombineMode, FillRule, CancellationToken)"/> gives of the stroke of a pen twice as wide and of this
    /// path): closed contours of straight segments that do not overlap.
    /// </para>
    /// </remarks>
    /// <param name="pen">The stroke.</param>
    /// <returns>The path of the stroke; an empty path when this path is empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pen"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The stroke goes beyond the largest coordinate (16777216).</exception>
    public VectorPath Widen(Pen pen)
    {
        ArgumentNullException.ThrowIfNull(pen);
        var builder = new VectorPathBuilder();

        // A stroke on one side of the path is the stroke of a pen twice as wide, of which that side is kept
        var isCentered = pen.Alignment == PenAlignment.Center;
        Stroke(new Stroker(builder), pen, isCentered ? 1 : 2);
        var result = builder.Build();
        foreach (var value in result._points)
        {
            // Written so that a value that is not a number is rejected too
            if (!(Math.Abs(value) <= DrawingGuard.MaxCoordinate))
                throw new ArgumentOutOfRangeException(nameof(pen), "The stroke goes beyond the largest coordinate (16777216).");
        }

        if (!isCentered)
            return result.Combine(this, pen.Alignment == PenAlignment.Inside ? PathCombineMode.Intersect : PathCombineMode.Exclude);

        return result;
    }

    /// <summary>Gets a value indicating whether a point is inside the stroke of the path: whether a pen that strokes the path paints it.</summary>
    /// <remarks>
    /// <para>
    /// The stroke is the one <see cref="Widen"/> gives, caps, joins, miter limit, dashes, markers and
    /// <see cref="Pen.Alignment"/> included, and the answer is the one of <see cref="Contains"/> on it, without creating it:
    /// only the parts of the path that are within the reach of the pen from the point are stroked, and their pieces are
    /// tested against the point as they are computed. A point on the outline of the stroke may be reported either way;
    /// with an <see cref="Pen.Alignment"/> that is not <see cref="PenAlignment.Center"/>, the side of the path is decided
    /// without the grid of 1/1024 of a pixel that <see cref="Widen"/> moves the outline to.
    /// </para>
    /// <para>
    /// The point is a point of the path, not of a canvas: as with <see cref="Widen"/>, the transformation of a canvas and
    /// <see cref="Pen.ScalesWithTransform"/> do not apply, and a hairline (a width of 0) is one unit wide. Each call
    /// flattens the whole path and measures the distance of each of its chords to the point, and the dashes are cut
    /// along the whole path; a point outside <see cref="GetBounds(Pen)"/> is rejected without walking it.
    /// </para>
    /// </remarks>
    /// <param name="point">The point.</param>
    /// <param name="pen">The stroke. Its brush is not used.</param>
    /// <returns><see langword="true"/> if the stroke contains the point; <see langword="false"/> for a point that is not a finite position.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pen"/> is <see langword="null"/>.</exception>
    public bool StrokeContains(PointD point, Pen pen)
    {
        ArgumentNullException.ThrowIfNull(pen);
        if (IsEmpty || !double.IsFinite(point.X) || !double.IsFinite(point.Y))
            return false;

        if (!pen.HasMarkers)
        {
            // Everything the pen paints is within these bounds
            var bounds = pen.GetStrokeBounds(GetTightBounds());
            if (!(point.X >= bounds.Left && point.X <= bounds.Right && point.Y >= bounds.Top && point.Y <= bounds.Bottom))
                return false;
        }

        // A stroke on one side of the path is the stroke of a pen twice as wide, of which that side is kept. The pieces
        // all turn the same way: the point is in one of them when they wind around it.
        var isCentered = pen.Alignment == PenAlignment.Center;
        var winding = new WindingSink(point.X, point.Y);
        Stroke(new Stroker(winding, point.X, point.Y), pen, isCentered ? 1 : 2);
        if (winding.Winding == 0)
            return false;

        return isCentered || Contains(point) == (pen.Alignment == PenAlignment.Inside);
    }

    /// <summary>Creates a path from the path data of SVG: the <c>d</c> attribute of a <c>path</c> element.</summary>
    /// <remarks>
    /// <para>
    /// Every command of SVG is read (<c>M L H V C S Q T A Z</c> and their relative forms), with the grammar of SVG:
    /// numbers separated by white space, by a comma or by nothing where there is no doubt, and the arguments of a
    /// command repeated without its letter. The coordinates are those of the canvas: Y grows downward, as in SVG.
    /// </para>
    /// <para>
    /// The whole text must be valid: nothing is drawn of path data that has an error, where a browser draws what comes
    /// before it. Every coordinate must be within the limit of a path (16777216 in magnitude).
    /// </para>
    /// </remarks>
    /// <param name="svgPathData">The path data. An empty text is an empty path.</param>
    /// <returns>The path.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="svgPathData"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The text is not valid path data, or a coordinate is beyond the limit of a path.</exception>
    public static VectorPath ParseSvgPathData(string svgPathData)
    {
        ArgumentNullException.ThrowIfNull(svgPathData);
        return ParseSvgPathData(svgPathData.AsSpan());
    }

    /// <summary>Creates a path from the path data of SVG: the <c>d</c> attribute of a <c>path</c> element.</summary>
    /// <param name="svgPathData">The path data. An empty text is an empty path.</param>
    /// <returns>The path.</returns>
    /// <remarks>See <see cref="ParseSvgPathData(string)"/>.</remarks>
    /// <exception cref="FormatException">The text is not valid path data, or a coordinate is beyond the limit of a path.</exception>
    public static VectorPath ParseSvgPathData(ReadOnlySpan<char> svgPathData)
    {
        if (!SvgPathData.TryParse(svgPathData, out var path, out var position, out var error))
            throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"The path data is not valid at index {position}: {error}"));

        return path;
    }

    /// <summary>Creates a path from the path data of SVG, without throwing when the text is not valid.</summary>
    /// <param name="svgPathData">The path data. An empty text is an empty path.</param>
    /// <param name="path">The path, or <see langword="null"/> when the text is not valid.</param>
    /// <returns><see langword="false"/> when the text is <see langword="null"/>, is not valid path data, or has a coordinate beyond the limit of a path.</returns>
    /// <remarks>See <see cref="ParseSvgPathData(string)"/>.</remarks>
    public static bool TryParseSvgPathData([NotNullWhen(true)] string? svgPathData, [NotNullWhen(true)] out VectorPath? path)
    {
        if (svgPathData is null)
        {
            path = null;
            return false;
        }

        return SvgPathData.TryParse(svgPathData.AsSpan(), out path, out _, out _);
    }

    /// <summary>Creates a path from the path data of SVG, without throwing when the text is not valid.</summary>
    /// <param name="svgPathData">The path data. An empty text is an empty path.</param>
    /// <param name="path">The path, or <see langword="null"/> when the text is not valid.</param>
    /// <returns><see langword="false"/> when the text is not valid path data, or has a coordinate beyond the limit of a path.</returns>
    /// <remarks>See <see cref="ParseSvgPathData(string)"/>.</remarks>
    public static bool TryParseSvgPathData(ReadOnlySpan<char> svgPathData, [NotNullWhen(true)] out VectorPath? path)
        => SvgPathData.TryParse(svgPathData, out path, out _, out _);

    /// <summary>Writes the path as the path data of SVG: the <c>d</c> attribute of a <c>path</c> element.</summary>
    /// <remarks>
    /// The text has the segments of <see cref="EnumerateSegments"/>, with absolute coordinates, and numbers written so
    /// that reading them gives the same values, whatever the culture. Lines and Bézier curves are read back exactly;
    /// an arc is read back as the same arc to a few units of the last place.
    /// </remarks>
    /// <returns>The path data; an empty text for an empty path.</returns>
    public string ToSvgPathData() => SvgPathData.Format(this);

    /// <summary>Enumerates the elements of the path, in the order they were added to it.</summary>
    /// <remarks>
    /// <para>
    /// A segment is what a method of <see cref="VectorPathBuilder"/> adds: the path can be written in another format,
    /// or built again, from its segments. Every contour starts with a <see cref="PathSegmentKind.MoveTo"/>.
    /// </para>
    /// <para>
    /// An arc is given as the arc of SVG paths that <see cref="VectorPathBuilder.ArcTo(double, double, double, bool, bool, PointD)"/>
    /// takes, in pieces of at most a quarter turn, and an ellipse as two arcs of half a turn in a closed contour: the
    /// radii and the rotation are computed from the ellipse the path stores, and are those that were given to the
    /// builder to a few units of the last place only (exactly for an ellipse that is not turned). An arc of an ellipse
    /// that a transformation flattened to a segment is a <see cref="PathSegmentKind.LineTo"/>.
    /// </para>
    /// </remarks>
    /// <returns>An enumerator, to use with <see langword="foreach"/>. It does not allocate.</returns>
    public PathSegmentEnumerator EnumerateSegments() => new(this);

    /// <summary>Creates the path that goes through the points of this one from its end to its start.</summary>
    /// <remarks>
    /// The contours come in the opposite order, and each one is followed the other way: an open contour starts where
    /// it ended, and a closed contour keeps its first point. The result paints the same pixels when it is filled or
    /// stroked; what follows a path in its direction changes side: the dashes of a pen, the points at a distance, a
    /// text on the path, and what <see cref="FillRule.NonZero"/> counts when the path is combined with another one.
    /// </remarks>
    /// <returns>The reversed path; this instance when the path is empty.</returns>
    public VectorPath Reverse() => IsEmpty ? this : PathReverser.Reverse(_commands, _points, Bounds);

    /// <summary>Creates the part of the path between two distances from its start: what is left of a stroke that is drawn progressively.</summary>
    /// <remarks>
    /// <para>
    /// The distances are those of <see cref="GetLength"/> and <see cref="TryGetPointAtDistance"/>: the contours follow
    /// each other, without the gap between them. A distance before the start of the path is its start, a distance
    /// beyond its end is its end.
    /// </para>
    /// <para>
    /// The result is made of the chords the path is drawn with, which stay within 1/16 of a pixel of its curves at the
    /// size the path has: transform a path before taking a part of it, not after. The vertices of these chords are
    /// vertices of the result: a pen joins them as it joins any corner, where the stroke of the path itself is always
    /// round (the two only differ on curves a few pixels wide; <see cref="LineJoin.Round"/> makes them the same). A
    /// contour that is cut becomes an open contour; a closed contour that is kept entirely stays closed. A contour
    /// without length is not kept.
    /// </para>
    /// </remarks>
    /// <param name="start">The distance from the start of the path at which the part starts, in pixels.</param>
    /// <param name="end">The distance from the start of the path at which the part ends, in pixels.</param>
    /// <returns>The part of the path; an empty path when <paramref name="end"/> is not after <paramref name="start"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="start"/> or <paramref name="end"/> is not a number.</exception>
    public VectorPath Trim(double start, double end)
    {
        if (double.IsNaN(start))
            throw new ArgumentException("The distance must be a number.", nameof(start));

        if (double.IsNaN(end))
            throw new ArgumentException("The distance must be a number.", nameof(end));

        var builder = new VectorPathBuilder();
        if (!IsEmpty && start < end)
        {
            PathFlattener.Flatten(this, new TrimSink(builder, start, end));
        }

        return builder.Build();
    }

    /// <summary>Creates the outline of what this path and another one fill, combined: their union, what they have in common, or what one has and the other has not.</summary>
    /// <remarks>
    /// <para>
    /// The result is the boundary of an area: closed contours that do not cross each other or themselves, around the
    /// area and around its holes. Its outer contours turn clockwise on the image and its holes the other way, so that
    /// both fill rules paint the same pixels; stroking it outlines the area.
    /// </para>
    /// <para>
    /// The result is made of straight segments: the chords the paths are drawn with, which stay within 1/16 of a pixel
    /// of their curves at the size the paths have, with their vertices moved to the nearest 1/1024 of a pixel.
    /// Transform the paths before combining them, not the result after. An open contour is closed by a straight
    /// segment, as when it is filled.
    /// </para>
    /// <para>
    /// The time grows with the number of segments of the paths and of the points where they cross, and with the
    /// square of the number of segments that overlap along both axes (shapes stacked on each other): pass a
    /// <paramref name="cancellationToken"/> when the paths come from untrusted input.
    /// </para>
    /// </remarks>
    /// <param name="other">The other path.</param>
    /// <param name="mode">What is kept of the areas the two paths fill.</param>
    /// <param name="fillRule">The rule deciding what each of the two paths fills.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The outline; an empty path when nothing is kept.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> is not a defined <see cref="PathCombineMode"/>, or <paramref name="fillRule"/> is not a defined <see cref="FillRule"/>.</exception>
    /// <exception cref="InvalidOperationException">The segments of the paths could not be cut so that they only meet at their ends, or they cross each other more than 2,097,152 times plus 16 times for each segment: no outline is returned rather than a wrong one.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public VectorPath Combine(VectorPath other, PathCombineMode mode, FillRule fillRule = FillRule.NonZero, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (mode is not (PathCombineMode.Union or PathCombineMode.Intersect or PathCombineMode.Exclude or PathCombineMode.Xor))
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "The combine mode is not valid.");

        if (fillRule is not (FillRule.NonZero or FillRule.EvenOdd))
            throw new ArgumentOutOfRangeException(nameof(fillRule), fillRule, "The fill rule is not valid.");

        return PathCombiner.Combine(this, other, mode, fillRule, cancellationToken);
    }

    /// <summary>Creates the outline of what this path and another one fill, combined, each path filling what its own fill rule says.</summary>
    /// <remarks>
    /// The result is the one of <see cref="Combine(VectorPath, PathCombineMode, FillRule, CancellationToken)"/>, with the
    /// area of each path decided by its own rule: a star drawn as one contour that crosses itself can be filled with
    /// its center (<see cref="FillRule.NonZero"/>) or without it (<see cref="FillRule.EvenOdd"/>) whatever the rule of
    /// the shape it is combined with.
    /// </remarks>
    /// <param name="other">The other path.</param>
    /// <param name="mode">What is kept of the areas the two paths fill.</param>
    /// <param name="fillRule">The rule deciding what this path fills.</param>
    /// <param name="otherFillRule">The rule deciding what <paramref name="other"/> fills.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The outline; an empty path when nothing is kept.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> is not a defined <see cref="PathCombineMode"/>, or <paramref name="fillRule"/> or <paramref name="otherFillRule"/> is not a defined <see cref="FillRule"/>.</exception>
    /// <exception cref="InvalidOperationException">The segments of the paths could not be cut so that they only meet at their ends, or they cross each other more than 2,097,152 times plus 16 times for each segment: no outline is returned rather than a wrong one.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public VectorPath Combine(VectorPath other, PathCombineMode mode, FillRule fillRule, FillRule otherFillRule, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (mode is not (PathCombineMode.Union or PathCombineMode.Intersect or PathCombineMode.Exclude or PathCombineMode.Xor))
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "The combine mode is not valid.");

        if (fillRule is not (FillRule.NonZero or FillRule.EvenOdd))
            throw new ArgumentOutOfRangeException(nameof(fillRule), fillRule, "The fill rule is not valid.");

        if (otherFillRule is not (FillRule.NonZero or FillRule.EvenOdd))
            throw new ArgumentOutOfRangeException(nameof(otherFillRule), otherFillRule, "The fill rule is not valid.");

        return PathCombiner.Combine(this, other, mode, fillRule, otherFillRule, cancellationToken);
    }

    /// <summary>Creates the outline of what this path fills: contours that do not cross each other or themselves.</summary>
    /// <remarks>
    /// <para>
    /// Filling the result paints what filling this path paints, with either fill rule: a path that crosses itself, or
    /// whose contours overlap, becomes the boundary of its area. This turns the pieces <see cref="Widen"/> gives into
    /// the outline of a stroke, which can be stroked in turn.
    /// </para>
    /// <para>The result is made as <see cref="Combine(VectorPath, PathCombineMode, FillRule, CancellationToken)"/> makes it, with the same precision and the same cost.</para>
    /// </remarks>
    /// <param name="fillRule">The rule deciding what this path fills.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The outline; an empty path when the path fills nothing.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fillRule"/> is not a defined <see cref="FillRule"/>.</exception>
    /// <exception cref="InvalidOperationException">The segments of the path could not be cut so that they only meet at their ends, or they cross each other more than 2,097,152 times plus 16 times for each segment: no outline is returned rather than a wrong one.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public VectorPath Simplify(FillRule fillRule = FillRule.NonZero, CancellationToken cancellationToken = default)
    {
        if (fillRule is not (FillRule.NonZero or FillRule.EvenOdd))
            throw new ArgumentOutOfRangeException(nameof(fillRule), fillRule, "The fill rule is not valid.");

        return PathCombiner.Combine(this, second: null, PathCombineMode.Union, fillRule, cancellationToken);
    }

    /// <summary>Finds the point of the path that is the nearest to a position: what a pointer snaps to, or the place of a path a click is at.</summary>
    /// <remarks>
    /// The path is the one that is drawn: its curves are their chords, within 1/16 of a pixel of the curve, a closed
    /// contour includes its closing segment, and the gap between two contours is no part of it. The distance along
    /// the path is the one <see cref="TryGetPointAtDistance"/> and <see cref="Trim"/> take. When several points are as
    /// near, the first one along the path is given. Each call walks the whole path: <see cref="VectorPathMeasure"/> walks
    /// it once for many positions.
    /// </remarks>
    /// <param name="point">The position.</param>
    /// <param name="closest">The nearest point of the path.</param>
    /// <param name="distanceAlongPath">The distance from the start of the path to that point, along the path, in pixels.</param>
    /// <returns><see langword="false"/> when the path has no length: there is no point to find.</returns>
    /// <exception cref="ArgumentException">A coordinate of <paramref name="point"/> is not a finite number.</exception>
    public bool TryGetClosestPoint(PointD point, out PointD closest, out double distanceAlongPath)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            throw new ArgumentException("The coordinates must be finite numbers.", nameof(point));

        if (!IsEmpty)
        {
            var sink = new ClosestPointSink(point.X, point.Y);
            PathFlattener.Flatten(this, sink);
            if (sink.IsFound)
            {
                closest = new PointD(sink.PointX, sink.PointY);
                distanceAlongPath = sink.Distance;
                return true;
            }
        }

        closest = default;
        distanceAlongPath = 0;
        return false;
    }

    /// <summary>Creates the path whose corners between two straight segments are replaced by arcs of a circle: a polygon, a star or an arrow with soft corners.</summary>
    /// <remarks>
    /// <para>
    /// A corner is a vertex between two straight segments of a contour: the vertices of an open contour between its
    /// ends, and every vertex of a closed contour, the one it starts at included. It becomes the arc of the circle of
    /// radius <paramref name="radius"/> that touches both segments. Where a segment is too short for the circle to
    /// touch it before its middle, the circle is the smaller one that touches both segments at half the length of the
    /// shorter one: two corners never meet on a segment, and a rectangle gets the corners of
    /// <see cref="VectorPathBuilder.AddRoundedRectangle(RectangleD, double)"/>.
    /// </para>
    /// <para>
    /// The other vertices are kept: those where a curve or an arc starts or ends, and those where a contour goes
    /// back on itself. The result has arcs where the path had corners: it stays smooth when it is enlarged.
    /// </para>
    /// </remarks>
    /// <param name="radius">The radius of the corners, in pixels: 0 keeps the path as it is.</param>
    /// <returns>The path with round corners; this instance when the radius is 0 or the path is empty.</returns>
    /// <exception cref="ArgumentException"><paramref name="radius"/> is not a finite number.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="radius"/> is negative or exceeds 16777216.</exception>
    public VectorPath RoundCorners(double radius)
    {
        DrawingGuard.Length(radius, nameof(radius));
        if (radius == 0 || IsEmpty)
            return this;

        return PathCornerRounder.Round(this, radius);
    }

    /// <summary>Creates the outline of what this path fills, moved outward or inward by a distance: a shape made larger or smaller by the same margin all around.</summary>
    /// <remarks>
    /// <para>
    /// A positive distance gives the outline of what the path fills together with what a pen twice as wide as the
    /// distance strokes along its boundary: every side moves outward by the distance, and a hole gets smaller. A
    /// negative distance gives what the path fills less that stroke: every side moves inward, a hole gets larger, and
    /// a part of the shape that is narrower than twice the distance disappears. <paramref name="join"/> is the shape
    /// of the corners that the sides move away from: the corners of a shape that grows, the corners of a hole, and
    /// the notches of a shape that shrinks; with <see cref="LineJoin.Round"/>, the result is what is within the
    /// distance of the shape. A curve of the path stays round whatever the join.
    /// </para>
    /// <para>
    /// What moves is the boundary of the area, not each contour: contours that overlap are moved as the one shape they
    /// fill, and an open contour is closed by a straight segment, as when it is filled. A path that fills nothing (a
    /// line) has no outline to move: <see cref="Widen"/> gives the outline of its stroke.
    /// </para>
    /// <para>
    /// The result is made as <see cref="Combine(VectorPath, PathCombineMode, FillRule, CancellationToken)"/> makes it: closed contours of straight segments that do not cross,
    /// on a grid of 1/1024 of a pixel, for the size the path has. Transform a path before moving its outline, not
    /// after. Pass a <paramref name="cancellationToken"/> when the path comes from untrusted input.
    /// </para>
    /// </remarks>
    /// <param name="distance">The distance, in pixels: positive to make the shape larger, negative to make it smaller, 0 for its outline (see <see cref="Simplify"/>).</param>
    /// <param name="join">The shape of the corners the sides move away from.</param>
    /// <param name="miterLimit">The limit of <see cref="LineJoin.Miter"/> corners, as <see cref="Pen.MiterLimit"/>: the largest ratio between the length of a miter and twice the distance, beyond which a corner is beveled.</param>
    /// <param name="fillRule">The rule deciding what this path fills.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The outline; an empty path when nothing is left.</returns>
    /// <exception cref="ArgumentException"><paramref name="distance"/> is not a finite number.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The magnitude of <paramref name="distance"/> exceeds 16777216, <paramref name="join"/> or
    /// <paramref name="fillRule"/> is not defined, <paramref name="miterLimit"/> is not between 1 and 1048576, or the
    /// result goes beyond the largest coordinate (16777216).
    /// </exception>
    /// <exception cref="InvalidOperationException">The segments of the path could not be cut so that they only meet at their ends, or they cross each other more than 2,097,152 times plus 16 times for each segment: no outline is returned rather than a wrong one.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public VectorPath Offset(double distance, LineJoin join = LineJoin.Miter, double miterLimit = 4, FillRule fillRule = FillRule.NonZero, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(distance))
            throw new ArgumentException("The distance must be a finite number.", nameof(distance));

        if (Math.Abs(distance) > DrawingGuard.MaxCoordinate)
            throw new ArgumentOutOfRangeException(nameof(distance), distance, "The magnitude of the distance must not exceed 16777216.");

        if (join is not (LineJoin.Miter or LineJoin.Round or LineJoin.Bevel))
            throw new ArgumentOutOfRangeException(nameof(join), join, "The line join is not valid.");

        if (!(miterLimit >= 1 && miterLimit <= 1048576))
            throw new ArgumentOutOfRangeException(nameof(miterLimit), miterLimit, "The miter limit must be between 1 and 1048576.");

        if (fillRule is not (FillRule.NonZero or FillRule.EvenOdd))
            throw new ArgumentOutOfRangeException(nameof(fillRule), fillRule, "The fill rule is not valid.");

        return PathOffsetter.Offset(this, distance, join, miterLimit, fillRule, cancellationToken);
    }

    /// <summary>Strokes the path without a canvas: every dash is cut, and the markers are pieces of the stroke.</summary>
    /// <param name="stroker">The stroker, with the output of the pieces.</param>
    /// <param name="pen">The pen.</param>
    /// <param name="widthFactor">What the width of the pen is multiplied by: 2 for a stroke of which one side is kept.</param>
    private void Stroke(Stroker stroker, Pen pen, double widthFactor)
    {
        stroker.Configure(pen, widthFactor);
        PathSink sink = stroker;
        using var dasher = pen.IsDashed ? new Dasher(scope: null) : null;
        if (dasher is not null)
        {
            dasher.Configure(pen, stroker);
            sink = dasher;
        }

        using var markers = pen.HasMarkers ? new MarkerSink(scope: null) : null;
        if (markers is not null)
        {
            markers.Configure(pen, stroker, sink);
            sink = markers;
        }

        PathFlattener.Flatten(this, sink);
    }

    /// <summary>Gets the smallest rectangle containing every point and control point of a list of elements.</summary>
    internal static RectangleD ComputeBounds(ReadOnlySpan<PathCommand> commands, ReadOnlySpan<double> points)
    {
        if (commands.IsEmpty)
            return RectangleD.Empty;

        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;
        var index = 0;
        foreach (var command in commands)
        {
            switch (command)
            {
                case PathCommand.MoveTo or PathCommand.LineTo:
                    Include(points[index], points[index + 1], 0, 0);
                    index += 2;
                    break;

                case PathCommand.QuadraticTo:
                    Include(points[index], points[index + 1], 0, 0);
                    Include(points[index + 2], points[index + 3], 0, 0);
                    index += 4;
                    break;

                case PathCommand.CubicTo:
                    Include(points[index], points[index + 1], 0, 0);
                    Include(points[index + 2], points[index + 3], 0, 0);
                    Include(points[index + 4], points[index + 5], 0, 0);
                    index += 6;
                    break;

                case PathCommand.Ellipse:
                    Include(points[index], points[index + 1], points[index + 2], points[index + 3]);
                    index += 4;
                    break;

                case PathCommand.EllipseAxes:
                    // The ellipse is inside the parallelogram of its two half-diameters
                    Include(points[index], points[index + 1], Math.Abs(points[index + 2]) + Math.Abs(points[index + 4]), Math.Abs(points[index + 3]) + Math.Abs(points[index + 5]));
                    index += 6;
                    break;

                case PathCommand.Arc or PathCommand.ArcContinuation:
                    // An arc is inside the triangle of its ends and of the point where their tangents meet
                    new ArcPiece(points.Slice(index, ArcPiece.CoordinateCount), isContinuation: false).GetCorner(out var cornerX, out var cornerY);
                    Include(cornerX, cornerY, 0, 0);
                    Include(points[index + 10], points[index + 11], 0, 0);
                    index += ArcPiece.CoordinateCount;
                    break;
            }
        }

        return RectangleD.FromLTRB(minX, minY, maxX, maxY);

        void Include(double x, double y, double extentX, double extentY)
        {
            minX = Math.Min(minX, x - extentX);
            minY = Math.Min(minY, y - extentY);
            maxX = Math.Max(maxX, x + extentX);
            maxY = Math.Max(maxY, y + extentY);
        }
    }

    /// <summary>Gets the elements.</summary>
    internal ReadOnlySpan<PathCommand> Commands => _commands;

    /// <summary>Gets the coordinates consumed by the elements, as consecutive x and y values.</summary>
    internal ReadOnlySpan<double> Points => _points;
}
