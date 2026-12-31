namespace Meziantou.Framework.Json.Internals;

/// <summary>The nodes a query selects. The matches are created when they are read.</summary>
internal sealed class NodeList<TValue>
{
    private readonly SelectedNode<TValue>[] _nodes;

    /// <param name="nodes">The nodes. The array can be longer than <paramref name="count"/>.</param>
    /// <param name="count">The number of nodes.</param>
    /// <param name="paths">The locations of the nodes.</param>
    public NodeList(SelectedNode<TValue>[] nodes, int count, NodeLocations paths)
    {
        _nodes = nodes;
        Count = count;
        Paths = paths;
    }

    public int Count { get; }

    public NodeLocations Paths { get; }

    /// <summary>Gets whether an index is the one of a node.</summary>
    public bool Contains(int index) => (uint)index < (uint)Count;

    /// <summary>Gets a node, when the index is the one of a node.</summary>
    public bool TryGet(int index, out SelectedNode<TValue> node)
    {
        if (Contains(index))
        {
            node = _nodes[index];
            return true;
        }

        node = default;
        return false;
    }

    public SelectedNode<TValue> this[int index]
    {
        get
        {
            // The array can be longer than the list
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            return _nodes[index];
        }
    }
}
