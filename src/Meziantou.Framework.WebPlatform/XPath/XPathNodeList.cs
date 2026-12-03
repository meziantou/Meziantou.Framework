using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.XPath;

/// <summary>The nodes of a node-set result, stored in chunks that stay out of the large object heap.</summary>
internal readonly struct XPathNodeList
{
    private const int ChunkShift = 10;
    private const int ChunkMask = ChunkSize - 1;

    /// <summary>The number of nodes of a chunk (8 KB of references).</summary>
    public const int ChunkSize = 1 << ChunkShift;

    // A Node (a single node), a Node[] (at most ChunkSize nodes, exact size) or a Node[][] (full chunks, the last one
    // partially filled)
    private readonly object? _items;

    public XPathNodeList(Node node)
    {
        _items = node;
        Count = 1;
    }

    public XPathNodeList(Node[] nodes)
    {
        _items = nodes;
        Count = nodes.Length;
    }

    public XPathNodeList(Node[][] chunks, int count)
    {
        _items = chunks;
        Count = count;
    }

    public int Count { get; }

    /// <summary>Returns the node at the given index, or null when the index is out of range.</summary>
    public Node? GetNodeOrDefault(uint index)
    {
        if (index >= (uint)Count)
            return null;

        return _items switch
        {
            Node[] nodes => nodes[index],
            Node[][] chunks => chunks[index >> ChunkShift][index & ChunkMask],
            _ => (Node)_items!,
        };
    }
}
