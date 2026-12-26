using System.Runtime.InteropServices;
using Meziantou.Framework.Diagrams.Layout;

namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>
/// Measures what the elements of a scene cover once drawn: the curves by their extrema, the lines with their width and
/// the tips of their joins, and the texts by their metrics.
/// </summary>
internal sealed class SceneExtent(ITextMeasurer measurer)
{
    private double _minX = double.PositiveInfinity;
    private double _minY = double.PositiveInfinity;
    private double _maxX = double.NegativeInfinity;
    private double _maxY = double.NegativeInfinity;

    // The subpath being measured: the list is reused for all the paths
    private readonly List<(LayoutPoint Point, bool Smooth)> _polygon = [];

    /// <summary>
    /// Extends the rectangle a diagram gives for its content to what the content covers. The rectangle is the one of the
    /// boxes of the content: a side is moved only when the drawing goes past it by more than <paramref name="tolerance"/>, so
    /// the width of the usual lines stays in the padding.
    /// </summary>
    public static SceneBounds Extend(SceneBounds bounds, SceneElement content, ITextMeasurer measurer, double tolerance)
    {
        var extent = new SceneExtent(measurer);
        extent.Add(content, SceneTransform.Identity, parentClip: null);
        if (!double.IsFinite(extent._minX) || !double.IsFinite(extent._minY) || !double.IsFinite(extent._maxX) || !double.IsFinite(extent._maxY))
            return bounds;

        var left = extent._minX < bounds.X - tolerance ? extent._minX : bounds.X;
        var top = extent._minY < bounds.Y - tolerance ? extent._minY : bounds.Y;
        var right = extent._maxX > bounds.Right + tolerance ? extent._maxX : bounds.Right;
        var bottom = extent._maxY > bounds.Bottom + tolerance ? extent._maxY : bounds.Bottom;
        return left == bounds.X && top == bounds.Y && right == bounds.Right && bottom == bounds.Bottom ? bounds : new SceneBounds(left, top, right - left, bottom - top);
    }

    /// <summary>Returns the rectangle that covers a path, without the width of its line.</summary>
    public static SceneBounds GetPathBounds(PathData path)
    {
        var builder = new BoundsBuilder();
        var polygon = new List<(LayoutPoint Point, bool Smooth)>();
        var reader = new PolygonReader(path);
        while (reader.Read(polygon))
        {
            foreach (var (point, _) in polygon)
            {
                builder.Add(point);
            }
        }

        return builder.ToBounds();
    }

    private void Add(SceneElement element, in SceneTransform parentTransform, in SceneBounds? parentClip)
    {
        var transform = parentTransform;
        var clip = parentClip;

        // The clip of a group is in the coordinates of its parent
        if (element is SceneGroup { Clip: { } groupClip })
        {
            clip = Intersect(clip, Transform(groupClip, transform));
        }

        if (element.Transform is { } own)
        {
            transform = own.Then(transform);
        }

        switch (element)
        {
            case SceneGroup group:
                foreach (var child in group.Children)
                {
                    Add(child, transform, clip);
                }

                break;

            case SceneRectangle rectangle:
                AddBox(new SceneBounds(rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height), HalfStroke(rectangle), transform, clip);
                break;

            case SceneCircle circle:
                AddBox(new SceneBounds(circle.CenterX - circle.Radius, circle.CenterY - circle.Radius, 2 * circle.Radius, 2 * circle.Radius), HalfStroke(circle), transform, clip);
                break;

            case SceneLine line:
                AddLine(new(line.X1, line.Y1), new(line.X2, line.Y2), HalfStroke(line), transform, clip);
                break;

            case ScenePath path:
                AddPath(path, transform, clip);
                break;

            case SceneText text:
                AddText(text, transform, clip);
                break;
        }
    }

    private void AddBox(SceneBounds box, double margin, in SceneTransform transform, in SceneBounds? clip)
    {
        AddPoint(new(box.X - margin, box.Y - margin), transform, clip);
        AddPoint(new(box.Right + margin, box.Y - margin), transform, clip);
        AddPoint(new(box.Right + margin, box.Bottom + margin), transform, clip);
        AddPoint(new(box.X - margin, box.Bottom + margin), transform, clip);
    }

    private void AddLine(LayoutPoint start, LayoutPoint end, double half, in SceneTransform transform, in SceneBounds? clip)
    {
        // The ends are cut square: the width goes only across the line
        var length = Geometry.Distance(start, end);
        var (acrossX, acrossY) = length > 0 ? (-(end.Y - start.Y) / length * half, (end.X - start.X) / length * half) : (0, 0);
        AddPoint(new(start.X + acrossX, start.Y + acrossY), transform, clip);
        AddPoint(new(start.X - acrossX, start.Y - acrossY), transform, clip);
        AddPoint(new(end.X + acrossX, end.Y + acrossY), transform, clip);
        AddPoint(new(end.X - acrossX, end.Y - acrossY), transform, clip);
    }

    private void AddPath(ScenePath path, in SceneTransform transform, in SceneBounds? clip)
    {
        var half = HalfStroke(path);
        var hasFill = path.Fill is not null || half is 0;
        var polygon = _polygon;
        var reader = new PolygonReader(path.Data);
        while (reader.Read(polygon))
        {
            if (hasFill)
            {
                foreach (var (point, _) in polygon)
                {
                    AddPoint(point, transform, clip);
                }
            }

            if (half is 0)
                continue;

            // The corners between straight segments are mitered; the curves are covered with half of the width around their extrema
            var closed = polygon.Count > 2 && Geometry.Distance(polygon[0].Point, polygon[^1].Point) < 1e-9;
            for (var i = 1; i < polygon.Count; i++)
            {
                AddLine(polygon[i - 1].Point, polygon[i].Point, half, transform, clip);
                if (polygon[i].Smooth)
                {
                    AddBox(new SceneBounds(polygon[i].Point.X, polygon[i].Point.Y, 0, 0), half, transform, clip);
                }

                var next = i + 1 < polygon.Count ? polygon[i + 1].Point : closed ? polygon[1].Point : (LayoutPoint?)null;
                if (next is { } nextPoint && !polygon[i].Smooth)
                {
                    AddMiter(polygon[i - 1].Point, polygon[i].Point, nextPoint, half, path.MiterLimit, transform, clip);
                }
            }
        }
    }

    private void AddMiter(LayoutPoint previous, LayoutPoint corner, LayoutPoint next, double half, double miterLimit, in SceneTransform transform, in SceneBounds? clip)
    {
        var length1 = Geometry.Distance(previous, corner);
        var length2 = Geometry.Distance(corner, next);
        if (length1 < 1e-9 || length2 < 1e-9)
            return;

        // The tip is on the bisector of the outer side, at the half width divided by the sine of half of the angle
        var x = ((corner.X - previous.X) / length1) + ((corner.X - next.X) / length2);
        var y = ((corner.Y - previous.Y) / length1) + ((corner.Y - next.Y) / length2);
        var bisector = Math.Sqrt((x * x) + (y * y));
        if (bisector < 1e-9)
            return;

        // The sum of the two unit vectors that point to the corner is twice the cosine of half of the angle between them
        var sine = Math.Sqrt(Math.Max(0, 1 - (bisector * bisector / 4)));
        if (sine <= 0 || 1 / sine > miterLimit)
            return;

        var distance = half / sine;
        AddPoint(new(corner.X + (x / bisector * distance), corner.Y + (y / bisector * distance)), transform, clip);
    }

    private void AddText(SceneText text, SceneTransform transform, in SceneBounds? clip)
    {
        var metrics = measurer.Measure(text.Text, text.Font);
        var width = text.MeasuredWidth > 0 ? text.MeasuredWidth : metrics.Width;
        var left = text.Anchor switch
        {
            SceneTextAnchor.Middle => text.X - (width / 2),
            SceneTextAnchor.End => text.X - width,
            _ => text.X,
        };

        if (text.Rotation is not 0)
        {
            transform = SceneTransform.Rotate(text.Rotation, text.X, text.Y).Then(transform);
        }

        AddBox(new SceneBounds(left, text.Y - metrics.Ascent, width, metrics.Ascent + metrics.Descent), margin: 0, transform, clip);
    }

    private void AddPoint(LayoutPoint point, in SceneTransform transform, in SceneBounds? clip)
    {
        var (x, y) = transform.Apply(point.X, point.Y);
        if (!double.IsFinite(x) || !double.IsFinite(y))
            return;

        if (clip is { } rectangle)
        {
            x = Math.Clamp(x, rectangle.X, rectangle.Right);
            y = Math.Clamp(y, rectangle.Y, rectangle.Bottom);
        }

        _minX = Math.Min(_minX, x);
        _maxX = Math.Max(_maxX, x);
        _minY = Math.Min(_minY, y);
        _maxY = Math.Max(_maxY, y);
    }

    private static double HalfStroke(SceneShape shape) => shape.Stroke is null || !(shape.StrokeWidth > 0) ? 0 : shape.StrokeWidth / 2;

    private static SceneBounds Transform(SceneBounds bounds, in SceneTransform transform)
    {
        var builder = new BoundsBuilder();
        foreach (var (x, y) in (ReadOnlySpan<(double, double)>)[(bounds.X, bounds.Y), (bounds.Right, bounds.Y), (bounds.Right, bounds.Bottom), (bounds.X, bounds.Bottom)])
        {
            var point = transform.Apply(x, y);
            builder.Add(new LayoutPoint(point.X, point.Y));
        }

        return builder.ToBounds();
    }

    private static SceneBounds Intersect(SceneBounds? first, SceneBounds second)
    {
        if (first is not { } bounds)
            return second;

        var left = Math.Max(bounds.X, second.X);
        var top = Math.Max(bounds.Y, second.Y);
        return new SceneBounds(left, top, Math.Max(0, Math.Min(bounds.Right, second.Right) - left), Math.Max(0, Math.Min(bounds.Bottom, second.Bottom) - top));
    }

    /// <summary>Reads the subpaths of a path as the points that bound them: the ends of the segments, and the extrema of the curves.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct PolygonReader(PathData path)
    {
        private readonly IReadOnlyList<PathCommand> _commands = path.ToCubicCurves().Commands;
        private int _index;
        private LayoutPoint _position;

        /// <summary>Replaces the content of <paramref name="polygon"/> with the points of the next subpath.</summary>
        /// <returns><see langword="false"/> when the path has no other subpath.</returns>
        public bool Read(List<(LayoutPoint Point, bool Smooth)> polygon)
        {
            polygon.Clear();
            for (; _index < _commands.Count; _index++)
            {
                var command = _commands[_index];
                var end = new LayoutPoint(command.X, command.Y);
                switch (command.Kind)
                {
                    case PathCommandKind.MoveTo:
                        // The command starts the next subpath: it is read again
                        if (polygon.Count > 0)
                            return true;

                        polygon.Add((end, false));
                        _position = end;
                        break;

                    case PathCommandKind.Close:
                        if (polygon.Count > 0)
                        {
                            _position = polygon[0].Point;
                            if (Geometry.Distance(polygon[^1].Point, _position) > 1e-9)
                            {
                                polygon.Add((_position, false));
                            }

                            _index++;
                            return true;
                        }

                        break;

                    default:
                        if (polygon.Count is 0)
                        {
                            polygon.Add((_position, false));
                        }

                        if (command.Kind is PathCommandKind.CubicTo)
                        {
                            AddExtrema(polygon, _position, command);
                            polygon.Add((end, true));
                        }
                        else if (Geometry.Distance(end, _position) > 1e-9)
                        {
                            polygon.Add((end, false));
                        }

                        _position = end;
                        break;
                }
            }

            return polygon.Count > 0;
        }
    }

    private static void AddExtrema(List<(LayoutPoint Point, bool Smooth)> points, LayoutPoint start, in PathCommand curve)
    {
        Span<double> parameters = stackalloc double[4];
        var count = FindExtrema(start.X, curve.X1, curve.X2, curve.X, parameters);
        count += FindExtrema(start.Y, curve.Y1, curve.Y2, curve.Y, parameters[count..]);
        var extrema = parameters[..count];
        extrema.Sort();
        foreach (var t in extrema)
        {
            points.Add((new LayoutPoint(Evaluate(start.X, curve.X1, curve.X2, curve.X, t), Evaluate(start.Y, curve.Y1, curve.Y2, curve.Y, t)), true));
        }
    }

    private static double Evaluate(double p0, double p1, double p2, double p3, double t)
    {
        var u = 1 - t;
        return (u * u * u * p0) + (3 * u * u * t * p1) + (3 * u * t * t * p2) + (t * t * t * p3);
    }

    /// <summary>Finds the parameters, inside the curve, where the derivative of a coordinate of a cubic Bézier curve is zero.</summary>
    private static int FindExtrema(double p0, double p1, double p2, double p3, Span<double> result)
    {
        var a = p3 - (3 * p2) + (3 * p1) - p0;
        var b = 2 * (p2 - (2 * p1) + p0);
        var c = p1 - p0;
        var count = 0;
        if (Math.Abs(a) < 1e-12)
        {
            if (Math.Abs(b) > 1e-12)
            {
                AddRoot(-c / b, result);
            }

            return count;
        }

        var discriminant = (b * b) - (4 * a * c);
        if (discriminant < 0)
            return count;

        var root = Math.Sqrt(discriminant);
        AddRoot((-b + root) / (2 * a), result);
        AddRoot((-b - root) / (2 * a), result);
        return count;

        void AddRoot(double t, Span<double> target)
        {
            if (t is > 0 and < 1)
            {
                target[count] = t;
                count++;
            }
        }
    }
}
