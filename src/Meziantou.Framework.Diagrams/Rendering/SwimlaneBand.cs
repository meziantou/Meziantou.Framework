using Meziantou.Framework.Diagrams.Layout;

namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>
/// The content of a lane, or of a cluster nested in a lane, across the flow: the nodes that are in no nested cluster, and a
/// band for each nested cluster, side by side so that no frame covers a node or a title of another band.
/// </summary>
internal sealed class SwimlaneBand
{
    private readonly GraphModel _model;
    private readonly bool _horizontal;
    private readonly List<SwimlaneBand> _items = [];
    private readonly List<List<GraphNode>> _stacks = [];
    private readonly double _order;

    private SwimlaneBand(GraphModel model, GraphCluster? cluster, List<GraphNode> nodes, IEnumerable<SwimlaneBand> children, Func<GraphNode, double> getRank, Func<GraphNode, double> getCross)
    {
        _model = model;
        _horizontal = model.Direction is LayoutDirection.LeftToRight or LayoutDirection.RightToLeft;
        Cluster = cluster;
        Nodes = nodes;
        _items.AddRange(children);
        if (_items.Count is 0)
        {
            foreach (var stack in nodes.GroupBy(node => Math.Round(getRank(node), 3, MidpointRounding.AwayFromZero)))
            {
                _stacks.Add([.. stack.OrderBy(getCross)]);
            }
        }
        else if (nodes.Count > 0)
        {
            _items.Add(new SwimlaneBand(model, cluster: null, nodes, [], getRank, getCross));
        }

        _items.Sort((a, b) => a._order.CompareTo(b._order));
        var all = AllNodes().ToList();
        _order = all.Count is 0 ? double.MaxValue : all.Average(getCross);
        ContentThickness = _items.Count is 0
            ? _stacks.Select(StackThickness).DefaultIfEmpty(0).Max()
            : _items.Sum(item => item.Thickness) + ((_items.Count - 1) * Gap);
        Thickness = cluster?.Parent is null
            ? ContentThickness
            : Math.Max(ContentThickness, _horizontal ? 0 : cluster.TitleWidth - (2 * model.ClusterPadding)) + (2 * model.ClusterPadding) + TitleThickness;
    }

    public GraphCluster? Cluster { get; }

    private List<GraphNode> Nodes { get; }

    /// <summary>Gets the size of the nodes and of the nested bands across the flow.</summary>
    public double ContentThickness { get; }

    /// <summary>Gets the size of the band across the flow, with the frame of a nested cluster.</summary>
    private double Thickness { get; }

    private double Gap => _model.NodeSeparation / 2;

    private double TitleThickness => _horizontal && Cluster?.Parent is not null ? Cluster.TitleSpace : 0;

    /// <summary>Creates the band of each lane, then the one of the nodes that are in no lane, if any.</summary>
    public static List<SwimlaneBand> CreateAll(GraphModel model, List<GraphCluster> lanes, Func<GraphNode, double> getRank, Func<GraphNode, double> getCross)
    {
        var nodesOf = model.Nodes.ToLookup(node => node.Cluster);
        var childrenOf = model.Clusters.ToLookup(cluster => cluster.Parent);
        var result = lanes.ConvertAll(Build);
        if (nodesOf.Contains(null))
        {
            result.Add(new SwimlaneBand(model, cluster: null, [.. nodesOf[null]], [], getRank, getCross));
        }

        return result;

        SwimlaneBand Build(GraphCluster cluster) => new(model, cluster, [.. nodesOf[cluster]], childrenOf[cluster].Select(Build), getRank, getCross);
    }

    /// <summary>Places the content in the middle of a space across the flow, and gives the nested clusters their rectangle.</summary>
    /// <param name="start">The start of the space.</param>
    /// <param name="size">The size of the space.</param>
    /// <param name="getRank">Returns the position of a node along the flow.</param>
    public void Place(double start, double size, Func<GraphNode, double> getRank)
    {
        foreach (var stack in _stacks)
        {
            var position = start + ((size - StackThickness(stack)) / 2);
            foreach (var node in stack)
            {
                var thickness = _horizontal ? node.Height : node.Width;
                var rank = getRank(node);
                var cross = position + (thickness / 2);
                (node.X, node.Y) = _horizontal ? (rank, cross) : (cross, rank);
                position += thickness + Gap;
            }
        }

        var cursor = start + ((size - ContentThickness) / 2);
        foreach (var item in _items)
        {
            if (item.Cluster is { } cluster)
            {
                var padding = _model.ClusterPadding;
                item.Place(cursor + padding + item.TitleThickness, item.Thickness - (2 * padding) - item.TitleThickness, getRank);
                var (rankStart, rankEnd) = item.GetRankExtent(getRank);
                cluster.Bounds = _horizontal
                    ? new SceneBounds(rankStart, cursor, rankEnd - rankStart, item.Thickness)
                    : new SceneBounds(cursor, rankStart, item.Thickness, rankEnd - rankStart);
            }
            else
            {
                item.Place(cursor, item.Thickness, getRank);
            }

            cursor += item.Thickness + Gap;
        }
    }

    /// <summary>Returns the start and the end of the content along the flow, with the frames of the nested clusters.</summary>
    public (double Start, double End) GetRankExtent(Func<GraphNode, double> getRank)
    {
        var start = double.PositiveInfinity;
        var end = double.NegativeInfinity;
        foreach (var node in Nodes)
        {
            var half = (_horizontal ? node.Width : node.Height) / 2;
            start = Math.Min(start, getRank(node) - half);
            end = Math.Max(end, getRank(node) + half);
        }

        foreach (var item in _items)
        {
            if (item.Cluster is null)
                continue;

            var (itemStart, itemEnd) = item.GetRankExtent(getRank);
            start = Math.Min(start, itemStart);
            end = Math.Max(end, itemEnd);
        }

        if (Cluster?.Parent is null)
            return (start, end);

        if (!double.IsFinite(start))
        {
            // An empty cluster is at the start of the flow
            start = end = _model.Nodes.Count is 0 ? 0 : _model.Nodes.Min(node => getRank(node) - ((_horizontal ? node.Width : node.Height) / 2));
        }

        start -= _model.ClusterPadding + (_horizontal ? 0 : Cluster.TitleSpace);
        end += _model.ClusterPadding;
        if (_horizontal && end - start < Cluster.TitleWidth)
        {
            var missing = Cluster.TitleWidth - (end - start);
            start -= missing / 2;
            end += missing / 2;
        }

        return (start, end);
    }

    private IEnumerable<GraphNode> AllNodes() => Nodes.Concat(_items.Where(item => item.Cluster is not null).SelectMany(item => item.AllNodes()));

    private double StackThickness(List<GraphNode> stack) => stack.Sum(node => _horizontal ? node.Height : node.Width) + ((stack.Count - 1) * Gap);
}
