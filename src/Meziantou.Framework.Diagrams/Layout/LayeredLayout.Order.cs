using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Diagrams.Layout;

internal static partial class LayeredLayout
{
    /// <summary>
    /// Orders the nodes of each rank to reduce the crossings: sweeps down and up, sorting each rank by the barycenter of
    /// the neighbors of its nodes in the previous rank, the nodes of a cluster kept together; the best ordering wins.
    /// </summary>
    private static void Order(LayoutGraph graph) => new LayerOrdering(graph).Run();

    /// <summary>The state of the ordering. The nodes are their index in <see cref="LayoutGraph.Nodes"/>, so the sweeps work on arrays.</summary>
    private sealed class LayerOrdering
    {
        private readonly LayoutNode[] _nodes;
        private readonly int _maxRank;

        // The parent of each node, or -1
        private readonly int[] _parents;

        // The order of each node in its rank, which the barycenters come from
        private readonly int[] _orders;

        // The nodes of each rank, without the clusters, in their order: the ones of a rank start at _rankStarts[rank]
        private readonly int[] _layering;
        private readonly int[] _rankStarts;

        // The position of each node in its rank, in _layering
        private readonly int[] _positions;

        private readonly Neighbors _predecessors;
        private readonly Neighbors _successors;
        private readonly LayerGraph[] _layerGraphs;

        // Buffers of the sort of a rank, and of the count of the crossings
        private readonly SortKey[] _sortKeys;
        private readonly int[] _unsortable;
        private readonly int[] _sorted;
        private readonly double[] _tree;
        private int[] _crossingPositions = new int[16];
        private double[] _crossingWeights = new double[16];

        // The last child of each cluster met by AddSubgraphConstraints, or -1, and the clusters to reset
        private readonly int[] _previousChildren;
        private readonly List<int> _changedParents = [];

        public LayerOrdering(LayoutGraph graph)
        {
            _nodes = [.. graph.Nodes];
            _maxRank = Math.Max(0, graph.MaxRank);
            for (var i = 0; i < _nodes.Length; i++)
            {
                _nodes[i].PositionIndex = i;
                if (!_nodes[i].IsCluster)
                {
                    _maxRank = Math.Max(_maxRank, _nodes[i].Rank);
                }
            }

            _parents = new int[_nodes.Length];
            _orders = new int[_nodes.Length];
            _positions = new int[_nodes.Length];
            _previousChildren = new int[_nodes.Length];
            Array.Fill(_previousChildren, -1);

            _rankStarts = new int[_maxRank + 2];
            for (var i = 0; i < _nodes.Length; i++)
            {
                var node = _nodes[i];
                _parents[i] = node.Parent is { } parent ? parent.PositionIndex : -1;
                if (!node.IsCluster)
                {
                    _rankStarts[node.Rank + 1]++;
                }
            }

            var largestRank = 0;
            for (var rank = 0; rank <= _maxRank; rank++)
            {
                largestRank = Math.Max(largestRank, _rankStarts[rank + 1]);
                _rankStarts[rank + 1] += _rankStarts[rank];
            }

            _layering = new int[_rankStarts[^1]];
            _sortKeys = new SortKey[largestRank];
            _unsortable = new int[largestRank];
            _sorted = new int[largestRank];
            _tree = new double[2 * (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(1, largestRank))];
            _predecessors = new Neighbors(_nodes, useInEdges: true);
            _successors = new Neighbors(_nodes, useInEdges: false);
            _layerGraphs = BuildLayerGraphs();
        }

        public void Run()
        {
            InitOrder();

            var bestCrossings = long.MaxValue;
            var best = new int[_layering.Length];
            for (int i = 0, lastBest = 0; lastBest < 4; i++, lastBest++)
            {
                Sweep(down: i % 2 == 1, biasRight: i % 4 >= 2);
                var crossings = CrossCount(bestCrossings);
                if (crossings < bestCrossings)
                {
                    lastBest = 0;
                    _layering.CopyTo(best, 0);
                    bestCrossings = crossings;
                }

                // A safety net: the crossings decrease at each improvement, but keep the number of sweeps bounded
                if (i > 200)
                    break;
            }

            for (var rank = 0; rank <= _maxRank; rank++)
            {
                var start = _rankStarts[rank];
                for (var i = start; i < _rankStarts[rank + 1]; i++)
                {
                    _nodes[best[i]].Order = i - start;
                }
            }
        }

        /// <summary>Orders the nodes by a depth-first search from the nodes of the lowest ranks.</summary>
        private void InitOrder()
        {
            // The nodes sorted by rank, the ones of a rank in the order of the graph
            var next = _rankStarts.AsSpan(0, _maxRank + 1).ToArray();
            var starts = new int[_layering.Length];
            for (var i = 0; i < _nodes.Length; i++)
            {
                if (!_nodes[i].IsCluster)
                {
                    starts[next[_nodes[i].Rank]++] = i;
                }
            }

            _rankStarts.AsSpan(0, _maxRank + 1).CopyTo(next);
            var visited = new bool[_nodes.Length];
            var stack = new Stack<int>();
            foreach (var start in starts)
            {
                if (visited[start])
                    continue;

                stack.Push(start);
                while (stack.TryPop(out var index))
                {
                    if (visited[index])
                        continue;

                    visited[index] = true;
                    var node = _nodes[index];
                    var position = next[node.Rank]++;
                    _layering[position] = index;
                    _orders[index] = _positions[index] = position - _rankStarts[node.Rank];
                    var outEdges = node.OutEdges;
                    for (var i = outEdges.Count - 1; i >= 0; i--)
                    {
                        var successor = outEdges[i].W.PositionIndex;
                        if (!visited[successor])
                        {
                            stack.Push(successor);
                        }
                    }
                }
            }
        }

        /// <summary>Builds the layer graph of each rank in a single pass over the nodes.</summary>
        private LayerGraph[] BuildLayerGraphs()
        {
            var result = new LayerGraph[_maxRank + 1];
            for (var rank = 0; rank <= _maxRank; rank++)
            {
                result[rank] = new LayerGraph(_rankStarts[rank + 1] - _rankStarts[rank]);
            }

            for (var i = 0; i < _nodes.Length; i++)
            {
                var node = _nodes[i];
                if (!node.IsCluster)
                {
                    result[node.Rank].Add(i, _parents[i]);
                }
                else if (node.HasRankRange)
                {
                    for (var rank = Math.Max(0, node.MinRank); rank <= Math.Min(_maxRank, node.MaxRank); rank++)
                    {
                        result[rank].Add(i, _parents[i]);
                        result[rank].HasClusters = true;
                    }
                }
            }

            return result;
        }

        private void Sweep(bool down, bool biasRight)
        {
            ConstraintGraph? constraints = null;
            var neighbors = down ? _predecessors : _successors;
            for (var i = 1; i <= _maxRank; i++)
            {
                var rank = down ? i : _maxRank - i;
                var layerGraph = _layerGraphs[rank];
                ReadOnlySpan<int> sorted;
                if (layerGraph.HasClusters)
                {
                    constraints ??= new ConstraintGraph();
                    var nodes = SortSubgraph(rank, cluster: -1, neighbors, constraints, biasRight).Nodes;
                    AddSubgraphConstraints(rank, constraints, nodes);
                    sorted = CollectionsMarshal.AsSpan(nodes);
                }
                else
                {
                    var count = SortNodes(CollectionsMarshal.AsSpan(layerGraph.RootChildren), left: -1, right: -1, neighbors, biasRight, out _, out _);
                    sorted = _sorted.AsSpan(0, count);
                }

                SetOrder(rank, sorted);
            }
        }

        private void SetOrder(int rank, ReadOnlySpan<int> sorted)
        {
            var layer = GetLayer(rank);
            for (var i = 0; i < sorted.Length; i++)
            {
                _orders[sorted[i]] = i;
            }

            if (sorted.Length == layer.Length)
            {
                sorted.CopyTo(layer);
            }
            else
            {
                // A node that is not in the rank of its cluster is not sorted: it keeps its order
                layer.Sort((a, b) => _orders[a] != _orders[b] ? _orders[a].CompareTo(_orders[b]) : _nodes[a].Id.CompareTo(_nodes[b].Id));
            }

            for (var i = 0; i < layer.Length; i++)
            {
                _positions[layer[i]] = i;
            }
        }

        private Span<int> GetLayer(int rank) => _layering.AsSpan(_rankStarts[rank], _rankStarts[rank + 1] - _rankStarts[rank]);

        private bool IsInRank(int index, int rank)
        {
            var node = _nodes[index];
            return node.IsCluster ? node.HasRankRange && rank >= node.MinRank && rank <= node.MaxRank : node.Rank == rank;
        }

        private int GetParentInRank(int index, int rank) => IsInRank(index, rank) ? _parents[index] : -1;

        private void AddSubgraphConstraints(int rank, ConstraintGraph constraints, List<int> nodes)
        {
            var rootPrevious = -1;
            foreach (var node in nodes)
            {
                var child = GetParentInRank(node, rank);
                while (child >= 0)
                {
                    var parent = GetParentInRank(child, rank);
                    int previousChild;
                    if (parent >= 0)
                    {
                        previousChild = _previousChildren[parent];
                        _previousChildren[parent] = child;
                        _changedParents.Add(parent);
                    }
                    else
                    {
                        previousChild = rootPrevious;
                        rootPrevious = child;
                    }

                    if (previousChild >= 0 && previousChild != child)
                    {
                        constraints.Add(previousChild, child);
                        break;
                    }

                    child = parent;
                }
            }

            foreach (var parent in _changedParents)
            {
                _previousChildren[parent] = -1;
            }

            _changedParents.Clear();
        }

        /// <summary>Gets the barycenter of the neighbors of a node, or <see langword="null"/> when they have no weight.</summary>
        private double? GetBarycenter(int node, Neighbors neighbors, out double weight)
        {
            var sum = 0.0;
            weight = 0;
            for (var i = neighbors.Starts[node]; i < neighbors.Starts[node + 1]; i++)
            {
                var edgeWeight = neighbors.Weights[i];
                sum += edgeWeight * _orders[neighbors.Nodes[i]];
                weight += edgeWeight;
            }

            return weight == 0 ? null : sum / weight;
        }

        /// <summary>
        /// Sorts nodes that are not clusters into <see cref="_sorted"/>, as <see cref="SortSubgraph"/> does: the constraints are between
        /// clusters, so they do not apply, and the nodes without barycenter keep their place.
        /// </summary>
        /// <returns>The number of sorted nodes: all of them, except <paramref name="left"/> and <paramref name="right"/>.</returns>
        private int SortNodes(ReadOnlySpan<int> nodes, int left, int right, Neighbors neighbors, bool biasRight, out double? barycenter, out double weight)
        {
            var sortableCount = 0;
            var unsortableCount = 0;
            var nodeIndex = 0;
            foreach (var node in nodes)
            {
                if (node == left || node == right)
                    continue;

                if (GetBarycenter(node, neighbors, out var nodeWeight) is { } nodeBarycenter)
                {
                    _sortKeys[sortableCount++] = new SortKey(nodeBarycenter, biasRight ? -nodeIndex : nodeIndex, node, nodeWeight);
                }
                else
                {
                    // The index and the node: the nodes are read back below
                    _unsortable[unsortableCount++] = nodeIndex;
                    _sorted[nodeIndex] = node;
                }

                nodeIndex++;
            }

            if (unsortableCount == nodeIndex)
            {
                barycenter = null;
                weight = 0;
                return nodeIndex;
            }

            // The indices of the nodes are distinct, so the order does not depend on the stability of the sort
            var keys = _sortKeys.AsSpan(0, sortableCount);
            keys.Sort();

            var sum = 0.0;
            weight = 0;
            foreach (ref readonly var key in keys)
            {
                sum += key.Barycenter * key.Weight;
                weight += key.Weight;
            }

            barycenter = weight != 0 ? sum / weight : null;

            // A node without barycenter goes at its index: the ones before it are placed, so it is already at its place
            if (unsortableCount is 0)
            {
                for (var i = 0; i < keys.Length; i++)
                {
                    _sorted[i] = keys[i].Node;
                }
            }
            else
            {
                var unsortable = _unsortable.AsSpan(0, unsortableCount);
                var position = 0;
                foreach (ref readonly var key in keys)
                {
                    while (!unsortable.IsEmpty && unsortable[0] == position)
                    {
                        unsortable = unsortable[1..];
                        position++;
                    }

                    _sorted[position++] = key.Node;
                }
            }

            return nodeIndex;
        }

        private SortResult SortSubgraph(int rank, int cluster, Neighbors neighbors, ConstraintGraph constraints, bool biasRight)
        {
            var layerGraph = _layerGraphs[rank];
            var children = layerGraph.GetChildren(cluster);
            var left = -1;
            var right = -1;
            if (cluster >= 0 && _nodes[cluster] is { HasRankRange: true } clusterNode && clusterNode.BorderLeft!.TryGetValue(rank, out var borderLeft) && clusterNode.BorderRight!.TryGetValue(rank, out var borderRight))
            {
                left = borderLeft.PositionIndex;
                right = borderRight.PositionIndex;
            }

            var hasClusters = false;
            foreach (var node in children)
            {
                hasClusters |= _nodes[node].IsCluster;
            }

            SortResult result;
            if (hasClusters)
            {
                result = SortNodesAndClusters(rank, children, left, right, neighbors, constraints, biasRight);
            }
            else
            {
                var count = SortNodes(CollectionsMarshal.AsSpan(children), left, right, neighbors, biasRight, out var barycenter, out var weight);
                result = new SortResult { Nodes = new List<int>(count + 2), Barycenter = barycenter, Weight = weight };
                result.Nodes.AddRange(_sorted.AsSpan(0, count));
            }

            if (left >= 0)
            {
                result.Nodes.Insert(0, left);
                result.Nodes.Add(right);
                var leftNeighbors = neighbors.Get(left);
                var rightNeighbors = neighbors.Get(right);
                if (!leftNeighbors.IsEmpty && !rightNeighbors.IsEmpty)
                {
                    var barycenter = result.Barycenter ?? 0;
                    var weight = result.Barycenter is null ? 0 : result.Weight;
                    result.Barycenter = ((barycenter * weight) + _orders[leftNeighbors[0]] + _orders[rightNeighbors[0]]) / (weight + 2);
                    result.Weight = weight + 2;
                }
            }

            return result;
        }

        private SortResult SortNodesAndClusters(int rank, List<int> children, int left, int right, Neighbors neighbors, ConstraintGraph constraints, bool biasRight)
        {
            var layerGraph = _layerGraphs[rank];
            var entries = new List<Entry>(children.Count);
            foreach (var node in children)
            {
                if (node == left || node == right)
                    continue;

                var entry = new Entry { Node = node, Index = entries.Count };
                if (_nodes[node].IsCluster && layerGraph.GetChildren(node).Count > 0)
                {
                    // The edges are between nodes, so a cluster has only the barycenter of its content
                    var subgraph = SortSubgraph(rank, node, neighbors, constraints, biasRight);
                    entry.Nodes = subgraph.Nodes;
                    if (subgraph.Barycenter is not null)
                    {
                        entry.Barycenter = subgraph.Barycenter;
                        entry.Weight = subgraph.Weight;
                    }
                }
                else
                {
                    entry.Nodes = [node];
                    entry.Barycenter = GetBarycenter(node, neighbors, out var weight);
                    entry.Weight = weight;
                }

                entries.Add(entry);
            }

            return Sort(ResolveConflicts(entries, constraints), biasRight);
        }

        /// <summary>Counts the weighted crossings between each pair of adjacent ranks, with the accumulator tree of Barth et al.</summary>
        /// <returns>The number of crossings, or a number that is not less than <paramref name="limit"/> when there are at least as many.</returns>
        private long CrossCount(long limit)
        {
            long crossings = 0;
            for (var rank = 1; rank <= _maxRank && crossings < limit; rank++)
            {
                crossings += TwoLayerCrossCount(rank - 1);
            }

            return crossings;
        }

        private long TwoLayerCrossCount(int north)
        {
            var firstIndex = 1;
            var southCount = GetLayer(north + 1).Length;
            while (firstIndex < southCount)
            {
                firstIndex <<= 1;
            }

            var tree = _tree.AsSpan(0, (2 * firstIndex) - 1);
            tree.Clear();
            firstIndex--;
            var count = 0.0;
            foreach (var node in GetLayer(north))
            {
                var edgeCount = GetCrossingEdges(node, north + 1);
                for (var i = 0; i < edgeCount; i++)
                {
                    var weight = _crossingWeights[i];
                    var index = _crossingPositions[i] + firstIndex;
                    tree[index] += weight;
                    var weightSum = 0.0;
                    while (index > 0)
                    {
                        if (index % 2 == 1)
                        {
                            weightSum += tree[index + 1];
                        }

                        index = (index - 1) >> 1;
                        tree[index] += weight;
                    }

                    count += weight * weightSum;
                }
            }

            return (long)Math.Min(count, long.MaxValue / 4);
        }

        /// <summary>Gets the edges of a node to the next rank, sorted by the position of their target, in <see cref="_crossingPositions"/> and <see cref="_crossingWeights"/>.</summary>
        private int GetCrossingEdges(int node, int south)
        {
            var start = _successors.Starts[node];
            var end = _successors.Starts[node + 1];
            if (end - start > _crossingPositions.Length)
            {
                _crossingPositions = new int[Math.Max(end - start, 2 * _crossingPositions.Length)];
                _crossingWeights = new double[_crossingPositions.Length];
            }

            // The insertion sort is for the usual nodes, which have a few edges
            const int MaxInsertionSort = 16;
            var count = 0;
            var positions = _crossingPositions;
            var weights = _crossingWeights;
            for (var i = start; i < end; i++)
            {
                var target = _successors.Nodes[i];
                if (_nodes[target].Rank != south)
                    continue;

                var position = _positions[target];
                var j = count;
                if (end - start <= MaxInsertionSort)
                {
                    while (j > 0 && positions[j - 1] > position)
                    {
                        positions[j] = positions[j - 1];
                        weights[j] = weights[j - 1];
                        j--;
                    }
                }

                positions[j] = position;
                weights[j] = _successors.Weights[i];
                count++;
            }

            if (end - start > MaxInsertionSort)
            {
                Array.Sort(positions, weights, 0, count);
            }

            return count;
        }
    }

    /// <summary>A node to sort. The barycenter comes first, then the index of the node, which is distinct.</summary>
    [StructLayout(LayoutKind.Auto)]
    [SuppressMessage("Design", "MA0096:A class that implements IComparable<T> should also implement IEquatable<T>", Justification = "Only compared by Sort")]
    [SuppressMessage("Design", "MA0097:A class that implements IComparable<T> or IComparable should override comparison operators", Justification = "Only compared by Sort")]
    private readonly struct SortKey(double barycenter, int index, int node, double weight) : IComparable<SortKey>
    {
        public double Barycenter { get; } = barycenter;

        public double Weight { get; } = weight;

        public int Index { get; } = index;

        public int Node { get; } = node;

        public int CompareTo(SortKey other)
        {
            if (Barycenter < other.Barycenter)
                return -1;

            if (Barycenter > other.Barycenter)
                return 1;

            return Index.CompareTo(other.Index);
        }
    }

    /// <summary>The distinct neighbors of each node, the ones of a node starting at <see cref="Starts"/>[node], with the total weight of their edges.</summary>
    private sealed class Neighbors
    {
        public Neighbors(LayoutNode[] nodes, bool useInEdges)
        {
            Starts = new int[nodes.Length + 1];
            var edgeCount = 0;
            foreach (var node in nodes)
            {
                edgeCount += (useInEdges ? node.InEdges : node.OutEdges).Count;
            }

            Nodes = new int[edgeCount];
            Weights = new double[edgeCount];

            // The index of the last edge to each node, plus 1
            var lastEdges = new int[nodes.Length];
            var count = 0;
            for (var i = 0; i < nodes.Length; i++)
            {
                Starts[i] = count;
                foreach (var edge in useInEdges ? nodes[i].InEdges : nodes[i].OutEdges)
                {
                    var other = (useInEdges ? edge.V : edge.W).PositionIndex;
                    if (other < 0)
                        continue;

                    var last = lastEdges[other] - 1;
                    if (last >= Starts[i])
                    {
                        Weights[last] += edge.Weight;
                        continue;
                    }

                    Nodes[count] = other;
                    Weights[count] = edge.Weight;
                    lastEdges[other] = ++count;
                }

                MaxCount = Math.Max(MaxCount, count - Starts[i]);
            }

            Starts[^1] = count;
        }

        public int[] Starts { get; }

        /// <summary>Gets the largest number of neighbors of a node.</summary>
        public int MaxCount { get; }

        public int[] Nodes { get; }

        public double[] Weights { get; }

        public ReadOnlySpan<int> Get(int node) => Nodes.AsSpan(Starts[node], Starts[node + 1] - Starts[node]);
    }

    /// <summary>The nodes of a rank and the clusters that span it, by parent.</summary>
    private sealed class LayerGraph(int nodeCount)
    {
        private static readonly List<int> Empty = [];

        private Dictionary<int, List<int>>? _children;

        public bool HasClusters { get; set; }

        public List<int> RootChildren { get; } = new(nodeCount);

        public void Add(int node, int parent)
        {
            if (parent < 0)
            {
                RootChildren.Add(node);
                return;
            }

            _children ??= [];
            ref var siblings = ref CollectionsMarshal.GetValueRefOrAddDefault(_children, parent, out _);
            (siblings ??= []).Add(node);
            HasClusters = true;
        }

        public List<int> GetChildren(int cluster) => cluster < 0 ? RootChildren : _children is not null && _children.TryGetValue(cluster, out var children) ? children : Empty;
    }

    /// <summary>The constraints between the clusters, in the order they were added, indexed by their first cluster.</summary>
    private sealed class ConstraintGraph
    {
        private readonly List<(int V, int W)> _edges = [];
        private readonly HashSet<(int, int)> _set = [];
        private readonly Dictionary<int, List<int>> _edgesFrom = [];

        public bool IsEmpty => _edges.Count is 0;

        public void Add(int v, int w)
        {
            if (_set.Add((v, w)))
            {
                if (!_edgesFrom.TryGetValue(v, out var indices))
                {
                    _edgesFrom[v] = indices = [];
                }

                indices.Add(_edges.Count);
                _edges.Add((v, w));
            }
        }

        /// <summary>Gets the constraints between the given nodes, in the order they were added.</summary>
        /// <remarks>The time depends on the number of constraints from these nodes, not on the size of the constraint graph, which grows with each rank of a sweep.</remarks>
        public List<(int V, int W)> GetEdgesBetween(Dictionary<int, Entry> nodes)
        {
            List<int>? indices = null;
            foreach (var node in nodes.Keys)
            {
                if (!_edgesFrom.TryGetValue(node, out var from))
                    continue;

                foreach (var index in from)
                {
                    if (nodes.ContainsKey(_edges[index].W))
                    {
                        (indices ??= []).Add(index);
                    }
                }
            }

            if (indices is null)
                return [];

            indices.Sort();
            var result = new List<(int V, int W)>(indices.Count);
            foreach (var index in indices)
            {
                result.Add(_edges[index]);
            }

            return result;
        }
    }

    private sealed class SortResult
    {
        public List<int> Nodes { get; set; } = [];

        public double? Barycenter { get; set; }

        public double Weight { get; set; }
    }

    private sealed class Entry
    {
        public required int Node { get; init; }

        /// <summary>Gets or sets the nodes of the entry: the node, or the content of the cluster.</summary>
        public List<int> Nodes { get; set; } = [];

        public double? Barycenter { get; set; }

        public double Weight { get; set; }

        public int Index { get; set; }

        public int InDegree { get; set; }

        /// <summary>Gets or sets the entries already placed that must be on the left of this one, or <see langword="null"/> for none.</summary>
        public List<Entry>? In { get; set; }

        /// <summary>Gets or sets the entries that must be on the right of this one, or <see langword="null"/> for none.</summary>
        public List<Entry>? Out { get; set; }

        public bool Merged { get; set; }
    }

    private static List<Entry> ResolveConflicts(List<Entry> entries, ConstraintGraph constraints)
    {
        // Without constraints (no cluster in the rank yet), no entry has a constraint edge
        if (!constraints.IsEmpty)
        {
            var mapped = new Dictionary<int, Entry>(entries.Count);
            foreach (var entry in entries)
            {
                mapped[entry.Node] = entry;
            }

            foreach (var (v, w) in constraints.GetEdgesBetween(mapped))
            {
                if (mapped.TryGetValue(v, out var entryV) && mapped.TryGetValue(w, out var entryW))
                {
                    entryW.InDegree++;
                    (entryV.Out ??= []).Add(entryW);
                }
            }
        }

        var sources = new List<Entry>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry.InDegree == 0)
            {
                sources.Add(entry);
            }
        }

        var result = new List<Entry>(entries.Count);
        while (sources.Count > 0)
        {
            var entry = sources[^1];
            sources.RemoveAt(sources.Count - 1);
            result.Add(entry);
            if (entry.In is { } inEntries)
            {
                for (var i = inEntries.Count - 1; i >= 0; i--)
                {
                    var uEntry = inEntries[i];
                    if (uEntry.Merged)
                        continue;

                    if (uEntry.Barycenter is null || entry.Barycenter is null || uEntry.Barycenter >= entry.Barycenter)
                    {
                        MergeEntries(entry, uEntry);
                    }
                }
            }

            if (entry.Out is { } outEntries)
            {
                foreach (var wEntry in outEntries)
                {
                    (wEntry.In ??= []).Add(entry);
                    if (--wEntry.InDegree == 0)
                    {
                        sources.Add(wEntry);
                    }
                }
            }
        }

        // The entries of a cycle of constraints, which should not happen, keep their place
        foreach (var entry in entries)
        {
            if (entry.InDegree > 0 && !result.Contains(entry))
            {
                result.Add(entry);
            }
        }

        // Remove the merged entries, keeping the order of the others
        result.RemoveAll(entry => entry.Merged);
        return result;
    }

    private static void MergeEntries(Entry target, Entry source)
    {
        var sum = 0.0;
        var weight = 0.0;
        if (target.Weight != 0 && target.Barycenter is { } targetBarycenter)
        {
            sum += targetBarycenter * target.Weight;
            weight += target.Weight;
        }

        if (source.Weight != 0 && source.Barycenter is { } sourceBarycenter)
        {
            sum += sourceBarycenter * source.Weight;
            weight += source.Weight;
        }

        target.Nodes = [.. source.Nodes, .. target.Nodes];
        target.Barycenter = weight == 0 ? null : sum / weight;
        target.Weight = weight;
        target.Index = Math.Min(source.Index, target.Index);
        source.Merged = true;
    }

    private static SortResult Sort(List<Entry> entries, bool biasRight)
    {
        var sortable = new List<Entry>(entries.Count);
        var unsortable = new List<Entry>();
        var nodeCount = 0;
        foreach (var entry in entries)
        {
            (entry.Barycenter is null ? unsortable : sortable).Add(entry);
            nodeCount += entry.Nodes.Count;
        }

        // The indices of the entries are distinct, so the order does not depend on the stability of the sort
        unsortable.Sort((a, b) => b.Index.CompareTo(a.Index));
        sortable.Sort((a, b) =>
        {
            var comparison = a.Barycenter!.Value.CompareTo(b.Barycenter!.Value);
            if (comparison != 0)
                return comparison;

            return biasRight ? b.Index.CompareTo(a.Index) : a.Index.CompareTo(b.Index);
        });

        var nodes = new List<int>(nodeCount);
        var sum = 0.0;
        var weight = 0.0;
        var index = ConsumeUnsortable(nodes, unsortable, 0);
        foreach (var entry in sortable)
        {
            index += entry.Nodes.Count;
            nodes.AddRange(entry.Nodes);
            sum += entry.Barycenter!.Value * entry.Weight;
            weight += entry.Weight;
            index = ConsumeUnsortable(nodes, unsortable, index);
        }

        // The entries of an index past the end
        while (unsortable.Count > 0)
        {
            nodes.AddRange(unsortable[^1].Nodes);
            unsortable.RemoveAt(unsortable.Count - 1);
        }

        var result = new SortResult { Nodes = nodes };
        if (weight != 0)
        {
            result.Barycenter = sum / weight;
            result.Weight = weight;
        }

        return result;
    }

    private static int ConsumeUnsortable(List<int> nodes, List<Entry> unsortable, int index)
    {
        while (unsortable.Count > 0 && unsortable[^1].Index <= index)
        {
            nodes.AddRange(unsortable[^1].Nodes);
            unsortable.RemoveAt(unsortable.Count - 1);
            index++;
        }

        return index;
    }}
