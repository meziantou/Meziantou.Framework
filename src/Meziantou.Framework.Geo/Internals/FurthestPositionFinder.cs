using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>
/// Finds the position of a part of a line that is the furthest from a segment, without a test of every position: a tree
/// of the consecutive positions, with the bounds and the convex hull of each node.
/// </summary>
/// <remarks>
/// The distance to a segment is a convex function: over the positions of a node, it is not larger than its largest value
/// at the vertices of the hull. The result is the one of a test of every position, whose rounding errors are part of the bounds.
/// </remarks>
internal sealed class FurthestPositionFinder
{
    /// <summary>The number of positions of a leaf.</summary>
    public const int LeafLength = 16;

    /// <summary>The number of vertices over which a hull is not kept: its node is searched through its children.</summary>
    private const int MaxHullLength = 32;

    private readonly GeoPosition[] _positions;

    // A complete binary tree: the children of the node i are the nodes 2i and 2i + 1, and the leaves are in the second half
    private readonly Node[] _nodes;
    private readonly double _axisError;
    private readonly double _hullError;

    /// <param name="positions">The positions, whose coordinates are finite and not larger than <see cref="MaxCoordinate"/>.</param>
    public FurthestPositionFinder(GeoPosition[] positions)
    {
        _positions = positions;
        var leafCount = (int)BitOperations.RoundUpToPowerOf2((uint)((positions.Length + LeafLength - 1) / LeafLength));
        _nodes = new Node[leafCount * 2];
        for (var i = 0; i < leafCount; i++)
        {
            var start = Math.Min(i * LeafLength, positions.Length);
            _nodes[leafCount + i] = Node.Create(positions.AsSpan(start, Math.Min(LeafLength, positions.Length - start)));
        }

        for (var i = leafCount - 1; i > 0; i--)
        {
            _nodes[i] = Node.Union(_nodes[2 * i], _nodes[(2 * i) + 1]);
        }

        // The rounding errors of the distances, in units of the precision of the coordinates. The ones of the hull are
        // larger: a position on one of its edges can be a little out of it, at each level of the tree.
        var root = _nodes[1];
        var magnitude = Math.Max(Math.Max(Math.Abs(root.MinX), Math.Abs(root.MaxX)), Math.Max(Math.Abs(root.MinY), Math.Abs(root.MaxY)));
        _axisError = magnitude * 16 / (1L << 53);
        _hullError = magnitude * 512 / (1L << 53);
    }

    /// <summary>The largest coordinate whose square, and the products of its square, do not overflow.</summary>
    public const double MaxCoordinate = 1e70;

    /// <summary>Finds the position that is the furthest from the segment between two positions of the line, among the ones between them.</summary>
    /// <param name="start">The index of the start of the segment.</param>
    /// <param name="end">The index of the end of the segment.</param>
    /// <param name="squaredTolerance">The square of the distance that the result must be further than.</param>
    /// <returns>The index of the position, the first one when several are at the same distance, or -1.</returns>
    public int Find(int start, int end, double squaredTolerance)
    {
        var search = new Search(this, start, end, squaredTolerance);
        search.Visit(1, 0, _nodes.Length / 2, double.PositiveInfinity);
        return search.Index;
    }

    /// <summary>Gets a value that is not less than the squared distance to a segment that is computed for any position of a node.</summary>
    private double GetUpperBound(in Node node, in GeoPosition a, in GeoPosition b)
    {
        var max = 0.0;
        if (node.Hull is { } hull)
        {
            foreach (var point in hull)
            {
                max = Math.Max(max, GeoOperations.SquaredDistanceToSegment(point, a, b));
            }
        }
        else
        {
            max = Math.Max(
                Math.Max(GeoOperations.SquaredDistanceToSegment(new(node.MinX, node.MinY), a, b), GeoOperations.SquaredDistanceToSegment(new(node.MaxX, node.MinY), a, b)),
                Math.Max(GeoOperations.SquaredDistanceToSegment(new(node.MinX, node.MaxY), a, b), GeoOperations.SquaredDistanceToSegment(new(node.MaxX, node.MaxY), a, b)));
        }

        var distance = (Math.Sqrt(max) + _hullError) * (1 + 1e-14);
        var bound = distance * distance;

        // The distance to a segment along an axis is computed without error on the other axis: many positions, such as the
        // ones of a zigzag, can be exactly as far as each other, and the ones after the first one must be left out
        if (a.Latitude == b.Latitude)
            return Math.Min(bound, GetAxisBound(a.Longitude, b.Longitude, node.MinX, node.MaxX, a.Latitude, node.MinY, node.MaxY));

        if (a.Longitude == b.Longitude)
            return Math.Min(bound, GetAxisBound(a.Latitude, b.Latitude, node.MinY, node.MaxY, a.Longitude, node.MinX, node.MaxX));

        return bound;
    }

    private double GetAxisBound(double start, double end, double min, double max, double axis, double low, double high)
    {
        var along = Math.Max(0, Math.Max(Math.Min(start, end) - min, max - Math.Max(start, end))) + _axisError;
        var across = Math.Max(Math.Abs(axis - low), Math.Abs(axis - high));
        return (along * along) + (across * across);
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Search(FurthestPositionFinder finder, int start, int end, double squaredTolerance)
    {
        private double _max = squaredTolerance;

        public int Index { get; private set; } = -1;

        public void Visit(int nodeIndex, int firstLeaf, int leafCount, double bound)
        {
            var first = firstLeaf * LeafLength;
            if (first >= end || first + ((long)leafCount * LeafLength) <= start + 1 || !CanHaveFurther(first, bound))
                return;

            ref readonly var a = ref finder._positions[start];
            ref readonly var b = ref finder._positions[end];
            if (leafCount == 1)
            {
                var last = Math.Min(first + LeafLength, end);
                for (var i = Math.Max(first, start + 1); i < last; i++)
                {
                    var distance = GeoOperations.SquaredDistanceToSegment(finder._positions[i], a, b);
                    if (distance > _max || (distance == _max && i < Index))
                    {
                        _max = distance;
                        Index = i;
                    }
                }

                return;
            }

            var left = 2 * nodeIndex;
            var half = leafCount / 2;
            var leftBound = finder.GetUpperBound(finder._nodes[left], a, b);
            var rightBound = finder.GetUpperBound(finder._nodes[left + 1], a, b);
            if (rightBound > leftBound)
            {
                Visit(left + 1, firstLeaf + half, half, rightBound);
                Visit(left, firstLeaf, half, leftBound);
            }
            else
            {
                Visit(left, firstLeaf, half, leftBound);
                Visit(left + 1, firstLeaf + half, half, rightBound);
            }
        }

        private readonly bool CanHaveFurther(int first, double bound) => bound > _max || (bound == _max && first < Index);
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Node(double MinX, double MinY, double MaxX, double MaxY, GeoPosition[]? Hull)
    {
        public static Node Create(ReadOnlySpan<GeoPosition> positions)
        {
            var (minX, minY, maxX, maxY) = (double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
            foreach (ref readonly var position in positions)
            {
                minX = Math.Min(minX, position.Longitude);
                minY = Math.Min(minY, position.Latitude);
                maxX = Math.Max(maxX, position.Longitude);
                maxY = Math.Max(maxY, position.Latitude);
            }

            return new Node(minX, minY, maxX, maxY, GetHull(positions));
        }

        public static Node Union(in Node a, in Node b) => new(
            Math.Min(a.MinX, b.MinX),
            Math.Min(a.MinY, b.MinY),
            Math.Max(a.MaxX, b.MaxX),
            Math.Max(a.MaxY, b.MaxY),
            a.Hull is { } first && b.Hull is { } second ? GetHull([.. first, .. second]) : null);

        /// <summary>Gets the vertices of the convex hull of positions, or <see langword="null"/> when there are too many: Andrew's monotone chain.</summary>
        private static GeoPosition[]? GetHull(ReadOnlySpan<GeoPosition> positions)
        {
            if (positions.Length == 0)
                return [];

            var points = new (double X, double Y)[positions.Length];
            for (var i = 0; i < points.Length; i++)
            {
                points[i] = (positions[i].Longitude, positions[i].Latitude);
            }

            Array.Sort(points);
            var hull = new (double X, double Y)[points.Length + 1];
            var count = 0;
            for (var i = 0; i < points.Length; i++)
            {
                Add(points[i], minCount: 2);
            }

            var lowerCount = count + 1;
            for (var i = points.Length - 2; i >= 0; i--)
            {
                Add(points[i], lowerCount);
            }

            // The first position is there twice, unless it is alone
            count = Math.Max(1, count - 1);
            return count > MaxHullLength ? null : Array.ConvertAll(hull[..count], point => new GeoPosition(point.X, point.Y));

            void Add((double X, double Y) point, int minCount)
            {
                while (count >= minCount && !IsLeftTurn(hull[count - 2], hull[count - 1], point))
                {
                    count--;
                }

                hull[count++] = point;
            }

            static bool IsLeftTurn((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) => ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X)) > 0;
        }
    }
}
