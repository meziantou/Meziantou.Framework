using Meziantou.Framework.Diagrams.Layout;

namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>
/// Lays a graph out in swimlanes: the top-level clusters are bands across the diagram, in their order, and the nodes of a
/// lane stay in its band. The layered layout gives the position of the nodes along the flow; each lane then stacks its
/// nodes of a rank, and the edges go between the bands.
/// </summary>
internal static class SwimlaneRenderer
{
    private const double LanePadding = 20;

    // The space between the header or the border of a lane and the frame of a nested cluster
    private const double FrameMargin = 8;

    public static SceneBounds Render(GraphModel model, DiagramRenderContext context, SceneGroup group)
    {
        var horizontal = model.Direction is LayoutDirection.LeftToRight or LayoutDirection.RightToLeft;
        var lanes = model.Clusters.Where(cluster => cluster.Parent is null).ToList();
        var laneIndices = new Dictionary<GraphCluster, int>();
        foreach (var lane in lanes)
        {
            laneIndices.Add(lane, laneIndices.Count);
        }

        var laneOf = new Dictionary<GraphNode, int>();
        foreach (var node in model.Nodes)
        {
            var cluster = node.Cluster;
            while (cluster?.Parent is not null)
            {
                cluster = cluster.Parent;
            }

            laneOf[node] = cluster is null ? lanes.Count : laneIndices[cluster];
        }

        // The position of the nodes along the flow, from the layered layout without the clusters
        var graph = new LayoutGraph
        {
            Direction = model.Direction,
            NodeSeparation = model.NodeSeparation,
            RankSeparation = model.RankSeparation + (horizontal ? 0 : GetNestedTitleSpace(model)),
            EdgeSeparation = model.EdgeSeparation,
        };
        var layoutNodes = new Dictionary<GraphNode, LayoutNode>();
        foreach (var node in model.Nodes)
        {
            layoutNodes[node] = graph.AddNode(node.Width, node.Height, node);
        }

        foreach (var edge in model.Edges)
        {
            var source = Resolve(edge.Source, edge.SourceCluster);
            var target = Resolve(edge.Target, edge.TargetCluster);
            if (source is null || target is null)
                continue;

            var layoutEdge = graph.AddEdge(layoutNodes[source], layoutNodes[target]);
            layoutEdge.MinLength = Math.Max(1, edge.MinLength);
            if (edge.Label is { IsEmpty: false } label)
            {
                layoutEdge.LabelWidth = label.Width + 8;
                layoutEdge.LabelHeight = label.Height + 8;
            }
        }

        LayeredLayout.Run(graph);

        double Rank(GraphNode node) => horizontal ? layoutNodes[node].X : layoutNodes[node].Y;
        double Cross(GraphNode node) => horizontal ? layoutNodes[node].Y : layoutNodes[node].X;
        double RankSize(GraphNode node) => horizontal ? node.Width : node.Height;

        // Each lane is a band across the flow; the nodes that are in no lane are in a last one
        var bands = SwimlaneBand.CreateAll(model, lanes, Rank, Cross);
        var laneCount = bands.Count;

        // The header of the lanes takes the start of the flow
        var header = lanes.Count is 0 ? 0 : lanes.Max(lane => horizontal ? lane.TitleWidth : lane.TitleSpace) + LanePadding;
        var minRank = model.Nodes.Count is 0 ? 0 : model.Nodes.Min(node => Rank(node) - (RankSize(node) / 2));
        var maxRank = model.Nodes.Count is 0 ? 0 : model.Nodes.Max(node => Rank(node) + (RankSize(node) / 2));

        // The frames of the nested clusters stay out of the header and in the lane
        var startOverflow = 0.0;
        var endOverflow = 0.0;
        foreach (var band in bands)
        {
            var (start, end) = band.GetRankExtent(Rank);
            startOverflow = Math.Max(startOverflow, minRank - start - LanePadding + FrameMargin);
            endOverflow = Math.Max(endOverflow, end - maxRank - LanePadding + FrameMargin);
        }

        var rankStart = header + LanePadding + startOverflow;
        var rankExtent = rankStart + (maxRank - minRank) + LanePadding + endOverflow;
        double PlacedRank(GraphNode node) => Rank(node) - minRank + rankStart;

        var laneBounds = new SceneBounds[laneCount];
        var trackSpace = new double[laneCount];
        var trackCounts = new int[laneCount];
        PlaceLanes();

        // The edges that need a track along the border of a lane make it larger, then all the edges are routed again
        var router = new SwimlaneRouter(model);
        var tracks = new List<(GraphEdge Edge, int Lane, int Index, double Offset)>();
        foreach (var edge in model.Edges)
        {
            if (router.TryRoute(edge))
                continue;

            var lane = laneOf[edge.Source!];
            var size = router.GetTrackSize(edge);
            tracks.Add((edge, lane, trackCounts[lane], trackSpace[lane] + (size / 2)));
            trackCounts[lane]++;
            trackSpace[lane] += size;
        }

        if (tracks.Count > 0)
        {
            PlaceLanes();
            var tracked = tracks.Select(track => track.Edge).ToHashSet();
            foreach (var edge in model.Edges)
            {
                if (!tracked.Contains(edge))
                {
                    router.TryRoute(edge);
                }
            }

            foreach (var (edge, lane, index, offset) in tracks)
            {
                var end = horizontal ? laneBounds[lane].Bottom : laneBounds[lane].Right;
                router.RouteOnTrack(edge, end - (LanePadding / 2) - trackSpace[lane] + offset, index);
            }
        }

        var bounds = new BoundsBuilder();
        var clusterGroup = group.Add(new SceneGroup { CssClass = "lanes" });
        foreach (var cluster in model.Clusters.OrderBy(GraphRenderer.Depth))
        {
            cluster.Draw?.Invoke(clusterGroup, cluster.Bounds);
            bounds.Add(cluster.Bounds);
        }

        for (var i = lanes.Count; i < laneCount; i++)
        {
            bounds.Add(laneBounds[i]);
        }

        GraphRenderer.DrawEdgesAndNodes(model, context, group, bounds);
        return bounds.ToBounds();

        // The titles of the nested clusters are between the nodes of the previous rank and the ones of the cluster, where the
        // edges turn
        static double GetNestedTitleSpace(GraphModel model)
        {
            var result = 0.0;
            foreach (var cluster in model.Clusters)
            {
                var space = 0.0;
                for (var nested = cluster; nested.Parent is not null; nested = nested.Parent)
                {
                    space += nested.TitleSpace;
                }

                result = Math.Max(result, space);
            }

            return result;
        }

        void PlaceLanes()
        {
            var crossStart = 0.0;
            for (var lane = 0; lane < laneCount; lane++)
            {
                var titleCross = lane < lanes.Count ? (horizontal ? lanes[lane].TitleSpace : lanes[lane].TitleWidth) : 0;
                var size = Math.Max(bands[lane].ContentThickness, titleCross);
                bands[lane].Place(crossStart + LanePadding, size, PlacedRank);
                var laneThickness = size + (2 * LanePadding) + trackSpace[lane];
                laneBounds[lane] = horizontal ? new SceneBounds(0, crossStart, rankExtent, laneThickness) : new SceneBounds(crossStart, 0, laneThickness, rankExtent);
                crossStart += laneThickness;
                if (lane < lanes.Count)
                {
                    lanes[lane].Bounds = laneBounds[lane];
                    lanes[lane].HeaderSize = header;
                }
            }
        }

        GraphNode? Resolve(GraphNode? node, GraphCluster? cluster)
        {
            if (node is not null)
                return node;

            return cluster is null ? null : model.Nodes.FirstOrDefault(candidate => candidate.Cluster is not null && candidate.Cluster.IsDescendantOf(cluster));
        }
    }
}
