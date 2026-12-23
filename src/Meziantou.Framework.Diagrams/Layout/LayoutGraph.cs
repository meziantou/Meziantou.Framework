using System.Diagnostics;

namespace Meziantou.Framework.Diagrams.Layout;

/// <summary>A compound multigraph laid out in layers, as dagre does: nodes, edges, and clusters that contain nodes.</summary>
internal sealed class LayoutGraph
{
    private int _nextId;

    public List<LayoutNode> Nodes { get; } = [];

    public List<LayoutEdge> Edges { get; } = [];

    public LayoutDirection Direction { get; set; }

    /// <summary>Gets or sets the space between two nodes of a rank.</summary>
    public double NodeSeparation { get; set; } = 50;

    /// <summary>Gets or sets the space between two ranks.</summary>
    public double RankSeparation { get; set; } = 50;

    /// <summary>Gets or sets the space between two edges, or an edge and a node, of a rank.</summary>
    public double EdgeSeparation { get; set; } = 20;

    /// <summary>Gets or sets the space between the border of a cluster and its content.</summary>
    public double ClusterPadding { get; set; } = 8;

    public double Width { get; internal set; }

    public double Height { get; internal set; }

    internal int NodeRankFactor { get; set; } = 1;

    internal LayoutNode? NestingRoot { get; set; }

    internal List<LayoutNode> DummyChains { get; } = [];

    internal int MaxRank { get; set; }

    /// <summary>Gets or sets the number of ranks removed before each rank by the compaction of a large graph, or <see langword="null"/>.</summary>
    internal int[]? RemovedRanks { get; set; }

    public LayoutNode AddNode(double width, double height, object? tag = null)
    {
        var node = new LayoutNode(_nextId++) { Width = width, Height = height, Tag = tag };
        Nodes.Add(node);
        return node;
    }

    public LayoutNode AddCluster(object? tag = null)
    {
        var node = AddNode(0, 0, tag);
        node.IsCluster = true;
        return node;
    }

    internal LayoutNode AddDummy(DummyKind kind, double width = 0, double height = 0)
    {
        var node = AddNode(width, height);
        node.Dummy = kind;
        return node;
    }

    public LayoutEdge AddEdge(LayoutNode v, LayoutNode w, object? tag = null)
    {
        var edge = new LayoutEdge(v, w) { Tag = tag };
        AddEdge(edge);
        return edge;
    }

    internal void AddEdge(LayoutEdge edge)
    {
        Edges.Add(edge);
        edge.V.OutEdges.Add(edge);
        edge.W.InEdges.Add(edge);
    }

    internal void RemoveEdge(LayoutEdge edge)
    {
        Edges.Remove(edge);
        edge.V.OutEdges.Remove(edge);
        edge.W.InEdges.Remove(edge);
    }

    /// <summary>
    /// Removes the edges that match <paramref name="match"/>, as <see cref="RemoveEdge"/> does for each of them, in a time
    /// linear in the size of the graph.
    /// </summary>
    internal void RemoveEdges(Func<LayoutEdge, bool> match)
    {
        var removed = new HashSet<LayoutEdge>();
        var nodes = new HashSet<LayoutNode>();
        foreach (var edge in Edges)
        {
            if (match(edge))
            {
                removed.Add(edge);
                nodes.Add(edge.V);
                nodes.Add(edge.W);
            }
        }

        if (removed.Count is 0)
            return;

        foreach (var node in nodes)
        {
            node.InEdges.RemoveAll(removed.Contains);
            node.OutEdges.RemoveAll(removed.Contains);
        }

        Edges.RemoveAll(removed.Contains);
    }

    /// <summary>
    /// Removes the nodes without children that match <paramref name="match"/>, and their edges, as <see cref="RemoveNode"/> does
    /// for each of them, in a time linear in the size of the graph.
    /// </summary>
    internal void RemoveLeafNodes(Func<LayoutNode, bool> match)
    {
        var removed = new HashSet<LayoutNode>();
        foreach (var node in Nodes)
        {
            if (match(node))
            {
                Debug.Assert(node.Children.Count is 0);
                removed.Add(node);
            }
        }

        if (removed.Count is 0)
            return;

        var parents = new HashSet<LayoutNode>();
        foreach (var node in removed)
        {
            foreach (var edge in node.InEdges)
            {
                if (!removed.Contains(edge.V))
                {
                    edge.V.OutEdges.Remove(edge);
                }
            }

            foreach (var edge in node.OutEdges)
            {
                if (!removed.Contains(edge.W))
                {
                    edge.W.InEdges.Remove(edge);
                }
            }

            node.InEdges.Clear();
            node.OutEdges.Clear();
            if (node.Parent is { } parent)
            {
                parents.Add(parent);
                node.Parent = null;
            }
        }

        foreach (var parent in parents)
        {
            parent.Children.RemoveAll(removed.Contains);
        }

        Edges.RemoveAll(edge => removed.Contains(edge.V) || removed.Contains(edge.W));
        Nodes.RemoveAll(removed.Contains);
    }

    internal void RemoveNode(LayoutNode node)
    {
        foreach (var edge in node.InEdges.ToArray())
        {
            RemoveEdge(edge);
        }

        foreach (var edge in node.OutEdges.ToArray())
        {
            RemoveEdge(edge);
        }

        node.Parent?.Children.Remove(node);
        foreach (var child in node.Children)
        {
            child.Parent = node.Parent;
            node.Parent?.Children.Add(child);
        }

        node.Children.Clear();
        node.Parent = null;
        Nodes.Remove(node);
    }

    public static void SetParent(LayoutNode node, LayoutNode? parent)
    {
        node.Parent?.Children.Remove(node);
        node.Parent = parent;
        parent?.Children.Add(node);
    }

    internal IEnumerable<LayoutNode> GetChildren(LayoutNode? node) => node is null ? Nodes.Where(n => n.Parent is null) : node.Children;
}
