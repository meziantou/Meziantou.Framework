using System.Collections;
using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.HumanReadable;

namespace Meziantou.Framework.HumanReadableSerializerFuzz;

/// <summary>
/// Serializes an object graph built from the input: objects, lists, dictionaries and hashtables whose references point to
/// other nodes of the graph, sometimes through a struct. The serializer must report a cycle exactly when a node refers to
/// one of the nodes containing it, and must write an instance shared without a cycle each time.
/// </summary>
public static class HumanReadableSerializerGraphFuzzTargets
{
    private const int MaxNodeCount = 8;
    private const int EdgeCount = 2;
    private const byte StructFlag = 0x80;

    private static readonly HumanReadableSerializerOptions ThrowOptions = CreateOptions(HumanReadableCycleHandling.Throw);
    private static readonly HumanReadableSerializerOptions WriteMarkerOptions = CreateOptions(HumanReadableCycleHandling.WriteMarker);

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("human-readable-serializer-graph", SerializeGraph) { Seeds = GetSeeds },
    ];

    private static HumanReadableSerializerOptions CreateOptions(HumanReadableCycleHandling cycleHandling)
    {
        var options = new HumanReadableSerializerOptions { CycleHandling = cycleHandling };
        options.MakeReadOnly();
        return options;
    }

    /// <summary>
    /// The input is the number of nodes, then for each node its kind and the targets of its two references.
    /// A target is a node index, the node count meaning <see langword="null"/>; bit 7 wraps the reference in a struct.
    /// </summary>
    private static void SerializeGraph(ReadOnlySpan<byte> data)
    {
        var nodeCount = 1 + (FuzzInput.ReadByte(ref data) % MaxNodeCount);
        var kinds = new NodeKind[nodeCount];
        var edges = new byte[nodeCount * EdgeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            kinds[i] = (NodeKind)(FuzzInput.ReadByte(ref data) % 4);
            for (var j = 0; j < EdgeCount; j++)
            {
                edges[(i * EdgeCount) + j] = FuzzInput.ReadByte(ref data);
            }
        }

        var root = BuildGraph(nodeCount, kinds, edges);
        var hasCycle = HasCycle(nodeCount, edges);

        var markerOutput = HumanReadableSerializer.Serialize(root, WriteMarkerOptions);
        FuzzAssert.Equal(hasCycle, markerOutput.Contains("<cycle: $", StringComparison.Ordinal), "The cycle marker does not match the cycles of the graph");

        string? output = null;
        HumanReadableSerializerException? exception = null;
        try
        {
            output = HumanReadableSerializer.Serialize(root, ThrowOptions);
        }
        catch (HumanReadableSerializerException ex)
        {
            exception = ex;
        }

        if (!hasCycle)
        {
            FuzzAssert.True(exception is null, "A graph without a cycle throws: " + exception?.Message);
            FuzzAssert.Equal(output, markerOutput, "The cycle handling changes the output of a graph without a cycle");
            return;
        }

        FuzzAssert.True(exception is not null, "A graph with a cycle does not throw");

        // "Cycle detected: <path> refers to <ancestor path> (<type>)."
        var message = exception.Message;
        const string Prefix = "Cycle detected: ";
        const string Separator = " refers to ";
        FuzzAssert.True(message.StartsWith(Prefix, StringComparison.Ordinal), "Unexpected message: " + message);
        var separatorIndex = message.IndexOf(Separator, StringComparison.Ordinal);
        FuzzAssert.True(separatorIndex > 0, "Unexpected message: " + message);
        var typeIndex = message.LastIndexOf(" (", StringComparison.Ordinal);
        FuzzAssert.True(typeIndex > separatorIndex, "Unexpected message: " + message);

        var path = message[Prefix.Length..separatorIndex];
        var ancestorPath = message[(separatorIndex + Separator.Length)..typeIndex];
        FuzzAssert.True(path.StartsWith('$', StringComparison.Ordinal) && ancestorPath.StartsWith('$', StringComparison.Ordinal), "A path does not start at the root: " + message);
        FuzzAssert.True(path.Length > ancestorPath.Length && path.StartsWith(ancestorPath, StringComparison.Ordinal), "The value does not refer to one of its ancestors: " + message);
    }

    private static object BuildGraph(int nodeCount, NodeKind[] kinds, byte[] edges)
    {
        var nodes = new object[nodeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            nodes[i] = kinds[i] switch
            {
                NodeKind.Object => new GraphNode { Name = "n" + i.ToString(CultureInfo.InvariantCulture) },
                NodeKind.List => new List<object?>(),
                NodeKind.Dictionary => new Dictionary<string, object?>(StringComparer.Ordinal),
                _ => new Hashtable(),
            };
        }

        for (var i = 0; i < nodeCount; i++)
        {
            var first = GetReference(nodes, edges[i * EdgeCount]);
            var second = GetReference(nodes, edges[(i * EdgeCount) + 1]);
            switch (nodes[i])
            {
                case GraphNode node:
                    node.First = first;
                    node.Second = second;
                    break;

                case List<object?> list:
                    list.Add(first);
                    list.Add(second);
                    break;

                case Dictionary<string, object?> dictionary:
                    dictionary["first"] = first;
                    dictionary["second key"] = second;
                    break;

                case Hashtable hashtable:
                    hashtable["first"] = first;
                    hashtable["second"] = second;
                    break;
            }
        }

        return nodes[0];
    }

    private static object? GetReference(object[] nodes, byte edge)
    {
        var target = GetTarget(nodes.Length, edge);
        if (target < 0)
            return null;

        return (edge & StructFlag) != 0 ? new GraphStruct { Value = nodes[target] } : nodes[target];
    }

    private static int GetTarget(int nodeCount, byte edge)
    {
        var target = (edge & ~StructFlag) % (nodeCount + 1);
        return target == nodeCount ? -1 : target;
    }

    // A cycle is a reference to a node on the path from the root to the current node
    private static bool HasCycle(int nodeCount, byte[] edges)
    {
        var onPath = new bool[nodeCount];
        var done = new bool[nodeCount];
        return Visit(0);

        bool Visit(int node)
        {
            if (onPath[node])
                return true;

            if (done[node])
                return false;

            onPath[node] = true;
            for (var j = 0; j < EdgeCount; j++)
            {
                var target = GetTarget(nodeCount, edges[(node * EdgeCount) + j]);
                if (target >= 0 && Visit(target))
                    return true;
            }

            onPath[node] = false;
            done[node] = true;
            return false;
        }
    }

    private static IEnumerable<FuzzSeed> GetSeeds()
    {
        // The graphs of the unit tests: [node count - 1, then kind, first, second for each node]
        yield return new FuzzSeed("self-reference", new byte[] { 0, 0, 0, 1 });
        yield return new FuzzSeed("loop-of-three-objects", new byte[] { 2, 0, 1, 3, 0, 2, 3, 0, 0, 3 });
        yield return new FuzzSeed("loop-not-including-root", new byte[] { 2, 0, 1, 3, 0, 2, 3, 0, 1, 3 });
        yield return new FuzzSeed("list-containing-itself", new byte[] { 0, 1, 1, 0 });
        yield return new FuzzSeed("cycle-through-list", new byte[] { 1, 0, 1, 2, 1, 0, 2 });
        yield return new FuzzSeed("cycle-through-dictionary", new byte[] { 1, 2, 1, 2, 0, 0, 2 });
        yield return new FuzzSeed("cycle-through-hashtable", new byte[] { 0, 3, 0, 1 });
        yield return new FuzzSeed("cycle-through-struct", new byte[] { 1, 0, 1 | StructFlag, 2, 0, 0, 2 });
        yield return new FuzzSeed("shared-instance", new byte[] { 2, 0, 1, 2, 0, 3, 3, 0, 1, 3 });
        yield return new FuzzSeed("shared-instance-through-structs", new byte[] { 1, 1, 1 | StructFlag, 1 | StructFlag, 0, 2, 2 });
        yield return new FuzzSeed("diamond", new byte[] { 3, 0, 1, 2, 1, 3, 4, 2, 3, 4, 0, 4, 4 });
    }

    private enum NodeKind
    {
        Object,
        List,
        Dictionary,
        Hashtable,
    }

    private sealed class GraphNode
    {
        public string? Name { get; set; }
        public object? First { get; set; }
        public object? Second { get; set; }
    }

    private struct GraphStruct
    {
        public object? Value { get; set; }
    }
}
