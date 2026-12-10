using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>The convex hull of the positions of a geometry, on the longitudes and latitudes.</summary>
internal static class GeoConvexHull
{
    /// <summary>Computes the convex hull with the monotone chain algorithm of Andrew.</summary>
    public static GeoGeometry? GetConvexHull(GeoGeometry geometry)
    {
        ReadOnlySpan<GeoPosition> positions = GetSortedDistinctPositions(geometry);

        switch (positions.Length)
        {
            case 0:
                return null;
            case 1:
                return new GeoPoint(positions[0]);
        }

        var hull = new GeoPosition[2 * positions.Length];
        var count = 0;

        // The lower chain, from west to east, then the upper chain, from east to west: each one turns counter-clockwise
        foreach (var position in positions)
        {
            while (count >= 2 && Cross(hull[count - 2], hull[count - 1], position) <= 0)
            {
                count--;
            }

            hull[count++] = position;
        }

        var lowerCount = count + 1;
        for (var i = positions.Length - 2; i >= 0; i--)
        {
            while (count >= lowerCount && Cross(hull[count - 2], hull[count - 1], positions[i]) <= 0)
            {
                count--;
            }

            hull[count++] = positions[i];
        }

        // The last position is the first one: the ring is closed; a flat hull has its two ends only
        if (count <= 3)
            return new GeoLineString([hull[0], hull[1]]);

        return new GeoPolygon([hull[..count]]);
    }

    /// <summary>
    /// Gets the positions sorted by longitude then latitude, without the positions whose longitude and latitude are those of
    /// an earlier position: the same result as <c>DistinctBy((Longitude, Latitude)).OrderBy(Longitude).ThenBy(Latitude)</c>.
    /// </summary>
    private static Span<GeoPosition> GetSortedDistinctPositions(GeoGeometry geometry)
    {
        var visitor = new CollectVisitor(new GeoPosition[GeoPositionSpans.Count(geometry)]);
        GeoPositionSpans.Visit(geometry, ref visitor);
        var all = visitor.Positions;

        var keys = new SortKey[all.Length];
        for (var i = 0; i < keys.Length; i++)
        {
            keys[i] = new SortKey(all[i].Longitude, all[i].Latitude, i);
        }

        Array.Sort(keys);

        // The keys of equal coordinates are next to each other, the first position first: keep it only
        var result = new GeoPosition[all.Length];
        var count = 0;
        for (var i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            if (i > 0 && key.Longitude.Equals(keys[i - 1].Longitude) && key.Latitude.Equals(keys[i - 1].Latitude))
                continue;

            result[count++] = all[key.Index];
        }

        return result.AsSpan(0, count);
    }

    private static double Cross(GeoPosition o, GeoPosition a, GeoPosition b) => ((a.Longitude - o.Longitude) * (b.Latitude - o.Latitude)) - ((a.Latitude - o.Latitude) * (b.Longitude - o.Longitude));

    /// <summary>
    /// The coordinates of a position and its index. <see cref="Array.Sort(Array)"/> is not stable: the index is part of the
    /// key, so the positions of equal coordinates stay in their order and the first one is kept, as with <c>DistinctBy</c>.
    /// <see cref="double.CompareTo(double)"/> orders as <see cref="Comparer{T}.Default"/> (NaN first, -0.0 equal to 0.0), and
    /// it is 0 exactly when <see cref="double.Equals(double)"/> is true, as with the comparer of <c>DistinctBy</c>.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    [SuppressMessage("Design", "MA0097:A class that implements IComparable<T> or IComparable should override comparison operators", Justification = "Only sorted by Array.Sort, which compares by IComparable<T> without a delegate")]
    private readonly record struct SortKey(double Longitude, double Latitude, int Index) : IComparable<SortKey>
    {
        public int CompareTo(SortKey other)
        {
            var result = Longitude.CompareTo(other.Longitude);
            if (result is not 0)
                return result;

            result = Latitude.CompareTo(other.Latitude);
            if (result is not 0)
                return result;

            return Index.CompareTo(other.Index);
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct CollectVisitor(GeoPosition[] positions) : IGeoPositionSpanVisitor
    {
        private int _count;

        public readonly GeoPosition[] Positions => positions;

        public bool Visit(ReadOnlySpan<GeoPosition> span)
        {
            span.CopyTo(positions.AsSpan(_count));
            _count += span.Length;
            return true;
        }
    }
}
