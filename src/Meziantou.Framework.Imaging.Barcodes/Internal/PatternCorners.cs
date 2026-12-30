namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// Finds the corners of a square ring of a pattern of concentric squares (the finder pattern of a QR code, the bullseye
/// of an Aztec symbol) in a photograph, where the perspective makes it any convex quadrilateral: rays from the center
/// find the edge of the ring, and a line fitted to the edge points of each side gives the corners.
/// </summary>
internal static class PatternCorners
{
    private const int RayCount = 72;

    /// <summary>Gets the corners of the edge that rays from the center cross after a number of changes of color, clockwise in the image.</summary>
    /// <param name="image">The image.</param>
    /// <param name="center">The center of the pattern, which is in its center module.</param>
    /// <param name="moduleSize">The estimated size of a module, in pixels.</param>
    /// <param name="transitions">The number of changes of color from the center to the edge.</param>
    /// <returns>The 4 corners, or <see langword="null"/> when the edge does not look like a quadrilateral.</returns>
    public static PointD[]? Find(BinaryImage image, PointD center, double moduleSize, int transitions)
    {
        var centerIsDark = image.IsDark(center);
        var step = Math.Clamp(moduleSize / 8, 0.25, 1);

        // The edge is `transitions` - 0.5 modules from the center along the axes, √2 more at the corners; the perspective
        // can stretch it
        var maximum = moduleSize * (transitions + 1) * 2.5;
        Span<PointD> points = stackalloc PointD[RayCount];
        var count = 0;
        var pixels = image.Pixels;
        var width = image.Width;
        foreach (var (dx, dy) in Rays)
        {
            var isInside = IsRayInside(image, center, dx, dy, maximum);
            var dark = centerIsDark;
            var changes = 0;
            for (var distance = step; distance < maximum; distance += step)
            {
                var x = center.X + (dx * distance);
                var y = center.Y + (dy * distance);
                var isDark = isInside ? pixels[((int)y * width) + (int)x] is not 0 : image.IsDark(x, y);
                if (isDark == dark)
                    continue;

                dark = isDark;
                if (++changes == transitions)
                {
                    var edge = distance - (step / 2);
                    points[count++] = new PointD(center.X + (dx * edge), center.Y + (dy * edge));
                    break;
                }
            }
        }

        if (count < RayCount * 3 / 4)
            return null;

        return FitQuadrilateral(points[..count], center);
    }

    // The directions of the rays of Find, over a turn
    private static readonly PointD[] Rays = CreateRays();

    private static PointD[] CreateRays()
    {
        var rays = new PointD[RayCount];
        for (var i = 0; i < rays.Length; i++)
        {
            var angle = i * 2 * Math.PI / rays.Length;
            rays[i] = new PointD(Math.Cos(angle), Math.Sin(angle));
        }

        return rays;
    }

    // Whether the pixels along a ray are in the image, with a margin for the rounding: they are then read without checking each
    // position, and their coordinates, which are positive, are truncated
    private static bool IsRayInside(BinaryImage image, PointD center, double dx, double dy, double length)
    {
        return IsInside(center.X, center.Y) && IsInside(center.X + (dx * length), center.Y + (dy * length));

        bool IsInside(double x, double y) => x >= 1 && y >= 1 && x < image.Width - 1 && y < image.Height - 1;
    }

    // The directions of the rays of GetSquareness, over a turn
    private static readonly PointD[] SquarenessRays = CreateSquarenessRays();

    private static PointD[] CreateSquarenessRays()
    {
        var rays = new PointD[16];
        for (var i = 0; i < rays.Length; i++)
        {
            var angle = (i + 0.5) * 2 * Math.PI / rays.Length;
            rays[i] = new PointD(Math.Cos(angle), Math.Sin(angle));
        }

        return rays;
    }

    /// <summary>
    /// Gets the share of the rays from the center of a finder pattern that cross its edges at the expected distances. The edges
    /// are concentric squares of 3, 5 and 7 modules: along any ray, their distances to the center are in these proportions,
    /// however the symbol is turned, and stretched by the perspective. The patterns that the noise and the textures draw have
    /// these proportions along a row and a column, rarely in the other directions.
    /// </summary>
    public static double GetSquareness(BinaryImage image, PointD center, double moduleSize)
    {
        var step = Math.Clamp(moduleSize / 4, 0.25, 1);
        var maximum = moduleSize * 9;
        var matches = 0;
        var pixels = image.Pixels;
        var width = image.Width;
        foreach (var ray in SquarenessRays)
        {
            var isInside = IsRayInside(image, center, ray.X, ray.Y, maximum);
            var (first, second) = (0d, 0d);
            var changes = 0;
            var dark = true;
            for (var distance = step; distance < maximum; distance += step)
            {
                var x = center.X + (ray.X * distance);
                var y = center.Y + (ray.Y * distance);
                if ((isInside ? pixels[((int)y * width) + (int)x] is not 0 : image.IsDark(x, y)) == dark)
                    continue;

                dark = !dark;
                var edge = distance - (step / 2);
                if (++changes is 1)
                {
                    first = edge;
                }
                else if (changes is 2)
                {
                    second = edge;
                }
                else
                {
                    // An edge is measured to a pixel or so, and the blur and the ink move it by a part of a module
                    var unit = edge / 7;
                    var tolerance = 0.75 + (unit * 0.6);
                    if (Math.Abs(first - (3 * unit)) <= tolerance && Math.Abs(second - (5 * unit)) <= tolerance)
                    {
                        matches++;
                    }

                    break;
                }
            }
        }

        return matches / (double)SquarenessRays.Length;
    }

    // The loops pick the first point of the largest or smallest value, and compare the values as Enumerable.MaxBy,
    // Enumerable.MinBy and Enumerable.OrderBy do (double.CompareTo)
    private static PointD[]? FitQuadrilateral(ReadOnlySpan<PointD> points, PointD center)
    {
        // Rough corners: the farthest point from the center, the farthest from it, then the farthest on each side of the
        // diagonal between them
        var c0 = points[GetFarthest(points, center)];
        var c2 = points[GetFarthest(points, c0)];
        var dx = c2.X - c0.X;
        var dy = c2.Y - c0.Y;
        double Side(PointD point) => (dx * (point.Y - c0.Y)) - (dy * (point.X - c0.X));
        var (c1, c1Side, hasPositive) = (default(PointD), 0d, false);
        var (c3, c3Side, hasNegative) = (default(PointD), 0d, false);
        foreach (var point in points)
        {
            var side = Side(point);
            if (side > 0 && (!hasPositive || side.CompareTo(c1Side) > 0))
            {
                (c1, c1Side, hasPositive) = (point, side, true);
            }
            else if (side < 0 && (!hasNegative || side.CompareTo(c3Side) < 0))
            {
                (c3, c3Side, hasNegative) = (point, side, true);
            }
        }

        if (!hasPositive || !hasNegative)
            return null;

        // Clockwise in the image (y down): the angles from the center increase. A stable insertion sort of the 4 corners.
        Span<PointD> ordered = [c0, c1, c2, c3];
        Span<double> angles = stackalloc double[4];
        for (var i = 0; i < 4; i++)
        {
            angles[i] = Math.Atan2(ordered[i].Y - center.Y, ordered[i].X - center.X);
        }

        for (var i = 1; i < 4; i++)
        {
            var (corner, angle) = (ordered[i], angles[i]);
            var j = i - 1;
            for (; j >= 0 && angles[j].CompareTo(angle) > 0; j--)
            {
                (ordered[j + 1], angles[j + 1]) = (ordered[j], angles[j]);
            }

            (ordered[j + 1], angles[j + 1]) = (corner, angle);
        }

        // Each side: a line through the edge points between its two corners, away from the corners where the edge is
        // rounded by the blur
        Span<(PointD Point, PointD Direction)?> lines = stackalloc (PointD Point, PointD Direction)?[4];
        Span<PointD> sidePoints = stackalloc PointD[points.Length];
        for (var side = 0; side < 4; side++)
        {
            var from = ordered[side];
            var to = ordered[(side + 1) % 4];
            var length = from.DistanceTo(to);
            if (length < 2)
                return null;

            var sideCount = 0;
            foreach (var point in points)
            {
                // The projection on the side, and the distance to it
                var t = (((point.X - from.X) * (to.X - from.X)) + ((point.Y - from.Y) * (to.Y - from.Y))) / (length * length);
                var distance = Math.Abs(((to.X - from.X) * (point.Y - from.Y)) - ((to.Y - from.Y) * (point.X - from.X))) / length;
                if (t is > 0.15 and < 0.85 && distance < length * 0.15)
                {
                    sidePoints[sideCount++] = point;
                }
            }

            lines[side] = sideCount >= 3 ? Geometry.FitLine(sidePoints[..sideCount]) : null;
        }

        var result = new PointD[4];
        for (var corner = 0; corner < 4; corner++)
        {
            // The corner between the side before it and the side after it
            var before = lines[(corner + 3) % 4];
            var after = lines[corner];
            result[corner] = before is { } a && after is { } b && Geometry.Intersect(a, b) is { } intersection && intersection.DistanceTo(ordered[corner]) < ordered[corner].DistanceTo(center) * 0.5
                ? intersection
                : ordered[corner];
        }

        return Geometry.IsConvexQuadrilateral(result) ? result : null;
    }

    private static int GetFarthest(ReadOnlySpan<PointD> points, PointD from)
    {
        var best = 0;
        var bestDistance = points[0].DistanceTo(from);
        for (var i = 1; i < points.Length; i++)
        {
            var distance = points[i].DistanceTo(from);
            if (distance.CompareTo(bestDistance) > 0)
            {
                (best, bestDistance) = (i, distance);
            }
        }

        return best;
    }

    /// <summary>
    /// Matches the corners of a pattern with the corners of a square in module coordinates: the corner whose offset from
    /// the center is (-, -) along the axes of the symbol is the top-left one, and so on.
    /// </summary>
    /// <param name="corners">The corners of the pattern in the image.</param>
    /// <param name="center">The center of the pattern in the image.</param>
    /// <param name="u">The direction of the columns of the symbol in the image.</param>
    /// <param name="v">The direction of the rows of the symbol in the image.</param>
    /// <returns>The corners in the order (-, -), (+, -), (+, +), (-, +), or <see langword="null"/> when two corners are on the same side.</returns>
    public static PointD[]? MatchToAxes(PointD[] corners, PointD center, PointD u, PointD v)
    {
        var determinant = (u.X * v.Y) - (u.Y * v.X);
        if (Math.Abs(determinant) < 1e-9)
            return null;

        var result = new PointD?[4];
        foreach (var corner in corners)
        {
            // Solve corner - center = a u + b v
            var x = corner.X - center.X;
            var y = corner.Y - center.Y;
            var a = ((x * v.Y) - (y * v.X)) / determinant;
            var b = ((u.X * y) - (u.Y * x)) / determinant;
            var index = (a, b) switch
            {
                ( < 0, < 0) => 0,
                ( >= 0, < 0) => 1,
                ( >= 0, >= 0) => 2,
                _ => 3,
            };

            if (result[index] is not null)
                return null;

            result[index] = corner;
        }

        return [result[0]!.Value, result[1]!.Value, result[2]!.Value, result[3]!.Value];
    }
}
