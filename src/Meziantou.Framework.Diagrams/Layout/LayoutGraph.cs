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
        var removed = new List<LayoutEdge>();
        foreach (var edge in Edges)
        {
            if (match(edge))
            {
                edge.IsRemoved = true;
                removed.Add(edge);
            }
        }

        RemoveMarkedEdges(removed);
    }

    /// <summary>Removes the edges whose <see cref="LayoutEdge.IsRemoved"/> is set, and resets it.</summary>
    internal void RemoveMarkedEdges(List<LayoutEdge> removed)
    {
        if (removed.Count is 0)
            return;

        foreach (var edge in removed)
        {
            edge.V.HasRemovedEdges = true;
            edge.W.HasRemovedEdges = true;
        }

        foreach (var edge in removed)
        {
            RemoveFromNode(edge.V);
            RemoveFromNode(edge.W);
        }

        Edges.RemoveAll(IsRemovedEdge);
        foreach (var edge in removed)
        {
            edge.IsRemoved = false;
        }

        // The first edge of a node removes all of them
        static void RemoveFromNode(LayoutNode node)
        {
            if (!node.HasRemovedEdges)
                return;

            node.HasRemovedEdges = false;
            node.InEdges.RemoveAll(IsRemovedEdge);
            node.OutEdges.RemoveAll(IsRemovedEdge);
        }
    }

    private static readonly Predicate<LayoutEdge> IsRemovedEdge = edge => edge.IsRemoved;

    private static readonly Predicate<LayoutNode> IsRemovedNode = node => node.IsRemoved;

    /// <summary>
    /// Removes the nodes without children that match <paramref name="match"/>, and their edges, as <see cref="RemoveNode"/> does
    /// for each of them, in a time linear in the size of the graph.
    /// </summary>
    internal void RemoveLeafNodes(Func<LayoutNode, bool> match)
    {
        var removed = new List<LayoutNode>();
        foreach (var node in Nodes)
        {
            if (match(node))
            {
                Debug.Assert(node.Children.Count is 0);
                node.IsRemoved = true;
                removed.Add(node);
            }
        }

        if (removed.Count is 0)
            return;

        HashSet<LayoutNode>? parents = null;
        foreach (var node in removed)
        {
            foreach (var edge in node.InEdges)
            {
                if (!edge.V.IsRemoved)
                {
                    edge.V.OutEdges.Remove(edge);
                }
            }

            foreach (var edge in node.OutEdges)
            {
                if (!edge.W.IsRemoved)
                {
                    edge.W.InEdges.Remove(edge);
                }
            }

            node.InEdges.Clear();
            node.OutEdges.Clear();
            if (node.Parent is { } parent)
            {
                (parents ??= []).Add(parent);
                node.Parent = null;
            }
        }

        if (parents is not null)
        {
            foreach (var parent in parents)
            {
                parent.Children.RemoveAll(IsRemovedNode);
            }
        }

        Edges.RemoveAll(edge => edge.V.IsRemoved || edge.W.IsRemoved);
        Nodes.RemoveAll(IsRemovedNode);
        foreach (var node in removed)
        {
            node.IsRemoved = false;
        }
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
