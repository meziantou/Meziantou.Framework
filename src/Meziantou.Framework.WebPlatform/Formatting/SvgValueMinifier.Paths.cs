using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Svg;
using static Meziantou.Framework.WebPlatform.Svg.SvgPathData;

namespace Meziantou.Framework.WebPlatform.Formatting;

/// <content>The transformations that are not exact, or that change the elements: the rounding of the numbers, the path data of the shapes, and the path data of several paths.</content>
internal static partial class SvgValueMinifier
{
    /// <summary>The maximum precision of the path data: the numbers that are computed have less digits.</summary>
    private const int MaxPrecision = 200;

    /// <summary>The maximum number of digits added to the precision of the points of an arc that cannot be rounded: the points are kept exact after that (see <see cref="TryRoundPathData"/>).</summary>
    private const int MaxAdditionalDigits = 4;

    /// <summary>The maximum number of times that path data is rounded with more digits for some points.</summary>
    private const int MaxRoundingPasses = 16;

    /// <summary>The number of points of an arc that are compared with the ones of the rounded arc.</summary>
    private const int ArcSamples = 16;

    /// <summary>Returns the path data of a <c>rect</c> element without rounded corners: it starts at its top left corner and goes clockwise (https://svgwg.org/svg2-draft/shapes.html#RectElement).</summary>
    public static string GetRectPathData(SvgDecimal x, SvgDecimal y, SvgDecimal width, SvgDecimal height)
    {
        return EncodePathData([new('M', [x, y]), new('h', [width]), new('v', [height]), new('h', [-width]), new('Z', [])]);
    }

    /// <summary>Returns the path data of a <c>line</c> element (https://svgwg.org/svg2-draft/shapes.html#LineElement).</summary>
    public static string GetLinePathData(SvgDecimal x1, SvgDecimal y1, SvgDecimal x2, SvgDecimal y2)
    {
        return EncodePathData([new('M', [x1, y1]), new('L', [x2, y2])]);
    }

    /// <summary>
    /// Returns the path data of a <c>polyline</c> or <c>polygon</c> element from its <c>points</c> attribute, or null when the
    /// attribute has an error, less than two points or a number that is not computed (https://svgwg.org/svg2-draft/shapes.html#PolylineElement).
    /// </summary>
    public static string? GetPolylinePathData(string points, bool closed)
    {
        if (!TryParseNumberList(points, out var numbers) || numbers.Count < 4 || numbers.Count % 2 != 0 || !numbers.TrueForAll(number => number.FitsInFloat && number.IsArithmeticSafe))
            return null;

        var segments = new List<PathSegment>((numbers.Count / 2) + 1);
        for (var i = 0; i < numbers.Count; i += 2)
        {
            segments.Add(new PathSegment(i == 0 ? 'M' : 'L', [numbers[i], numbers[i + 1]]));
        }

        if (closed)
        {
            segments.Add(new PathSegment('Z', []));
        }

        return EncodePathData(segments);
    }

    /// <summary>Returns the path data that draws several path data one after the other, or null when one of them is not read to the end by the renderers.</summary>
    public static string? MergePathData(IReadOnlyCollection<string> values, PathSimplification simplification, int? precision)
    {
        var segments = new List<PathSegment>();
        foreach (var value in values)
        {
            if (!TryParsePathData(value, out var valueSegments))
                return null;

            // The first moveto of path data is absolute, even when it is written with the relative command
            valueSegments[0] = valueSegments[0] with { Command = 'M' };
            segments.AddRange(valueSegments);
        }

        var result = EncodePathData(segments);
        return MinifyPathData(result, simplification, precision) ?? result;
    }

    /// <summary>
    /// Returns a box that contains the path, without its stroke: the bounding box of its points, of the control points of its
    /// curves and of its arcs. Returns null when the path data contains an error, or a number that is too large. The box only
    /// depends on the absolute coordinates of the segments, not on the commands that write them.
    /// </summary>
    public static PathBounds? GetPathBounds(string value)
    {
        if (Parse(value, out var complete).Count == 0 || !complete || !TryParsePathData(value, out var segments) || !TryNormalizePathData(segments, out var normalized))
            return null;

        var bounds = new PathBounds(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
        var start = default(SvgPoint);
        var current = default(SvgPoint);
        foreach (var segment in normalized)
        {
            if (segment.Command == 'Z')
            {
                current = start;
                continue;
            }

            var values = Array.ConvertAll(segment.Values, value => value.ToDouble());
            var end = new SvgPoint(values[^2], values[^1]);
            if (segment.Command == 'A')
            {
                if (SvgArc.TryCreate(current, values[0], values[1], values[2], values[3] != 0, values[4] != 0, end, out var arc))
                {
                    bounds = bounds.Union(GetArcBounds(arc));
                }

                bounds = bounds.Union(end);
            }
            else
            {
                for (var i = 0; i < values.Length; i += 2)
                {
                    bounds = bounds.Union(new SvgPoint(values[i], values[i + 1]));
                }
            }

            current = end;
            if (segment.Command == 'M')
            {
                start = end;
            }
        }

        return bounds;
    }

    private static PathBounds GetArcBounds(SvgArc arc)
    {
        var result = new PathBounds(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

        // The angles where the derivative of x or y is zero: there are two of them for each axis, at a distance of π
        ReadOnlySpan<double> extrema = [Math.Atan2(-arc.Sin * arc.RadiusY, arc.Cos * arc.RadiusX), Math.Atan2(arc.Cos * arc.RadiusY, arc.Sin * arc.RadiusX)];
        foreach (var extremum in extrema)
        {
            for (var k = -4; k <= 4; k++)
            {
                var angle = extremum + (k * Math.PI);
                if ((angle - arc.StartAngle) / arc.SweepAngle is > 0 and < 1)
                {
                    result = result.Union(arc.PointAt(angle));
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Rounds the arguments of a transform function. The arguments of a <c>matrix()</c> or a <c>scale()</c> are not rounded when
    /// the rounded transform flattens the content (e.g. <c>scale(.0001)</c> would be <c>scale(0)</c>): it would not be rendered.
    /// </summary>
    private static SvgDecimal[] RoundTransform(string name, SvgDecimal[] arguments, int digits)
    {
        // The determinant of the numbers that are too large is not computed
        if (!Array.TrueForAll(arguments, argument => argument.IsArithmeticSafe))
            return arguments;

        var rounded = Array.ConvertAll(arguments, argument => argument.Round(digits));
        return IsFlat(name, rounded) && !IsFlat(name, arguments) ? arguments : rounded;

        static bool IsFlat(string name, SvgDecimal[] arguments) => (name, arguments) switch
        {
            ("matrix", [var a, var b, var c, var d, _, _]) => ((a * d) - (b * c)).IsZero,
            ("scale", _) => Array.Exists(arguments, argument => argument.IsZero),
            _ => false,
        };
    }

    /// <summary>
    /// Rounds the points of path data to a number of digits after the decimal point. The absolute coordinates are rounded, so
    /// the errors of the relative segments are not added: each end point moves by at most half a unit of the last digit along
    /// each axis (0.56 of a unit when <see cref="MinifyPathData"/> rounds it several times: 0.5 + 0.05 + 0.005...). Returns false
    /// when the rounded points are the same, or when a number is too large for exact arithmetic.
    /// </summary>
    /// <remarks>
    /// A small change of the radii or of the end points of an arc can move its points a lot: the center of an arc that is almost
    /// half an ellipse, or the end of an arc that is almost a full one. So the points of the rounded arcs are compared with the
    /// ones of the original arcs, and the two ends of an arc are rounded to more digits when they are too far.
    /// </remarks>
    private static bool TryRoundPathData(List<PathSegment> segments, int precision, out List<PathSegment> rounded)
    {
        rounded = [];
        if (!TryNormalizePathData(segments, out var normalized))
            return false;

        // The number of digits added for the end point of each segment
        var additionalDigits = new int[normalized.Count];
        for (var pass = 0; pass < MaxRoundingPasses; pass++)
        {
            if (TryRoundSegments(normalized, precision, additionalDigits, out rounded))
                return !HaveSameValues(normalized, rounded);
        }

        return false;

        static bool HaveSameValues(List<PathSegment> left, List<PathSegment> right)
        {
            for (var i = 0; i < left.Count; i++)
            {
                if (!left[i].Values.AsSpan().SequenceEqual(right[i].Values))
                    return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Rounds normalized segments (see <see cref="TryNormalizePathData"/>). Returns false when an arc cannot be rounded: digits
    /// are added to its two ends in <paramref name="additionalDigits"/>.
    /// </summary>
    private static bool TryRoundSegments(List<PathSegment> segments, int precision, int[] additionalDigits, out List<PathSegment> rounded)
    {
        rounded = new(segments.Count);
        var result = true;

        // The control point of a smooth curve is the reflection of the previous rounded control point when it is close enough to
        // the original one, so the segment can still be written S or T
        var unit = SvgDecimal.PowerOfTen(-precision);
        var maxReflectionDistance = unit + (unit * SvgDecimal.Half);

        // The current point, the start of the subpath and the last control point: the original ones and the rounded ones
        SvgDecimal x = default, y = default, startX = default, startY = default;
        SvgDecimal roundedX = default, roundedY = default, roundedStartX = default, roundedStartY = default, controlX = default, controlY = default;
        var previousCommand = '\0';

        // The indexes of the segments that end at the current point and at the start of the subpath
        var currentIndex = 0;
        var startIndex = 0;
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var values = segment.Values;
            if (segment.Command == 'Z')
            {
                rounded.Add(segment);
                (x, y, roundedX, roundedY) = (startX, startY, roundedStartX, roundedStartY);
                currentIndex = startIndex;
                previousCommand = 'Z';
                continue;
            }

            SvgDecimal[]? roundedValues;
            if (segment.Command == 'A')
            {
                var (roundedEndX, roundedEndY) = RoundEnd(values, additionalDigits[i]);
                roundedValues = RoundArc(x, y, roundedX, roundedY, values, roundedEndX, roundedEndY, precision);
                if (roundedValues is null)
                {
                    // An arc between exact points is never too far
                    additionalDigits[currentIndex]++;
                    additionalDigits[i]++;
                    roundedValues = values;
                    result = false;
                }
            }
            else
            {
                roundedValues = Array.ConvertAll(values, value => value.Round(precision));
                (roundedValues[^2], roundedValues[^1]) = RoundEnd(values, additionalDigits[i]);
                if (segment.Command == previousCommand && segment.Command is 'C' or 'Q')
                {
                    var (reflectionX, reflectionY) = (roundedX + (roundedX - controlX), roundedY + (roundedY - controlY));
                    if (IsClose(reflectionX, values[0]) && IsClose(reflectionY, values[1]))
                    {
                        (roundedValues[0], roundedValues[1]) = (reflectionX, reflectionY);
                    }
                }
            }

            (controlX, controlY) = segment.Command switch
            {
                'C' => (roundedValues[2], roundedValues[3]),
                'Q' => (roundedValues[0], roundedValues[1]),
                _ => default,
            };

            rounded.Add(new PathSegment(segment.Command, roundedValues));
            (x, y, roundedX, roundedY) = (values[^2], values[^1], roundedValues[^2], roundedValues[^1]);
            currentIndex = i;
            if (segment.Command == 'M')
            {
                (startX, startY, roundedStartX, roundedStartY) = (x, y, roundedX, roundedY);
                startIndex = i;
            }

            previousCommand = segment.Command;
        }

        return result;

        (SvgDecimal X, SvgDecimal Y) RoundEnd(SvgDecimal[] values, int additionalDigits)
            => additionalDigits > MaxAdditionalDigits ? (values[^2], values[^1]) : (values[^2].Round(precision + additionalDigits), values[^1].Round(precision + additionalDigits));

        bool IsClose(SvgDecimal left, SvgDecimal right) => (maxReflectionDistance - (left - right).Abs()).Sign >= 0;
    }

    /// <summary>
    /// Rounds the radii of an arc from (<paramref name="x"/>, <paramref name="y"/>), whose rounded point is
    /// (<paramref name="roundedX"/>, <paramref name="roundedY"/>), to an end whose rounded point is
    /// (<paramref name="roundedEndX"/>, <paramref name="roundedEndY"/>). The rotation is not rounded. Returns null when all the
    /// rounded arcs are too far from the arc.
    /// </summary>
    private static SvgDecimal[]? RoundArc(SvgDecimal x, SvgDecimal y, SvgDecimal roundedX, SvgDecimal roundedY, SvgDecimal[] values, SvgDecimal roundedEndX, SvgDecimal roundedEndY, int digits)
    {
        var (radiusX, radiusY, endX, endY) = (values[0], values[1], values[5], values[6]);
        var start = new SvgPoint(x.ToDouble(), y.ToDouble());
        var end = new SvgPoint(endX.ToDouble(), endY.ToDouble());
        var roundedStart = new SvgPoint(roundedX.ToDouble(), roundedY.ToDouble());
        var roundedEnd = new SvgPoint(roundedEndX.ToDouble(), roundedEndY.ToDouble());
        if (!TryCreateArc(start, radiusX, radiusY, end, out var arc))
        {
            // The arc is a line when a radius is zero, and it is not rendered when its end point is its start point: an arc
            // that is not rendered must not become one
            return radiusX.IsZero || radiusY.IsZero || roundedStart == roundedEnd ? WithRadii(radiusX, radiusY) : null;
        }

        var maxDistance = 1.5 * Math.Pow(10, -digits);
        for (var i = 0; i < MaxAdditionalDigits; i++)
        {
            var radiusDigits = digits + i;
            if (IsCloseTo(radiusX.Round(radiusDigits), radiusY.Round(radiusDigits)))
                return WithRadii(radiusX.Round(radiusDigits), radiusY.Round(radiusDigits));

            // The radii that are too small are scaled up: for half an ellipse, they are better than the ones that are too large
            if (IsCloseTo(radiusX.Floor(radiusDigits), radiusY.Floor(radiusDigits)))
                return WithRadii(radiusX.Floor(radiusDigits), radiusY.Floor(radiusDigits));

            if (IsCloseTo(radiusX.Ceiling(radiusDigits), radiusY.Ceiling(radiusDigits)))
                return WithRadii(radiusX.Ceiling(radiusDigits), radiusY.Ceiling(radiusDigits));
        }

        return IsCloseTo(radiusX, radiusY) ? WithRadii(radiusX, radiusY) : null;

        SvgDecimal[] WithRadii(SvgDecimal rx, SvgDecimal ry) => [rx, ry, values[2], values[3], values[4], roundedEndX, roundedEndY];

        bool TryCreateArc(SvgPoint from, SvgDecimal rx, SvgDecimal ry, SvgPoint to, out SvgArc result)
            => SvgArc.TryCreate(from, rx.ToDouble(), ry.ToDouble(), values[2].ToDouble(), !values[3].IsZero, !values[4].IsZero, to, out result);

        bool IsCloseTo(SvgDecimal rx, SvgDecimal ry)
        {
            var isArc = TryCreateArc(roundedStart, rx, ry, roundedEnd, out var roundedArc);
            for (var i = 0; i <= ArcSamples; i++)
            {
                var position = (double)i / ArcSamples;
                var point = arc.PointAt(arc.StartAngle + (arc.SweepAngle * position));
                var roundedPoint = isArc ? roundedArc.PointAt(roundedArc.StartAngle + (roundedArc.SweepAngle * position)) : SvgPoint.Lerp(roundedStart, roundedEnd, position);
                if (!((point - roundedPoint).Length <= maxDistance))
                    return false;
            }

            return true;
        }
    }

    /// <summary>A box that contains a path (see <see cref="GetPathBounds"/>).</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct PathBounds(double MinX, double MinY, double MaxX, double MaxY)
    {
        public PathBounds Union(PathBounds other) => new(Math.Min(MinX, other.MinX), Math.Min(MinY, other.MinY), Math.Max(MaxX, other.MaxX), Math.Max(MaxY, other.MaxY));

        public PathBounds Union(SvgPoint point) => Union(new PathBounds(point.X, point.Y, point.X, point.Y));

        /// <summary>Whether the distance between the boxes along an axis is greater than <paramref name="distance"/>.</summary>
        public bool IsDisjoint(PathBounds other, double distance) =>
            MaxX + distance < other.MinX || other.MaxX + distance < MinX || MaxY + distance < other.MinY || other.MaxY + distance < MinY;
    }
}
