namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The ordering of the planes of a 3D rendering context (https://drafts.csswg.org/css-transforms-2/#3d-rendering-contexts: "the
/// final value of a pixel is determined by the depth of the planes at that pixel"): as the compositors of the browsers, the
/// polygons of the planes are sorted with a binary space partitioning tree, and the polygons that intersect a plane are split
/// along it, so that they are painted from the farthest to the nearest (the viewer looks along the negative z axis). The
/// polygons in the same plane keep their painting order.
/// </summary>
internal static class PlaneSorting
{
    private const double Epsilon = 1e-6;

    /// <summary>A convex polygon of a plane: its vertices after the transform of the context (x, y, z) and in the coordinates of the plane (local x, y).</summary>
    internal sealed class Polygon(int plane, List<(double X, double Y, double Z)> points, List<PhysicalOffset> local, bool isSplit)
    {
        /// <summary>The index of the plane.</summary>
        public int Plane { get; } = plane;

        public List<(double X, double Y, double Z)> Points { get; } = points;

        /// <summary>The vertices in the coordinates of the plane (the clip of a split polygon).</summary>
        public List<PhysicalOffset> Local { get; } = local;

        /// <summary>Whether the polygon is a part of the polygon of its plane.</summary>
        public bool IsSplit { get; } = isSplit;
    }

    /// <summary>
    /// Returns the polygon of a rectangle of a plane mapped by a 4x4 matrix, or null when a vertex is behind the viewer (w ≤ 0).
    /// </summary>
    public static Polygon? CreatePolygon(int plane, PhysicalRect rect, ReadOnlySpan<double> m)
    {
        var points = new List<(double X, double Y, double Z)>(4);
        var local = new List<PhysicalOffset>(4) { new(rect.Left, rect.Top), new(rect.Right, rect.Top), new(rect.Right, rect.Bottom), new(rect.Left, rect.Bottom) };
        foreach (var point in local)
        {
            var x = (m[0] * point.X) + (m[4] * point.Y) + m[12];
            var y = (m[1] * point.X) + (m[5] * point.Y) + m[13];
            var z = (m[2] * point.X) + (m[6] * point.Y) + m[14];
            var w = (m[3] * point.X) + (m[7] * point.Y) + m[15];
            if (w <= Epsilon)
                return null;

            points.Add((x / w, y / w, z / w));
        }

        return new Polygon(plane, points, local, isSplit: false);
    }

    /// <summary>
    /// Returns the polygons in painting order (from the farthest). <paramref name="toLocal"/> maps a point of the context to the
    /// coordinates of a plane (the vertices of the split polygons). Each split of a polygon takes the cost of its plane from
    /// <paramref name="splitBudget"/>: the method returns null, and the budget does not change, when it is exceeded. Each split also
    /// takes 1 from <paramref name="splitCountBudget"/>, even when the method returns null: it is the work of the sort.
    /// </summary>
    public static List<Polygon>? Sort(List<Polygon> polygons, Func<int, double, double, PhysicalOffset?> toLocal, Func<int, int> getSplitCost, ref long splitBudget, ref long splitCountBudget)
    {
        var result = new List<Polygon>(polygons.Count);
        var budget = splitBudget;
        if (!Sort(polygons, toLocal, getSplitCost, ref budget, ref splitCountBudget, result, depth: 0))
            return null;

        splitBudget = budget;
        return result;
    }

    private static bool Sort(List<Polygon> polygons, Func<int, double, double, PhysicalOffset?> toLocal, Func<int, int> getSplitCost, ref long splitBudget, ref long splitCountBudget, List<Polygon> output, int depth)
    {
        if (polygons.Count == 0)
            return true;

        // The splitter is the first polygon that is not degenerate (a polygon seen edge-on is invisible: it keeps its order)
        var splitterIndex = polygons.FindIndex(polygon => GetPlane(polygon) is not null);
        if (splitterIndex < 0 || depth > 64)
        {
            output.AddRange(polygons);
            return true;
        }

        var (normal, d) = GetPlane(polygons[splitterIndex])!.Value;
        var front = new List<Polygon>();
        var back = new List<Polygon>();
        var coplanar = new List<Polygon>();
        foreach (var polygon in polygons)
        {
            var hasFront = false;
            var hasBack = false;
            foreach (var point in polygon.Points)
            {
                var distance = Distance(normal, d, point);
                hasFront |= distance > Epsilon;
                hasBack |= distance < -Epsilon;
            }

            if (hasFront && hasBack)
            {
                if (splitCountBudget <= 0)
                    return false;

                splitCountBudget--;
                splitBudget -= getSplitCost(polygon.Plane);
                if (splitBudget < 0)
                    return false;

                Split(polygon, normal, d, toLocal, front, back);
            }
            else if (hasFront)
            {
                front.Add(polygon);
            }
            else if (hasBack)
            {
                back.Add(polygon);
            }
            else
            {
                coplanar.Add(polygon);
            }
        }

        // The viewer is on the side of positive z: the half-space it is in is painted last
        var viewerInFront = normal.Z >= 0;
        if (!Sort(viewerInFront ? back : front, toLocal, getSplitCost, ref splitBudget, ref splitCountBudget, output, depth + 1))
            return false;

        output.AddRange(coplanar);
        return Sort(viewerInFront ? front : back, toLocal, getSplitCost, ref splitBudget, ref splitCountBudget, output, depth + 1);
    }

    private static double Distance((double X, double Y, double Z) normal, double d, (double X, double Y, double Z) point) => (normal.X * point.X) + (normal.Y * point.Y) + (normal.Z * point.Z) + d;

    /// <summary>Returns the plane of a polygon (its unit normal and its distance to the origin), or null when the polygon is degenerate.</summary>
    private static ((double X, double Y, double Z) Normal, double D)? GetPlane(Polygon polygon)
    {
        var points = polygon.Points;
        if (points.Count < 3)
            return null;

        // Newell's method: robust for the polygons whose first vertices are aligned
        double nx = 0, ny = 0, nz = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            nx += (a.Y - b.Y) * (a.Z + b.Z);
            ny += (a.Z - b.Z) * (a.X + b.X);
            nz += (a.X - b.X) * (a.Y + b.Y);
        }

        var length = Math.Sqrt((nx * nx) + (ny * ny) + (nz * nz));
        if (length < Epsilon)
            return null;

        var normal = (nx / length, ny / length, nz / length);
        var p = points[0];
        return (normal, -((normal.Item1 * p.X) + (normal.Item2 * p.Y) + (normal.Item3 * p.Z)));
    }

    /// <summary>
    /// Returns the clip of a split polygon in the coordinates of its plane: the intersection of the half-planes of the edges created
    /// by the splits, within <paramref name="rect"/> (the rectangle of the polygon of the plane) extended by <paramref name="margin"/>.
    /// The edges of the rectangle do not clip (the content is in the rectangle): as in Blink, only the edges created by the splits
    /// are not antialiased.
    /// </summary>
    public static List<PhysicalOffset> GetSplitClip(Polygon polygon, PhysicalRect rect, double margin)
    {
        var local = polygon.Local;
        double centerX = 0, centerY = 0;
        foreach (var point in local)
        {
            centerX += point.X;
            centerY += point.Y;
        }

        centerX /= local.Count;
        centerY /= local.Count;
        var clip = new List<PhysicalOffset>
        {
            new(rect.Left - margin, rect.Top - margin),
            new(rect.Right + margin, rect.Top - margin),
            new(rect.Right + margin, rect.Bottom + margin),
            new(rect.Left - margin, rect.Bottom + margin),
        };

        var tolerance = 1e-3 * Math.Max(1, Math.Max(rect.Width, rect.Height));
        for (var i = 0; i < local.Count && clip.Count >= 3; i++)
        {
            var a = local[i];
            var b = local[(i + 1) % local.Count];
            if (IsOnSameSide(a, b))
                continue;

            // The half-plane of the edge that contains the polygon: (p - a) × (b - a) has the sign of its center
            var sign = Math.Sign(Cross(a, b, centerX, centerY));
            if (sign == 0)
                continue;

            var clipped = new List<PhysicalOffset>(clip.Count + 1);
            for (var j = 0; j < clip.Count; j++)
            {
                var p = clip[j];
                var q = clip[(j + 1) % clip.Count];
                var dp = sign * Cross(a, b, p.X, p.Y);
                var dq = sign * Cross(a, b, q.X, q.Y);
                if (dp >= 0)
                {
                    clipped.Add(p);
                }

                if ((dp > 0 && dq < 0) || (dp < 0 && dq > 0))
                {
                    var t = dp / (dp - dq);
                    clipped.Add(new PhysicalOffset(p.X + ((q.X - p.X) * t), p.Y + ((q.Y - p.Y) * t)));
                }
            }

            clip = clipped;
        }

        return clip;

        bool IsOnSameSide(PhysicalOffset a, PhysicalOffset b)
            => (Math.Abs(a.X - rect.Left) <= tolerance && Math.Abs(b.X - rect.Left) <= tolerance)
            || (Math.Abs(a.X - rect.Right) <= tolerance && Math.Abs(b.X - rect.Right) <= tolerance)
            || (Math.Abs(a.Y - rect.Top) <= tolerance && Math.Abs(b.Y - rect.Top) <= tolerance)
            || (Math.Abs(a.Y - rect.Bottom) <= tolerance && Math.Abs(b.Y - rect.Bottom) <= tolerance);

        static double Cross(PhysicalOffset a, PhysicalOffset b, double x, double y) => ((x - a.X) * (b.Y - a.Y)) - ((y - a.Y) * (b.X - a.X));
    }

    /// <summary>Splits a polygon along a plane (Sutherland-Hodgman); the new vertices are mapped to the coordinates of the plane of the polygon.</summary>
    private static void Split(Polygon polygon, (double X, double Y, double Z) normal, double d, Func<int, double, double, PhysicalOffset?> toLocal, List<Polygon> front, List<Polygon> back)
    {
        var frontPoints = new List<(double X, double Y, double Z)>();
        var frontLocal = new List<PhysicalOffset>();
        var backPoints = new List<(double X, double Y, double Z)>();
        var backLocal = new List<PhysicalOffset>();
        var points = polygon.Points;
        for (var i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            var localA = polygon.Local[i];
            var localB = polygon.Local[(i + 1) % points.Count];
            var da = Distance(normal, d, a);
            var db = Distance(normal, d, b);
            if (da >= -Epsilon)
            {
                frontPoints.Add(a);
                frontLocal.Add(localA);
            }

            if (da <= Epsilon)
            {
                backPoints.Add(a);
                backLocal.Add(localA);
            }

            if ((da > Epsilon && db < -Epsilon) || (da < -Epsilon && db > Epsilon))
            {
                var t = da / (da - db);
                var point = (a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t), a.Z + ((b.Z - a.Z) * t));

                // The point of the edge in the coordinates of the plane (the transform may be projective: not a linear interpolation)
                var local = toLocal(polygon.Plane, point.Item1, point.Item2) ?? new PhysicalOffset(localA.X + ((localB.X - localA.X) * t), localA.Y + ((localB.Y - localA.Y) * t));
                frontPoints.Add(point);
                frontLocal.Add(local);
                backPoints.Add(point);
                backLocal.Add(local);
            }
        }

        if (frontPoints.Count >= 3)
        {
            front.Add(new Polygon(polygon.Plane, frontPoints, frontLocal, isSplit: true));
        }

        if (backPoints.Count >= 3)
        {
            back.Add(new Polygon(polygon.Plane, backPoints, backLocal, isSplit: true));
        }
    }
}
