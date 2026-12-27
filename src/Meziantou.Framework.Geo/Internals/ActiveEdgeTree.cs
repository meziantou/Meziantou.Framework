using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>The edges that a sweep line crosses, from left to right, with the sums of their winding counts: a randomized binary search tree (treap), whose operations take a logarithmic time.</summary>
/// <param name="capacity">The number of edges: they are given by their index.</param>
internal sealed class ActiveEdgeTree(int capacity)
{
    // The node of an edge is at its index plus one: 0 is no node
    private readonly Node[] _nodes = new Node[capacity + 1];

    /// <summary>Gets the edge at the top of the tree, or -1.</summary>
    public int Root { get; private set; } = -1;

    /// <summary>Gets the edge at the top of the edges on the left of an edge that are under it in the tree, or -1.</summary>
    public int GetLeft(int edge) => _nodes[edge + 1].Left - 1;

    /// <summary>Gets the edge at the top of the edges on the right of an edge that are under it in the tree, or -1.</summary>
    public int GetRight(int edge) => _nodes[edge + 1].Right - 1;

    /// <summary>Adds an edge under another one that has no edge on this side, or as the first edge when the parent is -1.</summary>
    public void Add(int edge, int parent, bool isLeft, int first, int second)
    {
        var index = edge + 1;
        _nodes[index] = new Node { Parent = parent + 1, Priority = GetPriority((uint)edge), First = first, Second = second, SumFirst = first, SumSecond = second };
        if (parent < 0)
        {
            Root = edge;
            return;
        }

        if (isLeft)
        {
            _nodes[parent + 1].Left = index;
        }
        else
        {
            _nodes[parent + 1].Right = index;
        }

        for (var ancestor = parent + 1; ancestor != 0; ancestor = _nodes[ancestor].Parent)
        {
            _nodes[ancestor].SumFirst += first;
            _nodes[ancestor].SumSecond += second;
        }

        while (_nodes[index].Parent != 0 && _nodes[_nodes[index].Parent].Priority < _nodes[index].Priority)
        {
            RotateUp(index);
        }
    }

    /// <summary>Removes an edge.</summary>
    public void Remove(int edge)
    {
        var index = edge + 1;
        while (_nodes[index].Left != 0 && _nodes[index].Right != 0)
        {
            var (left, right) = (_nodes[index].Left, _nodes[index].Right);
            RotateUp(_nodes[left].Priority > _nodes[right].Priority ? left : right);
        }

        var node = _nodes[index];
        Replace(node.Parent, index, node.Left != 0 ? node.Left : node.Right);
        for (var ancestor = node.Parent; ancestor != 0; ancestor = _nodes[ancestor].Parent)
        {
            _nodes[ancestor].SumFirst -= node.First;
            _nodes[ancestor].SumSecond -= node.Second;
        }
    }

    /// <summary>Gets the sums of the counts of the edges on the left of an edge.</summary>
    public (int First, int Second) GetSumsBefore(int edge)
    {
        var index = edge + 1;
        var first = _nodes[_nodes[index].Left].SumFirst;
        var second = _nodes[_nodes[index].Left].SumSecond;
        for (var parent = _nodes[index].Parent; parent != 0; index = parent, parent = _nodes[parent].Parent)
        {
            ref readonly var node = ref _nodes[parent];
            if (node.Right == index)
            {
                first += node.First + _nodes[node.Left].SumFirst;
                second += node.Second + _nodes[node.Left].SumSecond;
            }
        }

        return (first, second);
    }

    /// <summary>Exchanges a node and its parent, which keeps the order of the edges.</summary>
    private void RotateUp(int index)
    {
        var parent = _nodes[index].Parent;
        Replace(_nodes[parent].Parent, parent, index);
        int moved;
        if (_nodes[parent].Left == index)
        {
            moved = _nodes[index].Right;
            _nodes[parent].Left = moved;
            _nodes[index].Right = parent;
        }
        else
        {
            moved = _nodes[index].Left;
            _nodes[parent].Right = moved;
            _nodes[index].Left = parent;
        }

        if (moved != 0)
        {
            _nodes[moved].Parent = parent;
        }

        _nodes[parent].Parent = index;
        UpdateSums(parent);
        UpdateSums(index);
    }

    /// <summary>Puts a node, or none, at the place of another one under its parent.</summary>
    private void Replace(int parent, int index, int replacement)
    {
        if (parent == 0)
        {
            Root = replacement - 1;
        }
        else if (_nodes[parent].Left == index)
        {
            _nodes[parent].Left = replacement;
        }
        else
        {
            _nodes[parent].Right = replacement;
        }

        if (replacement != 0)
        {
            _nodes[replacement].Parent = parent;
        }
    }

    private void UpdateSums(int index)
    {
        ref var node = ref _nodes[index];
        node.SumFirst = node.First + _nodes[node.Left].SumFirst + _nodes[node.Right].SumFirst;
        node.SumSecond = node.Second + _nodes[node.Left].SumSecond + _nodes[node.Right].SumSecond;
    }

    // Mixes the bits of the index: the priorities do not follow the order of the edges, and are always the same
    private static uint GetPriority(uint value)
    {
        value = (value ^ (value >> 16)) * 0x45D9F3B;
        value = (value ^ (value >> 16)) * 0x45D9F3B;
        return value ^ (value >> 16);
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Node
    {
        public int Left;
        public int Right;
        public int Parent;
        public uint Priority;
        public int First;
        public int Second;

        /// <summary>The sums of the counts of the node and of the ones under it.</summary>
        public int SumFirst;
        public int SumSecond;
    }
}
