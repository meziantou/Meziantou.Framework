using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>
/// Finds the first ring of a list that contains another ring, without a test of every ring: a tree of the bounds of the
/// rings, whose nodes also have the range of the indexes of their rings.
/// </summary>
internal sealed class ShapefileRingIndex
{
    private const int NodeSize = 16;

    private readonly IReadOnlyList<ShapefileRing> _rings;
    private readonly ShapefileRingBudget _budget;

    // From the leaves (a ring each) to the root. The nodes of a level are the children of the ones of the next level.
    private readonly List<Node[]> _levels = [];

    public ShapefileRingIndex(IReadOnlyList<ShapefileRing> rings, ShapefileRingBudget budget)
    {
        _rings = rings;
        _budget = budget;
        if (rings.Count is 0)
            return;

        // The rings close to each other are in the same node, and the ones of the same place, such as nested rings, are sorted
        // by index
        var bounds = rings.Select(ring => ring.Bounds).ToArray();
        var level = Array.ConvertAll(PackedRTree.GetHilbertOrder(bounds), index => new Node(bounds[index], index, index));
        _levels.Add(level);
        while (level.Length > 1)
        {
            level = [.. level.Chunk(NodeSize).Select(nodes => nodes.Aggregate(Node.Union))];
            _levels.Add(level);
        }
    }

    /// <summary>Finds the ring of the smallest index, larger than <paramref name="afterIndex"/>, that contains a ring.</summary>
    /// <returns>The index of the ring, or -1.</returns>
    public int FindFirst(ShapefileRing inner, int afterIndex, bool containsSameRing)
    {
        var result = int.MaxValue;
        if (_levels.Count > 0)
        {
            Visit(_levels.Count - 1, 0);
        }

        return result is int.MaxValue ? -1 : result;

        void Visit(int level, int first)
        {
            _budget.Charge();
            var nodes = _levels[level];
            for (var i = first; i < Math.Min(first + NodeSize, nodes.Length); i++)
            {
                var node = nodes[i];
                if (node.MinIndex >= result || node.MaxIndex <= afterIndex || !Contains(node.Bounds, inner.Bounds))
                    continue;

                if (level > 0)
                {
                    Visit(level - 1, i * NodeSize);
                }
                else if (_rings[node.MinIndex].Contains(inner, containsSameRing, _budget))
                {
                    result = node.MinIndex;
                }
            }
        }
    }

    private static bool Contains(GeoBounds outer, GeoBounds inner) =>
        outer.West <= inner.West && outer.South <= inner.South && outer.East >= inner.East && outer.North >= inner.North;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Node(GeoBounds Bounds, int MinIndex, int MaxIndex)
    {
        public static Node Union(Node a, Node b) => new(
            new GeoBounds(Math.Min(a.Bounds.West, b.Bounds.West), Math.Min(a.Bounds.South, b.Bounds.South), Math.Max(a.Bounds.East, b.Bounds.East), Math.Max(a.Bounds.North, b.Bounds.North)),
            Math.Min(a.MinIndex, b.MinIndex),
            Math.Max(a.MaxIndex, b.MaxIndex));
    }
}
