using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>Geometry helpers of the locators: convex hulls and minimum-area rectangles of pixel regions.</summary>
internal static class Geometry
{
    /// <summary>
    /// Gets the convex hull of distinct points sorted by X then Y (Andrew's monotone chain), counterclockwise in the
    /// coordinates of the image (y down: clockwise on screen). The hull is written to <paramref name="hull"/>, twice as long
    /// as the points: the callers reuse the buffers.
    /// </summary>
    /// <returns>The number of points of the hull.</returns>
    public static int GetConvexHull(ReadOnlySpan<PointD> points, Span<PointD> hull)
    {
        if (points.Length < 3)
        {
            points.CopyTo(hull);
            return points.Length;
        }

        var count = 0;
        foreach (var pass in (ReadOnlySpan<bool>)[false, true])
        {
            var start = count;
            for (var i = 0; i < points.Length; i++)
            {
                var point = points[pass ? points.Length - 1 - i : i];
                while (count >= start + 2 && Cross(hull[count - 2], hull[count - 1], point) <= 0)
                {
                    count--;
                }

                hull[count++] = point;
            }

            count--;
        }

        return count;
    }

    /// <summary>Gets the rectangle of minimum area that contains a convex polygon: its 4 corners, in order around it.</summary>
    public static PointD[]? GetMinimumAreaRectangle(ReadOnlySpan<PointD> hull)
    {
        if (hull.Length < 3)
            return null;

        // The edge of the smallest rectangle and its extents along the edge and across it: the corners are computed once
        var bestArea = double.MaxValue;
        (PointD Origin, double Ux, double Uy, double MinU, double MaxU, double MinV, double MaxV)? best = null;
        for (var i = 0; i < hull.Length; i++)
        {
            var a = hull[i];
            var b = hull[(i + 1) % hull.Length];
            var length = a.DistanceTo(b);
            if (length < 1e-9)
                continue;

            var ux = (b.X - a.X) / length;
            var uy = (b.Y - a.Y) / length;
            double minU = double.MaxValue, maxU = double.MinValue, minV = double.MaxValue, maxV = double.MinValue;
            foreach (var point in hull)
            {
                var u = ((point.X - a.X) * ux) + ((point.Y - a.Y) * uy);
                var v = (-(point.X - a.X) * uy) + ((point.Y - a.Y) * ux);
                minU = Math.Min(minU, u);
                maxU = Math.Max(maxU, u);
                minV = Math.Min(minV, v);
                maxV = Math.Max(maxV, v);
            }

            var area = (maxU - minU) * (maxV - minV);
            if (area < bestArea)
            {
                bestArea = area;
                best = (a, ux, uy, minU, maxU, minV, maxV);
            }
        }

        if (best is not { } rectangle)
            return null;

        PointD At(double u, double v) => new(rectangle.Origin.X + (u * rectangle.Ux) - (v * rectangle.Uy), rectangle.Origin.Y + (u * rectangle.Uy) + (v * rectangle.Ux));
        return [At(rectangle.MinU, rectangle.MinV), At(rectangle.MaxU, rectangle.MinV), At(rectangle.MaxU, rectangle.MaxV), At(rectangle.MinU, rectangle.MaxV)];
    }

    /// <summary>
    /// Fits a quadrilateral to the edges of a symbol in a photograph, from a rough quadrilateral around it: rays from outside
    /// each side find the first dark pixel, and a line is fitted to the outermost of these edge points. The rays that cross
    /// a light module of an edge (the alternating sides of a Data Matrix symbol) go further, and are left out. The corners
    /// are the intersections of the lines of adjacent sides.
    /// </summary>
    /// <param name="image">The image.</param>
    /// <param name="corners">The rough quadrilateral.</param>
    /// <param name="outermost">
    /// <see langword="true"/> to search the outermost line of each side among the lines through two of its points, instead of
    /// starting from the line through all of them. It is slower, but the line does not settle on the modules behind the ones
    /// of an alternating side, which are half of the points: the long and narrow symbols need this accuracy.
    /// </param>
    /// <returns>The 4 corners, in the order of <paramref name="corners"/>, or <see langword="null"/> when an edge is not found.</returns>
    public static PointD[]? FitToEdges(BinaryImage image, PointD[] corners, bool outermost = false)
    {
        var center = GetCenter(corners);
        var lines = new (PointD Point, PointD Direction)[4];
        const int Rays = 40;
        var points = new List<PointD>(Rays);
        Span<double> residuals = stackalloc double[Rays];
        for (var side = 0; side < 4; side++)
        {
            var from = corners[side];
            var to = corners[(side + 1) % 4];
            var length = from.DistanceTo(to);
            if (length < 8)
                return null;

            // The normal to the side, toward the center
            var direction = new PointD((to.X - from.X) / length, (to.Y - from.Y) / length);
            var normal = new PointD(-direction.Y, direction.X);
            var middle = Lerp(from, to, 0.5);
            if (((center.X - middle.X) * normal.X) + ((center.Y - middle.Y) * normal.Y) < 0)
            {
                normal = new PointD(-normal.X, -normal.Y);
            }

            var outside = Math.Max(3, length * 0.05);
            var maximumDepth = outside + (length * 0.3);
            points.Clear();
            for (var i = 0; i < Rays; i++)
            {
                var start = Lerp(from, to, 0.08 + (0.84 * i / (Rays - 1)));
                for (var depth = -outside; depth < maximumDepth; depth += 0.5)
                {
                    var point = new PointD(start.X + (normal.X * depth), start.Y + (normal.Y * depth));
                    if (image.IsDark(point))
                    {
                        // A ray that starts on a dark pixel is not outside the symbol
                        if (depth > -outside)
                        {
                            points.Add(point);
                        }

                        break;
                    }
                }
            }

            if (points.Count < Rays / 4 || (outermost && !KeepOutermostPoints(points, normal)) || FitOuterLine(points, normal, residuals) is not { } line)
                return null;

            lines[side] = line;
        }

        var result = new PointD[4];
        for (var corner = 0; corner < 4; corner++)
        {
            if (Intersect(lines[(corner + 3) % 4], lines[corner]) is not { } intersection || intersection.DistanceTo(corners[corner]) > corners[corner].DistanceTo(center) * 0.5)
                return null;

            result[corner] = intersection;
        }

        return result;
    }

    // Keeps the points of the line that has the most points on it and almost none outside it (away from the normal)
    private static bool KeepOutermostPoints(List<PointD> points, PointD normal)
    {
        const double Tolerance = 0.8;
        var bestScore = 0;
        (PointD Point, PointD Normal) best = default;
        var minimumGap = points.Count / 4;
        for (var first = 0; first < points.Count; first++)
        {
            for (var second = first + minimumGap; second < points.Count; second++)
            {
                var (from, to) = (points[first], points[second]);
                var length = from.DistanceTo(to);
                if (length < 4)
                    continue;

                var lineNormal = new PointD(-(to.Y - from.Y) / length, (to.X - from.X) / length);
                if ((lineNormal.X * normal.X) + (lineNormal.Y * normal.Y) < 0)
                {
                    lineNormal = new PointD(-lineNormal.X, -lineNormal.Y);
                }

                var score = 0;
                foreach (var point in points)
                {
                    var depth = ((point.X - from.X) * lineNormal.X) + ((point.Y - from.Y) * lineNormal.Y);
                    score += depth < -Tolerance ? -3 : depth <= Tolerance ? 1 : 0;
                }

                if (score > bestScore)
                {
                    (bestScore, best) = (score, (from, lineNormal));
                }
            }
        }

        if (bestScore < 3)
            return false;

        points.RemoveAll(point => Math.Abs(((point.X - best.Point.X) * best.Normal.X) + ((point.Y - best.Point.Y) * best.Normal.Y)) > Tolerance);
        return true;
    }

    // A line through the points, refitted without the points that are too far inside it (toward the normal) a few times:
    // the points of the outer edge remain. The points that are too far inside are removed from the list.
    private static (PointD Point, PointD Direction)? FitOuterLine(List<PointD> points, PointD normal, Span<double> residuals)
    {
        (PointD Point, PointD Direction) line = default;
        for (var iteration = 0; iteration < 4; iteration++)
        {
            if (points.Count < 3)
                return null;

            line = FitLine(points);
            var lineNormal = new PointD(-line.Direction.Y, line.Direction.X);
            if ((lineNormal.X * normal.X) + (lineNormal.Y * normal.Y) < 0)
            {
                lineNormal = new PointD(-lineNormal.X, -lineNormal.Y);
            }

            // The mean of the absolute residuals, summed in the order of the points
            var sum = 0.0;
            for (var i = 0; i < points.Count; i++)
            {
                var residual = ((points[i].X - line.Point.X) * lineNormal.X) + ((points[i].Y - line.Point.Y) * lineNormal.Y);
                residuals[i] = residual;
                sum += Math.Abs(residual);
            }

            var spread = sum / points.Count;
            if (spread < 0.75)
                break;

            var kept = 0;
            for (var i = 0; i < points.Count; i++)
            {
                if (residuals[i] <= Math.Max(0.75, spread * 0.5))
                {
                    points[kept++] = points[i];
                }
            }

            points.RemoveRange(kept, points.Count - kept);
        }

        return line;
    }

    /// <summary>Gets the mean of points, summed in their order from the first one, as <c>Enumerable.Average</c> does.</summary>
    public static PointD GetCenter(ReadOnlySpan<PointD> points)
    {
        var x = points[0].X;
        var y = points[0].Y;
        for (var i = 1; i < points.Length; i++)
        {
            x += points[i].X;
            y += points[i].Y;
        }

        return new PointD(x / points.Length, y / points.Length);
    }

    // The line through points, by principal component analysis: the direction of the largest variance
    public static (PointD Point, PointD Direction) FitLine(List<PointD> points) => FitLine(CollectionsMarshal.AsSpan(points));

    public static (PointD Point, PointD Direction) FitLine(ReadOnlySpan<PointD> points)
    {
        // The means, summed in the order of the points from the first one, as Enumerable.Average does
        var meanX = points[0].X;
        var meanY = points[0].Y;
        for (var i = 1; i < points.Length; i++)
        {
            meanX += points[i].X;
            meanY += points[i].Y;
        }

        meanX /= points.Length;
        meanY /= points.Length;
        double xx = 0, xy = 0, yy = 0;
        foreach (var point in points)
        {
            var x = point.X - meanX;
            var y = point.Y - meanY;
            xx += x * x;
            xy += x * y;
            yy += y * y;
        }

        var angle = 0.5 * Math.Atan2(2 * xy, xx - yy);
        return (new PointD(meanX, meanY), new PointD(Math.Cos(angle), Math.Sin(angle)));
    }

    public static PointD? Intersect((PointD Point, PointD Direction) a, (PointD Point, PointD Direction) b)
    {
        var denominator = (a.Direction.X * b.Direction.Y) - (a.Direction.Y * b.Direction.X);
        if (Math.Abs(denominator) < 1e-6)
            return null;

        var t = (((b.Point.X - a.Point.X) * b.Direction.Y) - ((b.Point.Y - a.Point.Y) * b.Direction.X)) / denominator;
        return new PointD(a.Point.X + (t * a.Direction.X), a.Point.Y + (t * a.Direction.Y));
    }

    /// <summary>Returns whether a point is strictly inside a convex polygon whose vertices are in order (in either direction).</summary>
    public static bool IsInsideConvexPolygon(IReadOnlyList<PointD> polygon, PointD point)
    {
        var sign = 0;
        for (var i = 0; i < polygon.Count; i++)
        {
            var cross = Cross(polygon[i], polygon[(i + 1) % polygon.Count], point);
            var side = Math.Sign(cross);
            if (side == 0 || (sign != 0 && side != sign))
                return false;

            sign = side;
        }

        return sign != 0;
    }

    /// <summary>
    /// Indicates whether 4 corners, in order, are those of a convex quadrilateral. The transform of a square to another
    /// quadrilateral (concave, or whose sides cross) is not bounded: it sends points inside the square to infinity.
    /// </summary>
    public static bool IsConvexQuadrilateral(PointD[] corners)
    {
        var sign = 0;
        for (var i = 0; i < 4; i++)
        {
            var current = Math.Sign(Cross(corners[i], corners[(i + 1) % 4], corners[(i + 2) % 4]));
            if (current is 0 || (sign is not 0 && sign != current))
                return false;

            sign = current;
        }

        return true;
    }

    private static double Cross(PointD origin, PointD a, PointD b) => ((a.X - origin.X) * (b.Y - origin.Y)) - ((a.Y - origin.Y) * (b.X - origin.X));

    public static PointD Lerp(PointD a, PointD b, double t) => new(a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t));
}
