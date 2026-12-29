using System.Runtime.InteropServices;
using Meziantou.Framework.Diagrams.Layout;

namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>
/// Routes the edges between the lanes. An edge follows the flow, with a turn halfway between its ends; when a node is in
/// its way, it goes along the border of the lane of its source instead, each edge on its own track.
/// </summary>
internal sealed class SwimlaneRouter
{
    private const double MinTrackSize = 12;
    private const double CornerSize = 6;
    private readonly GraphModel _model;
    private readonly bool _horizontal;
    private readonly List<RankBand> _ranks = [];
    private readonly Dictionary<GraphNode, int> _rankIndices = [];

    public SwimlaneRouter(GraphModel model)
    {
        _model = model;
        _horizontal = model.Direction is LayoutDirection.LeftToRight or LayoutDirection.RightToLeft;
        foreach (var rank in model.Nodes.GroupBy(node => Math.Round(Rank(node.Center), 3, MidpointRounding.AwayFromZero)).OrderBy(rank => rank.Key))
        {
            foreach (var node in rank)
            {
                _rankIndices[node] = _ranks.Count;
            }

            _ranks.Add(new RankBand(
                rank.Min(node => Rank(node.Center) - (RankSize(node) / 2)),
                rank.Max(node => Rank(node.Center) + (RankSize(node) / 2)),
                [.. rank.OrderBy(node => Cross(node.Center))]));
        }
    }

    /// <summary>Returns the size across the flow of the track of an edge that goes along the border of a lane.</summary>
    public double GetTrackSize(GraphEdge edge) => edge.Label is { IsEmpty: false } label ? Math.Max(MinTrackSize, (_horizontal ? label.Height : label.Width) + 12) : MinTrackSize;

    /// <summary>Gives an edge its points and the position of its label.</summary>
    /// <returns><see langword="false"/> when nodes are in the way of the edge, which then needs a track.</returns>
    public bool TryRoute(GraphEdge edge)
    {
        SetRoute(edge, RouteAlongFlow(edge));
        if (edge.Source is not { } source || edge.Target is not { } target || source == target || edge.Invisible || edge.Points.Count < 2 || IsClear(edge))
            return true;

        var sourceIndex = _rankIndices[source];
        var targetIndex = _rankIndices[target];
        if (Math.Abs(sourceIndex - targetIndex) <= 1)
        {
            // Nothing is between the ranks: the edge goes across the lanes there
            var rank = sourceIndex == targetIndex ? GapAfter(sourceIndex, 0.5) : GapAfter(Math.Min(sourceIndex, targetIndex), 0.5);
            SetRoute(edge, RouteAcross(source, target, rank));
            return true;
        }

        var forward = targetIndex > sourceIndex;
        foreach (var rank in new[] { ExitRank(sourceIndex, forward, 0.5), EntryRank(targetIndex, forward, 0.5) })
        {
            SetRoute(edge, RouteAcross(source, target, rank));
            if (IsClear(edge))
                return true;
        }

        return false;
    }

    /// <summary>Gives an edge its points and the position of its label, along a track.</summary>
    /// <param name="edge">The edge.</param>
    /// <param name="track">The position of the track across the flow.</param>
    /// <param name="index">The index of the track in the lane, from the nodes.</param>
    public void RouteOnTrack(GraphEdge edge, double track, int index)
    {
        var source = edge.Source!;
        var target = edge.Target!;
        var sourceIndex = _rankIndices[source];
        var targetIndex = _rankIndices[target];
        var forward = targetIndex > sourceIndex;

        // The edges of the outer tracks turn closer to their ends, so they do not cross the ones of the inner tracks
        var outer = index % 4;
        var fraction = 0.45 - (0.08 * outer);
        var exit = ExitRank(sourceIndex, forward, fraction);
        var entry = EntryRank(targetIndex, forward, fraction);

        // The ends are beside the middle of the nodes, where the other edges are
        var sourceCross = Beside(source);
        var targetCross = Beside(target);
        var points = new List<LayoutPoint> { P(exit, sourceCross), P(exit, track), P(entry, track), P(entry, targetCross) };
        edge.Points = AddEnds(source, target, AddCorners(points));
        edge.LabelPosition = P((exit + entry) / 2, track);

        double Beside(GraphNode node)
        {
            var center = Cross(node.Center);
            return center + (Math.Sign(track - center) * Math.Min(60, CrossSize(node)) * (0.15 + (0.08 * outer)));
        }
    }

    private static void SetRoute(GraphEdge edge, List<LayoutPoint> points)
    {
        edge.Points = points;
        edge.LabelPosition = points.Count > 1 ? GraphRenderer.Midpoint(points) : default;
    }

    private List<LayoutPoint> RouteAcross(GraphNode source, GraphNode target, double rank) => AddEnds(source, target, AddCorners([P(rank, Cross(source.Center)), P(rank, Cross(target.Center))]));

    private static List<LayoutPoint> AddEnds(GraphNode source, GraphNode target, List<LayoutPoint> inner) => [source.IntersectToward(inner[0]), .. inner, target.IntersectToward(inner[^1])];

    /// <summary>Adds points around the turns of a path, so that the curves stay close to it.</summary>
    private static List<LayoutPoint> AddCorners(List<LayoutPoint> points)
    {
        var result = new List<LayoutPoint>();
        for (var i = 0; i < points.Count; i++)
        {
            if (i > 0)
            {
                AddToward(points[i], points[i - 1]);
            }

            result.Add(points[i]);
            if (i < points.Count - 1)
            {
                AddToward(points[i], points[i + 1]);
            }
        }

        return result;

        void AddToward(LayoutPoint corner, LayoutPoint other)
        {
            if (Geometry.Distance(corner, other) > 2.5 * CornerSize)
            {
                result.Add(Geometry.MoveToward(corner, other, CornerSize));
            }
        }
    }

    /// <summary>Returns whether the line of an edge and its label are not behind a node that is not one of its ends.</summary>
    private bool IsClear(GraphEdge edge)
    {
        if (edge.Label is { IsEmpty: false } text)
        {
            var label = new SceneBounds(edge.LabelPosition.X - (text.Width / 2), edge.LabelPosition.Y - (text.Height / 2), text.Width, text.Height);
            foreach (var node in GetNodesNear(new(label.X, label.Y), new(label.Right, label.Bottom)))
            {
                var bounds = node.Bounds;
                if (!IsEnd(node) && label.X < bounds.Right && label.Right > bounds.X && label.Y < bounds.Bottom && label.Bottom > bounds.Y)
                    return false;
            }
        }

        foreach (var line in Geometry.Flatten(EdgeLine.Create(edge.Points, edge.Curve, 0, 0).Path))
        {
            for (var i = 1; i < line.Count; i++)
            {
                foreach (var node in GetNodesNear(line[i - 1], line[i]))
                {
                    if (!IsEnd(node) && Crosses(line[i - 1], line[i], node.Bounds))
                        return false;
                }
            }
        }

        return true;

        bool IsEnd(GraphNode node) => node == edge.Source || node == edge.Target;
    }

    /// <summary>
    /// Returns the nodes that can touch the rectangle between two points, without going over the others: the ranks do not
    /// overlap along the flow, nor the nodes of a rank across it.
    /// </summary>
    private IEnumerable<GraphNode> GetNodesNear(LayoutPoint first, LayoutPoint second)
    {
        // The positions are not exact
        const double Tolerance = 1e-6;
        var rankStart = Math.Min(Rank(first), Rank(second)) - Tolerance;
        var rankEnd = Math.Max(Rank(first), Rank(second)) + Tolerance;
        var crossStart = Math.Min(Cross(first), Cross(second)) - Tolerance;
        var crossEnd = Math.Max(Cross(first), Cross(second)) + Tolerance;
        for (var i = FindFirst(_ranks, rank => rank.End >= rankStart); i < _ranks.Count && _ranks[i].Start <= rankEnd; i++)
        {
            // The nodes move across the flow when a lane becomes larger, and keep their order
            var nodes = _ranks[i].Nodes;
            for (var j = FindFirst(nodes, node => Cross(node.Center) + (CrossSize(node) / 2) >= crossStart); j < nodes.Count && Cross(nodes[j].Center) - (CrossSize(nodes[j]) / 2) <= crossEnd; j++)
            {
                yield return nodes[j];
            }
        }
    }

    /// <summary>Returns the index of the first item that matches a condition, which all the items after it match too, by a binary search.</summary>
    private static int FindFirst<T>(List<T> items, Predicate<T> matches)
    {
        var start = 0;
        var end = items.Count;
        while (start < end)
        {
            var middle = start + ((end - start) / 2);
            if (matches(items[middle]))
            {
                end = middle;
            }
            else
            {
                start = middle + 1;
            }
        }

        return start;
    }

    /// <summary>Returns whether a segment has a point in a rectangle, by cutting it at each side.</summary>
    private static bool Crosses(LayoutPoint a, LayoutPoint b, SceneBounds bounds)
    {
        var start = 0.0;
        var end = 1.0;
        return Cut(a.X, b.X - a.X, bounds.X, bounds.Right) && Cut(a.Y, b.Y - a.Y, bounds.Y, bounds.Bottom);

        bool Cut(double origin, double delta, double minimum, double maximum)
        {
            if (Math.Abs(delta) < 1e-9)
                return origin >= minimum && origin <= maximum;

            var first = (minimum - origin) / delta;
            var second = (maximum - origin) / delta;
            start = Math.Max(start, Math.Min(first, second));
            end = Math.Min(end, Math.Max(first, second));
            return start <= end;
        }
    }

    // An edge leaves toward the rank of its target, and arrives from the one of its source. The fraction is from the node.
    private double ExitRank(int index, bool forward, double fraction) => forward ? GapAfter(index, fraction) : GapAfter(index - 1, 1 - fraction);

    private double EntryRank(int index, bool forward, double fraction) => forward ? GapAfter(index - 1, 1 - fraction) : GapAfter(index, fraction);

    /// <summary>Returns a position between the nodes of a rank and the ones of the next rank.</summary>
    private double GapAfter(int index, double fraction) => index + 1 < _ranks.Count
        ? _ranks[index].End + ((_ranks[index + 1].Start - _ranks[index].End) * fraction)
        : _ranks[index].End + 10;

    /// <summary>Routes an edge along the flow, with a turn halfway between its ends when they are not aligned.</summary>
    private List<LayoutPoint> RouteAlongFlow(GraphEdge edge)
    {
        var source = edge.Source is { } sourceNode ? (Center: sourceNode.Center, Node: sourceNode, Cluster: (GraphCluster?)null) : (Center: Center(edge.SourceCluster!.Bounds), Node: null, Cluster: edge.SourceCluster);
        var target = edge.Target is { } targetNode ? (Center: targetNode.Center, Node: targetNode, Cluster: (GraphCluster?)null) : (Center: Center(edge.TargetCluster!.Bounds), Node: null, Cluster: edge.TargetCluster);
        if (edge.Source is not null && edge.Source == edge.Target)
        {
            var node = edge.Source;
            var x = node.X + (node.Width / 2);
            var dy = node.Height / 2;
            const double Dx = 30;
            return [node.IntersectToward(new(x, node.Y - dy)), new(x + (Dx / 2), node.Y - dy), new(x + Dx, node.Y), new(x + (Dx / 2), node.Y + dy), node.IntersectToward(new(x, node.Y + dy))];
        }

        var sourceRank = Rank(source.Center);
        var targetRank = Rank(target.Center);
        var sourceCross = Cross(source.Center);
        var targetCross = Cross(target.Center);
        List<LayoutPoint> inner;
        if (Math.Abs(targetRank - sourceRank) < 1e-6 || Math.Abs(targetCross - sourceCross) < 1e-6)
        {
            inner = [];
        }
        else if (targetRank > sourceRank)
        {
            // Halfway between the borders: the middle of the centers can be inside of the larger end
            var sourceBorder = sourceRank + (GetRankSize(source.Node, source.Cluster) / 2);
            var targetBorder = targetRank - (GetRankSize(target.Node, target.Cluster) / 2);
            var middle = sourceBorder <= targetBorder ? (sourceBorder + targetBorder) / 2 : (sourceRank + targetRank) / 2;
            inner = [P(middle, sourceCross), P(middle, targetCross)];
        }
        else
        {
            // Backward: out of the side, around the far side of both nodes, and in from the side
            var sourceHalf = source.Node is { } s ? CrossSize(s) / 2 : 0;
            var targetHalf = target.Node is { } t ? CrossSize(t) / 2 : 0;
            var detour = Math.Max(sourceCross + sourceHalf, targetCross + targetHalf) + Math.Min(15, _model.RankSeparation / 2);
            inner = [P(sourceRank, detour), P(targetRank, detour)];
        }

        var first = inner.Count > 0 ? inner[0] : target.Center;
        var last = inner.Count > 0 ? inner[^1] : source.Center;
        var start = source.Node?.IntersectToward(first) ?? Geometry.IntersectRectangle(source.Cluster!.Bounds, first);
        var end = target.Node?.IntersectToward(last) ?? Geometry.IntersectRectangle(target.Cluster!.Bounds, last);
        return [start, .. inner, end];

        static LayoutPoint Center(SceneBounds bounds) => new(bounds.CenterX, bounds.CenterY);

        double GetRankSize(GraphNode? node, GraphCluster? cluster) => node is not null ? RankSize(node) : _horizontal ? cluster!.Bounds.Width : cluster!.Bounds.Height;
    }

    private LayoutPoint P(double rank, double cross) => _horizontal ? new(rank, cross) : new(cross, rank);

    private double Rank(LayoutPoint point) => _horizontal ? point.X : point.Y;

    private double Cross(LayoutPoint point) => _horizontal ? point.Y : point.X;

    private double RankSize(GraphNode node) => _horizontal ? node.Width : node.Height;

    private double CrossSize(GraphNode node) => _horizontal ? node.Height : node.Width;

    /// <summary>The nodes of a rank, in their order across the flow, and the space they take along it.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct RankBand(double Start, double End, List<GraphNode> Nodes);
}
