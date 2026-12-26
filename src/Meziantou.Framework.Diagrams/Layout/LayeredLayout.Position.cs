using System.Runtime.InteropServices;

namespace Meziantou.Framework.Diagrams.Layout;

internal static partial class LayeredLayout
{
    private static void Position(LayoutGraph graph)
    {
        var layering = BuildLayerMatrix(graph);
        PositionY(graph, layering);
        FitTitlesAlongRanks(graph, layering);
        PositionX(graph, layering);
        FitTitles(graph, layering);
    }

    private static void PositionY(LayoutGraph graph, List<List<LayoutNode>> layering)
    {
        var y = 0.0;
        for (var rank = 0; rank < layering.Count; rank++)
        {
            var layer = layering[rank];
            if (graph.RemovedRanks is { } removedRanks && rank < removedRanks.Length)
            {
                y += removedRanks[rank] * graph.RankSeparation;
            }

            var maxHeight = layer.Count is 0 ? 0 : layer.Max(node => node.Height);
            foreach (var node in layer)
            {
                node.Y = y + (maxHeight / 2);
            }

            y += maxHeight + graph.RankSeparation;
        }
    }

    /// <summary>
    /// The coordinate assignment of Brandes and Köpf: four alignments (up or down, left or right) of the nodes into vertical
    /// blocks, compacted horizontally, and balanced; the inner segments of the long edges stay straight.
    /// </summary>
    /// <remarks>
    /// The nodes are numbered in the order of the layer matrix (<see cref="LayoutNode.PositionIndex"/>), so the alignments work on
    /// arrays. The order of the nodes of an alignment is the order of its layers: where the result depends on the order of the
    /// nodes (the first of 0 and -0 is the minimum), the nodes are enumerated in this order.
    /// </remarks>
    private static void PositionX(LayoutGraph graph, List<List<LayoutNode>> layering)
    {
        var conflicts = new HashSet<long>();
        FindType1Conflicts(layering, conflicts);
        FindType2Conflicts(layering, conflicts);

        foreach (var node in graph.Nodes)
        {
            node.PositionIndex = -1;
        }

        var nodeCount = 0;
        foreach (var layer in layering)
        {
            nodeCount += layer.Count;
        }

        var nodes = new LayoutNode[nodeCount];
        var layers = new int[layering.Count][];
        var index = 0;
        for (var i = 0; i < layering.Count; i++)
        {
            var layer = layering[i];
            var indices = new int[layer.Count];
            for (var j = 0; j < layer.Count; j++)
            {
                layer[j].PositionIndex = index;
                nodes[index] = layer[j];
                indices[j] = index;
                index++;
            }

            layers[i] = indices;
        }

        var upperNeighbors = new Neighbors(nodes, useInEdges: true);
        var lowerNeighbors = new Neighbors(nodes, useInEdges: false);
        var blockGraph = new BlockGraph(nodeCount);
        var alignments = new double[4][];
        var orders = new int[4][];
        var alignment = 0;
        foreach (var vertical in (ReadOnlySpan<bool>)[true, false])
        {
            var adjusted = vertical ? layers : ReverseCopy(layers);
            foreach (var right in (ReadOnlySpan<bool>)[false, true])
            {
                var alignmentLayers = adjusted;
                if (right)
                {
                    alignmentLayers = new int[adjusted.Length][];
                    for (var i = 0; i < adjusted.Length; i++)
                    {
                        alignmentLayers[i] = ReverseCopy(adjusted[i]);
                    }
                }

                var root = VerticalAlignment(nodes, alignmentLayers, conflicts, vertical ? upperNeighbors : lowerNeighbors);
                var blockXs = HorizontalCompaction(graph, nodes, alignmentLayers, root, blockGraph, right);
                var xs = new double[nodeCount];
                for (var v = 0; v < nodeCount; v++)
                {
                    xs[v] = right ? -blockXs[root[v]] : blockXs[root[v]];
                }

                var order = new int[nodeCount];
                var position = 0;
                foreach (var layer in alignmentLayers)
                {
                    layer.CopyTo(order, position);
                    position += layer.Length;
                }

                alignments[alignment] = xs;
                orders[alignment] = order;
                alignment++;
            }
        }

        // The alignment of the smallest width; the first one when several have the same width
        var smallest = 0;
        var smallestWidth = 0.0;
        for (var i = 0; i < alignments.Length; i++)
        {
            var xs = alignments[i];
            var max = double.NegativeInfinity;
            var min = double.PositiveInfinity;
            for (var v = 0; v < nodeCount; v++)
            {
                max = Math.Max(max, xs[v] + (nodes[v].Width / 2));
                min = Math.Min(min, xs[v] - (nodes[v].Width / 2));
            }

            var width = max - min;
            if (i is 0 || width.CompareTo(smallestWidth) < 0)
            {
                smallest = i;
                smallestWidth = width;
            }
        }

        // Align the four layouts on the smallest one: the left alignments on its left edge, the right ones on its right edge
        var alignMin = Min(alignments[smallest], orders[smallest]);
        var alignMax = Max(alignments[smallest], orders[smallest]);
        for (var i = 0; i < alignments.Length; i++)
        {
            var xs = alignments[i];
            if (i == smallest || nodeCount is 0)
                continue;

            var isLeft = i % 2 == 0;
            var delta = isLeft ? alignMin - Min(xs, orders[i]) : alignMax - Max(xs, orders[i]);
            if (delta != 0)
            {
                for (var v = 0; v < nodeCount; v++)
                {
                    xs[v] += delta;
                }
            }
        }

        // The average of the two median values; the sort is stable, as Enumerable.Order is, which decides between 0 and -0
        Span<double> values = stackalloc double[4];
        for (var v = 0; v < nodeCount; v++)
        {
            for (var i = 0; i < values.Length; i++)
            {
                var value = alignments[i][v];
                var j = i - 1;
                while (j >= 0 && values[j].CompareTo(value) > 0)
                {
                    values[j + 1] = values[j];
                    j--;
                }

                values[j + 1] = value;
            }

            nodes[v].X = (values[1] + values[2]) / 2;
        }

        static T[] ReverseCopy<T>(T[] array)
        {
            var result = (T[])array.Clone();
            Array.Reverse(result);
            return result;
        }

        // Enumerable.Min: the first of equal values wins, and NaN wins over the other values
        static double Min(double[] xs, int[] order)
        {
            if (order.Length is 0)
                throw new InvalidOperationException("Sequence contains no elements");

            var value = xs[order[0]];
            if (double.IsNaN(value))
                return value;

            for (var i = 1; i < order.Length; i++)
            {
                var x = xs[order[i]];
                if (x < value)
                {
                    value = x;
                }
                else if (double.IsNaN(x))
                {
                    return x;
                }
            }

            return value;
        }

        // Enumerable.Max: the first of equal values wins, and NaN loses to the other values
        static double Max(double[] xs, int[] order)
        {
            if (order.Length is 0)
                throw new InvalidOperationException("Sequence contains no elements");

            var i = 0;
            var value = xs[order[0]];
            while (double.IsNaN(value))
            {
                i++;
                if (i == order.Length)
                    return value;

                value = xs[order[i]];
            }

            for (i++; i < order.Length; i++)
            {
                var x = xs[order[i]];
                if (x > value)
                {
                    value = x;
                }
            }

            return value;
        }
    }

    private static void AddConflict(HashSet<long> conflicts, LayoutNode v, LayoutNode w) => conflicts.Add(ConflictKey(v, w));

    private static bool HasConflict(HashSet<long> conflicts, LayoutNode v, LayoutNode w) => conflicts.Count > 0 && conflicts.Contains(ConflictKey(v, w));

    // A prime spreads the pairs over the low bits, which the hash code of a long comes from: the numbers of two neighbors are close
    private static long ConflictKey(LayoutNode v, LayoutNode w) => (Math.Min(v.Id, w.Id) * 2_147_483_647L) + Math.Max(v.Id, w.Id);

    private static LayoutNode? FindDummyPredecessor(LayoutNode node)
    {
        foreach (var edge in node.InEdges)
        {
            if (edge.V.IsDummy)
                return edge.V;
        }

        return null;
    }

    /// <summary>Marks the segments that cross an inner segment (between two dummy nodes), which must not be aligned.</summary>
    private static void FindType1Conflicts(List<List<LayoutNode>> layering, HashSet<long> conflicts)
    {
        for (var layerIndex = 1; layerIndex < layering.Count; layerIndex++)
        {
            var previousLayer = layering[layerIndex - 1];
            var layer = layering[layerIndex];
            var k0 = 0;
            var scanPosition = 0;
            var lastNode = layer.Count > 0 ? layer[^1] : null;
            for (var i = 0; i < layer.Count; i++)
            {
                var v = layer[i];
                var w = v.IsDummy ? FindDummyPredecessor(v) : null;
                var k1 = w is not null ? w.Order : previousLayer.Count;
                if (w is not null || v == lastNode)
                {
                    for (var scan = scanPosition; scan <= i; scan++)
                    {
                        var scanNode = layer[scan];
                        foreach (var edge in scanNode.InEdges)
                        {
                            var u = edge.V;
                            if ((u.Order < k0 || k1 < u.Order) && !(u.IsDummy && scanNode.IsDummy))
                            {
                                AddConflict(conflicts, u, scanNode);
                            }
                        }
                    }

                    scanPosition = i + 1;
                    k0 = k1;
                }
            }
        }
    }

    /// <summary>
    /// Marks the inner segments that cross a border segment of a cluster. As in dagre, the nodes between two borders of a rank
    /// are checked against the positions of these borders, and each border starts a scan to the end of the rank, which marks
    /// the predecessors on the left of the border. A node is in all the scans of the borders on its left, so it is checked once,
    /// against the rightmost of these positions, instead of scanning the rest of the rank at each node (quadratic in the rank).
    /// </summary>
    private static void FindType2Conflicts(List<List<LayoutNode>> layering, HashSet<long> conflicts)
    {
        for (var layerIndex = 1; layerIndex < layering.Count; layerIndex++)
        {
            var north = layering[layerIndex - 1];
            var south = layering[layerIndex];
            var previousNorthPosition = -1;
            var maxNorthPosition = 0;
            var southPosition = 0;
            for (var southLookahead = 0; southLookahead < south.Count; southLookahead++)
            {
                var v = south[southLookahead];
                if (v.Dummy is DummyKind.Border && v.InEdges.Count > 0)
                {
                    var nextNorthPosition = v.InEdges[0].V.Order;
                    Scan(south, southPosition, southLookahead, previousNorthPosition, nextNorthPosition);
                    southPosition = southLookahead;
                    previousNorthPosition = nextNorthPosition;
                    maxNorthPosition = Math.Max(maxNorthPosition, nextNorthPosition);
                }

                Scan(south, southLookahead, southLookahead + 1, maxNorthPosition, north.Count);
            }
        }

        void Scan(List<LayoutNode> south, int start, int end, int previousNorthBorder, int nextNorthBorder)
        {
            for (var i = start; i < end; i++)
            {
                var v = south[i];
                if (!v.IsDummy)
                    continue;

                foreach (var edge in v.InEdges)
                {
                    var u = edge.V;
                    if (u.IsDummy && (u.Order < previousNorthBorder || u.Order > nextNorthBorder))
                    {
                        AddConflict(conflicts, u, v);
                    }
                }
            }
        }
    }

    /// <summary>Aligns each node with a median neighbor in the previous layer, forming vertical blocks.</summary>
    /// <returns>The root (top node) of the block of each node.</returns>
    private static int[] VerticalAlignment(LayoutNode[] nodes, int[][] layering, HashSet<long> conflicts, Neighbors neighbors)
    {
        var root = new int[nodes.Length];
        var align = new int[nodes.Length];
        var position = new int[nodes.Length];
        foreach (var layer in layering)
        {
            for (var i = 0; i < layer.Length; i++)
            {
                root[layer[i]] = layer[i];
                align[layer[i]] = layer[i];
                position[layer[i]] = i;
            }
        }

        // The positions of the neighbors of a node, which are distinct, and the neighbors
        var positions = new int[neighbors.MaxCount];
        var sortedNeighbors = new int[neighbors.MaxCount];
        foreach (var layer in layering)
        {
            var previousIndex = -1;
            foreach (var v in layer)
            {
                var neighborSpan = neighbors.Get(v);
                if (neighborSpan.IsEmpty)
                    continue;

                for (var i = 0; i < neighborSpan.Length; i++)
                {
                    positions[i] = position[neighborSpan[i]];
                }

                neighborSpan.CopyTo(sortedNeighbors);
                if (neighborSpan.Length > 1)
                {
                    Array.Sort(positions, sortedNeighbors, 0, neighborSpan.Length);
                }

                var node = nodes[v];
                for (int i = (neighborSpan.Length - 1) / 2, last = neighborSpan.Length / 2; i <= last; i++)
                {
                    var w = sortedNeighbors[i];
                    if (align[v] == v && previousIndex < position[w] && !HasConflict(conflicts, node, nodes[w]))
                    {
                        align[w] = v;
                        align[v] = root[v] = root[w];
                        previousIndex = position[w];
                    }
                }
            }
        }

        return root;
    }

    /// <summary>Places the blocks as far left as their separations allow, then moves them right toward their successors.</summary>
    /// <returns>The x coordinate of each root of a block, indexed by node.</returns>
    private static double[] HorizontalCompaction(LayoutGraph graph, LayoutNode[] nodes, int[][] layering, int[] root, BlockGraph blockGraph, bool reverseSeparation)
    {
        blockGraph.Clear();
        foreach (var layer in layering)
        {
            var u = -1;
            foreach (var v in layer)
            {
                blockGraph.AddNode(root[v]);
                if (u >= 0)
                {
                    var separation = reverseSeparation ? Separation(graph, nodes[v], nodes[u]) : Separation(graph, nodes[u], nodes[v]);
                    blockGraph.AddEdge(root[u], root[v], separation);
                }

                u = v;
            }
        }

        // The nodes are visited in the same order in both passes: the order depends only on the block graph
        var xs = new double[nodes.Length];
        foreach (var node in blockGraph.Iterate(useInEdges: true))
        {
            var value = 0.0;
            for (var edge = blockGraph.FirstIn[node]; edge >= 0; edge = blockGraph.Edges[edge].NextIn)
            {
                value = Math.Max(value, xs[blockGraph.Edges[edge].Source] + blockGraph.Edges[edge].Separation);
            }

            xs[node] = value;
        }

        var borderType = reverseSeparation ? BorderSide.Left : BorderSide.Right;
        foreach (var node in blockGraph.Iterate(useInEdges: false))
        {
            var min = double.PositiveInfinity;
            for (var edge = blockGraph.FirstOut[node]; edge >= 0; edge = blockGraph.Edges[edge].NextOut)
            {
                min = Math.Min(min, xs[blockGraph.Edges[edge].Target] - blockGraph.Edges[edge].Separation);
            }

            if (!double.IsPositiveInfinity(min) && nodes[node].BorderType != borderType)
            {
                xs[node] = Math.Max(xs[node], min);
            }
        }

        return xs;
    }

    /// <summary>
    /// The blocks of an alignment, each one being its root: an edge from a block to the next block of a layer, with their
    /// separation. The edges of a block are linked lists, in the order they were added. The same graph serves the four alignments.
    /// </summary>
    private sealed class BlockGraph(int nodeCount)
    {
        private readonly int[] _lastIn = new int[nodeCount];
        private readonly int[] _lastOut = new int[nodeCount];
        private readonly bool[] _isBlock = new bool[nodeCount];
        private readonly bool[] _visited = new bool[nodeCount];
        private readonly List<int> _blocks = [];
        private readonly Dictionary<long, int> _edgeIndices = [];
        private readonly Stack<int> _stack = new();
        private readonly List<int> _order = [];
        private int _edgeCount;

        public int[] FirstIn { get; } = new int[nodeCount];

        public int[] FirstOut { get; } = new int[nodeCount];

        // A node has at most one edge from the node before it in its layer
        public BlockEdge[] Edges { get; } = new BlockEdge[nodeCount];

        public void Clear()
        {
            Array.Fill(FirstIn, -1);
            Array.Fill(FirstOut, -1);
            Array.Clear(_isBlock);
            _blocks.Clear();
            _edgeIndices.Clear();
            _edgeCount = 0;
        }

        public void AddNode(int block)
        {
            if (!_isBlock[block])
            {
                _isBlock[block] = true;
                _blocks.Add(block);
            }
        }

        /// <summary>Adds an edge; the largest separation of the edges between two blocks wins.</summary>
        public void AddEdge(int source, int target, double separation)
        {
            // Two blocks have no edge yet when one of them has none
            if (FirstOut[source] >= 0 && FirstIn[target] >= 0)
            {
                // The usual case of two long blocks: the last edge of both is the one between them
                var last = _lastIn[target];
                if (last == _lastOut[source] || _edgeIndices.TryGetValue(Key(source, target), out last))
                {
                    Edges[last].Separation = Math.Max(Edges[last].Separation, separation);
                    return;
                }
            }

            var edge = _edgeCount++;
            Edges[edge] = new BlockEdge { Source = source, Target = target, Separation = separation, NextIn = -1, NextOut = -1 };
            _edgeIndices.Add(Key(source, target), edge);
            if (FirstOut[source] < 0)
            {
                FirstOut[source] = edge;
            }
            else
            {
                Edges[_lastOut[source]].NextOut = edge;
            }

            if (FirstIn[target] < 0)
            {
                FirstIn[target] = edge;
            }
            else
            {
                Edges[_lastIn[target]].NextIn = edge;
            }

            _lastOut[source] = edge;
            _lastIn[target] = edge;
        }

        private long Key(int source, int target) => ((long)source * nodeCount) + target;

        /// <summary>Gets the blocks to set, in order: a block is set each time it is popped after its neighbors were pushed. The next call replaces the list.</summary>
        public List<int> Iterate(bool useInEdges)
        {
            _order.Clear();
            Array.Clear(_visited);
            foreach (var block in _blocks)
            {
                _stack.Push(block);
            }

            while (_stack.TryPop(out var block))
            {
                if (_visited[block])
                {
                    _order.Add(block);
                    continue;
                }

                _visited[block] = true;
                _stack.Push(block);
                if (useInEdges)
                {
                    for (var edge = FirstIn[block]; edge >= 0; edge = Edges[edge].NextIn)
                    {
                        _stack.Push(Edges[edge].Source);
                    }
                }
                else
                {
                    for (var edge = FirstOut[block]; edge >= 0; edge = Edges[edge].NextOut)
                    {
                        _stack.Push(Edges[edge].Target);
                    }
                }
            }

            return _order;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct BlockEdge
    {
        public int Source;
        public int Target;
        public int NextIn;
        public int NextOut;
        public double Separation;
    }

    /// <summary>The distance between the centers of two neighbors of a rank, <paramref name="left"/> on the left of <paramref name="right"/>.</summary>
    private static double Separation(LayoutGraph graph, LayoutNode left, LayoutNode right)
    {
        return (left.Width / 2) + RightGap(left) + LeftGap(right) + (right.Width / 2);

        // The half gap on a side of a node: inside a cluster, its padding; around a node, half the node separation; around an edge, half the edge separation
        double RightGap(LayoutNode node) => node.BorderType switch
        {
            BorderSide.Left => graph.ClusterPadding,
            BorderSide.Right => graph.NodeSeparation / 2,
            _ => node.IsDummy ? graph.EdgeSeparation / 2 : graph.NodeSeparation / 2,
        };

        double LeftGap(LayoutNode node) => node.BorderType switch
        {
            BorderSide.Right => graph.ClusterPadding,
            BorderSide.Left => graph.NodeSeparation / 2,
            _ => node.IsDummy ? graph.EdgeSeparation / 2 : graph.NodeSeparation / 2,
        };
    }
}
