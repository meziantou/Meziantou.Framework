using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

internal static partial class GeoDistance
{
    /// <summary>A binary tree of edges and points, sorted by the positions of their two ends.</summary>
    /// <remarks>
    /// A circle around a long edge is much larger than the distance to the edges next to it. Here, the edges of a node start
    /// close to each other and end close to each other: the pieces of its edges between two ratios of their lengths are in a
    /// small box, however long the edges are. The pieces that cannot be near a position are left out, for all the edges at once.
    /// </remarks>
    private sealed class EdgeTree
    {
        /// <summary>The number of times the edges are cut in two before the distance to an edge is computed.</summary>
        private const int MaxCuts = 40;

        private readonly Edge[] _edges;
        private readonly Node[] _nodes;

        private EdgeTree(Edge[] edges, CancellationToken cancellationToken)
        {
            _edges = edges;
            _nodes = new Node[Math.Max(0, (edges.Length * 2) - 1)];
            if (edges.Length > 0)
            {
                Create(node: 0, start: 0, edges.Length, new double[edges.Length], cancellationToken);
            }
        }

        public static EdgeTree Create(List<Segment> segments, List<GeoPosition> points, CancellationToken cancellationToken)
        {
            // The edges of the same ends, whatever their direction, are at the same distance
            var edges = new Dictionary<Segment, Segment>(segments.Count + points.Count);
            foreach (var segment in segments)
            {
                var isForward = segment.Start.Longitude != segment.End.Longitude ? segment.Start.Longitude < segment.End.Longitude : segment.Start.Latitude <= segment.End.Latitude;
                var (start, end) = isForward ? (segment.Start, segment.End) : (segment.End, segment.Start);
                edges.TryAdd(new Segment(new GeoPosition(start.Longitude, start.Latitude), new GeoPosition(end.Longitude, end.Latitude)), segment);
            }

            foreach (var point in points)
            {
                var position = new GeoPosition(point.Longitude, point.Latitude);
                edges.TryAdd(new Segment(position, position), new Segment(position, position));
            }

            return new EdgeTree([.. edges.Select(edge => new Edge(edge.Key.Start, edge.Key.End, edge.Value))], cancellationToken);
        }

        /// <summary>Compares a position to the edges that may be nearer to it than the shortest distance found so far.</summary>
        public void Visit(Search search, in Tree.Leaf vertex)
        {
            if (_nodes.Length > 0)
            {
                Visit(search, vertex, 0, 0, 1, GetBound(search, vertex, 0, 0, 1), MaxCuts);
            }
        }

        private void Visit(Search search, in Tree.Leaf vertex, int index, double start, double end, double bound, int cuts)
        {
            search.CountOperations(1);
            if (bound >= search.Best)
                return;

            ref readonly var node = ref _nodes[index];
            if (node.Count == 1)
            {
                if (CanBeNearer(search, vertex, index, start, end, cuts))
                {
                    search.VisitEdge(vertex.Position, _edges[node.First].Segment);
                }

                return;
            }

            // The box of the pieces is as large as the distance between the edges, plus the length of the pieces
            if (cuts == 0 || node.Width >= node.Length * (end - start))
            {
                var right = index + (2 * (node.Count / 2));
                VisitNearestFirst(search, vertex, index + 1, start, end, right, start, end, cuts);
            }
            else
            {
                var middle = (start + end) / 2;
                VisitNearestFirst(search, vertex, index, start, middle, index, middle, end, cuts - 1);
            }
        }

        private void VisitNearestFirst(Search search, in Tree.Leaf vertex, int index1, double start1, double end1, int index2, double start2, double end2, int cuts)
        {
            var bound1 = GetBound(search, vertex, index1, start1, end1);
            var bound2 = GetBound(search, vertex, index2, start2, end2);
            if (bound2 < bound1)
            {
                Visit(search, vertex, index2, start2, end2, bound2, cuts);
                Visit(search, vertex, index1, start1, end1, bound1, cuts);
            }
            else
            {
                Visit(search, vertex, index1, start1, end1, bound1, cuts);
                Visit(search, vertex, index2, start2, end2, bound2, cuts);
            }
        }

        /// <summary>Gets a value indicating whether a piece of the only edge of a node may be nearer than the shortest distance: the piece is cut until it is short next to the distance.</summary>
        private bool CanBeNearer(Search search, in Tree.Leaf vertex, int index, double start, double end, int cuts)
        {
            search.CountOperations(1);
            var node = GetNode(index, start, end);
            var bound = search.GetLowerBound(vertex.Node, node);
            if (bound >= search.Best)
                return false;

            if (cuts == 0 || node.Radius <= bound / 16)
                return true;

            var middle = (start + end) / 2;
            return CanBeNearer(search, vertex, index, start, middle, cuts - 1) || CanBeNearer(search, vertex, index, middle, end, cuts - 1);
        }

        private double GetBound(Search search, in Tree.Leaf vertex, int index, double start, double end) => search.GetLowerBound(vertex.Node, GetNode(index, start, end));

        /// <summary>Gets the circle around the pieces of the edges of a node between two ratios of their lengths.</summary>
        private GeoDistance.Node GetNode(int index, double start, double end)
        {
            ref readonly var node = ref _nodes[index];
            var (low1, high1) = (node.Low.At(start), node.High.At(start));
            var (low2, high2) = (node.Low.At(end), node.High.At(end));
            var box = new Segment(
                new GeoPosition(Math.Min(low1.Longitude, low2.Longitude), Math.Min(low1.Latitude, low2.Latitude)),
                new GeoPosition(Math.Max(high1.Longitude, high2.Longitude), Math.Max(high1.Latitude, high2.Latitude)));
            return GeoDistance.Node.CreateLeaf(box, index);
        }

        /// <summary>Creates the node of a range of edges. Its children are the next node, and the one after all the nodes of this child.</summary>
        private void Create(int node, int start, int count, double[] keys, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var edges = _edges.AsSpan(start, count);
            var low = new Segment(edges[0].Start, edges[0].End);
            var high = low;
            foreach (ref readonly var edge in edges)
            {
                low = new Segment(Min(low.Start, edge.Start), Min(low.End, edge.End));
                high = new Segment(Max(high.Start, edge.Start), Max(high.End, edge.End));
            }

            // The widest of the two coordinates of the two ends
            ReadOnlySpan<double> widths = [high.Start.Longitude - low.Start.Longitude, high.Start.Latitude - low.Start.Latitude, high.End.Longitude - low.End.Longitude, high.End.Latitude - low.End.Latitude];
            var axis = 0;
            for (var i = 1; i < widths.Length; i++)
            {
                if (widths[i] > widths[axis])
                {
                    axis = i;
                }
            }

            _nodes[node] = new Node(low, high, start, count, widths[axis], Math.Max(GetLength(low), GetLength(high)));
            if (count == 1)
                return;

            for (var i = 0; i < count; i++)
            {
                keys[start + i] = axis switch
                {
                    0 => edges[i].Start.Longitude,
                    1 => edges[i].Start.Latitude,
                    2 => edges[i].End.Longitude,
                    _ => edges[i].End.Latitude,
                };
            }

            keys.AsSpan(start, count).Sort(edges);
            var half = count / 2;
            Create(node + 1, start, half, keys, cancellationToken);
            Create(node + (2 * half), start + half, count - half, keys, cancellationToken);

            static GeoPosition Min(GeoPosition a, GeoPosition b) => new(Math.Min(a.Longitude, b.Longitude), Math.Min(a.Latitude, b.Latitude));

            static GeoPosition Max(GeoPosition a, GeoPosition b) => new(Math.Max(a.Longitude, b.Longitude), Math.Max(a.Latitude, b.Latitude));

            static double GetLength(Segment segment) => Math.Max(Math.Abs(segment.End.Longitude - segment.Start.Longitude), Math.Abs(segment.End.Latitude - segment.Start.Latitude));
        }

        /// <param name="Start">The first end of the edge, from west to east.</param>
        /// <param name="End">The last end of the edge, from west to east.</param>
        /// <param name="Segment">The edge, in its own direction.</param>
        [StructLayout(LayoutKind.Auto)]
        private readonly record struct Edge(GeoPosition Start, GeoPosition End, Segment Segment);

        /// <param name="Low">The lowest coordinates of the starts of the edges, and of their ends.</param>
        /// <param name="High">The highest coordinates of the starts of the edges, and of their ends.</param>
        /// <param name="First">The index of the first edge.</param>
        /// <param name="Count">The number of edges.</param>
        /// <param name="Width">The largest difference between the starts of the edges, or between their ends, in degrees.</param>
        /// <param name="Length">About the length of the edges, in degrees.</param>
        [StructLayout(LayoutKind.Auto)]
        private readonly record struct Node(Segment Low, Segment High, int First, int Count, double Width, double Length);
    }
}
