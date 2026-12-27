using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>Finds the smallest contour that contains a point, without a test of every contour and of every edge: a tree of the bounds of the contours, and a tree of the rows of the edges of each large contour.</summary>
internal sealed class ContourIndex
{
    /// <summary>The number of vertices from which the edges of a contour are in a tree.</summary>
    private const int MinCountToIndexEdges = 32;

    private readonly List<(long X, long Y)[]> _contours;
    private readonly Int128[] _areas;

    // Complete binary trees: the children of the node i are the nodes 2i and 2i + 1, and the leaves are in the second half
    private readonly Bounds[] _nodes;
    private readonly int[] _order;
    private readonly Bounds[]?[] _edges;

    public ContourIndex(List<(long X, long Y)[]> contours, Int128[] areas)
    {
        _contours = contours;
        _areas = areas;
        _edges = new Bounds[]?[contours.Count];
        _order = [];
        _nodes = [];
        if (contours.Count == 0)
            return;

        // The contours close to each other are in the same nodes
        var bounds = contours.ConvertAll(contour => Bounds.Create(contour)).ToArray();
        _order = PackedRTree.GetHilbertOrder(Array.ConvertAll(bounds, item => new GeoBounds(item.MinX, item.MinY, item.MaxX, item.MaxY)));
        _nodes = CreateTree(Array.ConvertAll(_order, index => bounds[index]));
    }

    /// <summary>Finds the contour of the smallest area that contains a point, given in halves of a unit of the grid.</summary>
    /// <returns>The index of the contour, or -1.</returns>
    public int FindSmallest(long x, long y)
    {
        var best = -1;
        if (_nodes.Length > 0)
        {
            Visit(1);
        }

        return best;

        void Visit(int node)
        {
            ref readonly var bounds = ref _nodes[node];
            if (2 * bounds.MinX > x || 2 * bounds.MaxX < x || 2 * bounds.MinY > y || 2 * bounds.MaxY < y)
                return;

            var leaf = node - (_nodes.Length / 2);
            if (leaf < 0)
            {
                Visit(2 * node);
                Visit((2 * node) + 1);
                return;
            }

            var index = _order[leaf];
            var isSmaller = best < 0 || _areas[index] < _areas[best] || (_areas[index] == _areas[best] && index < best);
            if (isSmaller && Contains(index, x, y))
            {
                best = index;
            }
        }
    }

    /// <summary>Gets a value indicating whether a point, in halves of a unit of the grid, is inside a contour: the even-odd rule, exactly.</summary>
    private bool Contains(int index, long x, long y)
    {
        var contour = _contours[index];
        var inside = false;
        if (contour.Length < MinCountToIndexEdges)
        {
            for (var i = 0; i < contour.Length; i++)
            {
                inside ^= IsCrossed(contour, i, x, y);
            }

            return inside;
        }

        var edges = _edges[index] ??= CreateTree(contour.Select((point, i) => Bounds.Create([point, contour[(i + 1) % contour.Length]])).ToArray());
        Visit(1);
        return inside;

        void Visit(int node)
        {
            // An edge that is on one side of the row of the point is not crossed
            if (2 * edges[node].MinY > y || 2 * edges[node].MaxY <= y)
                return;

            var leaf = node - (edges.Length / 2);
            if (leaf < 0)
            {
                Visit(2 * node);
                Visit((2 * node) + 1);
            }
            else
            {
                inside ^= IsCrossed(contour, leaf, x, y);
            }
        }
    }

    /// <summary>Gets a value indicating whether an edge of a contour is crossed by the half line that goes to the right of a point.</summary>
    private static bool IsCrossed((long X, long Y)[] contour, int index, long x, long y)
    {
        var a = contour[index];
        var b = contour[index + 1 == contour.Length ? 0 : index + 1];
        var (ax, ay, bx, by) = (2 * a.X, 2 * a.Y, 2 * b.X, 2 * b.Y);
        if ((ay > y) == (by > y))
            return false;

        // x < ax + (y - ay) * (bx - ax) / (by - ay), multiplied by by - ay
        var left = (Int128)(x - ax) * (by - ay);
        var right = (Int128)(y - ay) * (bx - ax);
        return by > ay ? left < right : left > right;
    }

    private static Bounds[] CreateTree(Bounds[] leaves)
    {
        var leafCount = (int)BitOperations.RoundUpToPowerOf2((uint)leaves.Length);
        var nodes = new Bounds[leafCount * 2];
        leaves.CopyTo(nodes, leafCount);
        nodes.AsSpan(leafCount + leaves.Length).Fill(Bounds.Empty);
        for (var i = leafCount - 1; i > 0; i--)
        {
            nodes[i] = Bounds.Union(nodes[2 * i], nodes[(2 * i) + 1]);
        }

        return nodes;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Bounds(long MinX, long MinY, long MaxX, long MaxY)
    {
        // Half of the extreme values: the coordinates are doubled
        public static Bounds Empty => new(long.MaxValue / 2, long.MaxValue / 2, long.MinValue / 2, long.MinValue / 2);

        public static Bounds Create(ReadOnlySpan<(long X, long Y)> points)
        {
            var bounds = Empty;
            foreach (var (x, y) in points)
            {
                bounds = Union(bounds, new Bounds(x, y, x, y));
            }

            return bounds;
        }

        public static Bounds Union(in Bounds a, in Bounds b) => new(Math.Min(a.MinX, b.MinX), Math.Min(a.MinY, b.MinY), Math.Max(a.MaxX, b.MaxX), Math.Max(a.MaxY, b.MaxY));
    }
}
