using System.Collections;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.HumanReadable;

namespace Meziantou.Framework.HumanReadableSerializerFuzz;

/// <summary>
/// Serializes an object graph built from the input: objects, lists, dictionaries and hashtables whose references point to
/// other nodes of the graph, sometimes through a struct. The serializer must report a cycle exactly when a node refers to
/// one of the nodes containing it, and must write an instance shared without a cycle each time. Following the two paths
/// that it reports from the root must give the same node, so each path identifies one node.
/// </summary>
public static class HumanReadableSerializerGraphFuzzTargets
{
    private const int MaxNodeCount = 8;
    private const int EdgeCount = 2;
    private const byte StructFlag = 0x80;
    private const int KindCount = 4;

    // The second key of the dictionaries. The first one is also the key of the existing inputs.
    private static readonly string[] Keys = ["second key", "a\"b", "a\\b", "a\\\"b", "a\nb", "a\\nb", "a\tb", "a\u2028\u0085\r\n\fb", "a\\u2028b", "\"].first[\"", "\0\u007F\u009F", "", "\\", "first\\", "é\u00A0", "[0]"];

    private static readonly HumanReadableSerializerOptions ThrowOptions = CreateOptions(HumanReadableCycleHandling.Throw);
    private static readonly HumanReadableSerializerOptions WriteMarkerOptions = CreateOptions(HumanReadableCycleHandling.WriteMarker);

    private static HumanReadableSerializerOptions CreateOptions(HumanReadableCycleHandling cycleHandling)
    {
        var options = new HumanReadableSerializerOptions { CycleHandling = cycleHandling };
        options.MakeReadOnly();
        return options;
    }

    /// <summary>
    /// The input is the number of nodes, then for each node its kind (bits 2 to 5: the second key of a dictionary) and the targets of its two references.
    /// A target is a node index, the node count meaning <see langword="null"/>; bit 7 wraps the reference in a struct.
    /// </summary>
    [FuzzTarget("human-readable-serializer-graph")]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void SerializeGraph(ReadOnlySpan<byte> data)
    {
        var nodeCount = 1 + (FuzzReader.ReadByte(ref data) % MaxNodeCount);
        var kinds = new NodeKind[nodeCount];
        var keys = new string[nodeCount];
        var edges = new byte[nodeCount * EdgeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            var kind = FuzzReader.ReadByte(ref data);
            kinds[i] = (NodeKind)(kind % KindCount);
            keys[i] = Keys[kind / KindCount % Keys.Length];
            for (var j = 0; j < EdgeCount; j++)
            {
                edges[(i * EdgeCount) + j] = FuzzReader.ReadByte(ref data);
            }
        }

        var root = BuildGraph(nodeCount, kinds, keys, edges);
        var hasCycle = HasCycle(nodeCount, edges);

        var markerOutput = HumanReadableSerializer.Serialize(root, WriteMarkerOptions);
        FuzzAssert.Equal(hasCycle, markerOutput.Contains("<cycle: $", StringComparison.Ordinal), "The cycle marker does not match the cycles of the graph");
        foreach (var line in markerOutput.Split('\n'))
        {
            // The names are written before the marker, and none of them contains its start
            var markerIndex = line.IndexOf("<cycle: $", StringComparison.Ordinal);
            if (markerIndex >= 0)
            {
                FuzzAssert.True(line.EndsWith('>', StringComparison.Ordinal), $"The cycle marker is not on one line: {markerOutput}");
                FuzzAssert.True(ResolvePath(root, line[(markerIndex + "<cycle: ".Length)..^1]) is not null, $"The path of the cycle marker is invalid: {markerOutput}");
            }
        }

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

        var node = ResolvePath(root, path);
        FuzzAssert.True(node is not null, $"The path of the value is invalid: {message}");
        FuzzAssert.True(ReferenceEquals(node, ResolvePath(root, ancestorPath)), $"The two paths are not those of the same node: {message}");
    }

    // Returns null when the path does not exist
    private static object? ResolvePath(object root, string path)
    {
        object? current = root;
        var index = 1;
        while (index < path.Length && current is not null)
        {
            string name;
            var isIndex = false;
            if (path[index] is '.')
            {
                var start = ++index;
                while (index < path.Length && path[index] is not ('.' or '['))
                {
                    index++;
                }

                name = path[start..index];
            }
            else if (path.AsSpan(index).StartsWith("[\"", StringComparison.Ordinal))
            {
                index += 2;
                var sb = new StringBuilder();
                while (path[index] is not '"')
                {
                    var c = path[index++];
                    if (c is '\\')
                    {
                        c = path[index++];
                        if (c is 'u')
                        {
                            c = (char)int.Parse(path.AsSpan(index, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
                            index += 4;
                        }
                        else
                        {
                            c = c switch { 'r' => '\r', 'n' => '\n', 't' => '\t', 'f' => '\f', _ => c };
                        }
                    }

                    sb.Append(c);
                }

                index++;
                FuzzAssert.True(path[index++] is ']', $"Invalid path: {path}");
                name = sb.ToString();
            }
            else
            {
                var end = path.IndexOf(']', index, StringComparison.Ordinal);
                name = path[(index + 1)..end];
                index = end + 1;
                isIndex = true;
            }

            current = isIndex ? GetItem(current, int.Parse(name, NumberStyles.None, CultureInfo.InvariantCulture)) : GetMember(current, name);
        }

        return current;

        static object? GetItem(object value, int index) => value switch
        {
            List<object?> list => list[index],

            // A dictionary with a key that has several lines is written as a list of entries
            Dictionary<string, object?> dictionary => dictionary.ElementAt(index),
            Hashtable hashtable => hashtable.Cast<DictionaryEntry>().OrderBy(entry => (string)entry.Key, StringComparer.Ordinal).ElementAt(index),
            _ => null,
        };

        static object? GetMember(object value, string name) => value switch
        {
            GraphNode node => name switch { nameof(GraphNode.First) => node.First, nameof(GraphNode.Second) => node.Second, _ => null },
            RenamedGraphNode node => name switch { nameof(RenamedGraphNode.First) => node.First, RenamedGraphNode.SecondName => node.Second, _ => null },
            GraphStruct graphStruct when name is nameof(GraphStruct.Value) => graphStruct.Value,
            KeyValuePair<string, object?> entry when name is nameof(entry.Value) => entry.Value,
            DictionaryEntry entry when name is nameof(entry.Value) => entry.Value,
            Dictionary<string, object?> dictionary => dictionary.GetValueOrDefault(name),
            Hashtable hashtable => hashtable[name],
            _ => null,
        };
    }

    private static object BuildGraph(int nodeCount, NodeKind[] kinds, string[] keys, byte[] edges)
    {
        var nodes = new object[nodeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            nodes[i] = kinds[i] switch
            {
                NodeKind.Object when keys[i] != Keys[0] => new RenamedGraphNode(),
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

                case RenamedGraphNode node:
                    node.First = first;
                    node.Second = second;
                    break;

                case List<object?> list:
                    list.Add(first);
                    list.Add(second);
                    break;

                case Dictionary<string, object?> dictionary:
                    dictionary["first"] = first;
                    dictionary[keys[i]] = second;
                    break;

                case Hashtable hashtable:
                    hashtable["first"] = first;
                    hashtable[keys[i]] = second;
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

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        // The graphs of the unit tests: [node count - 1, then kind, first, second for each node]
        yield return ("self-reference", [0, 0, 0, 1]);
        yield return ("loop-of-three-objects", [2, 0, 1, 3, 0, 2, 3, 0, 0, 3]);
        yield return ("loop-not-including-root", [2, 0, 1, 3, 0, 2, 3, 0, 1, 3]);
        yield return ("list-containing-itself", [0, 1, 1, 0]);
        yield return ("cycle-through-list", [1, 0, 1, 2, 1, 0, 2]);
        yield return ("cycle-through-dictionary", [1, 2, 1, 2, 0, 0, 2]);
        yield return ("cycle-through-hashtable", [0, 3, 0, 1]);
        yield return ("cycle-through-struct", [1, 0, 1 | StructFlag, 2, 0, 0, 2]);
        yield return ("shared-instance", [2, 0, 1, 2, 0, 3, 3, 0, 1, 3]);
        yield return ("shared-instance-through-structs", [1, 1, 1 | StructFlag, 1 | StructFlag, 0, 2, 2]);
        yield return ("diamond", [3, 0, 1, 2, 1, 3, 4, 2, 3, 4, 0, 4, 4]);

        // The same cycle under each key: in a dictionary, in a hashtable and in an object with a renamed member
        for (var i = 1; i < Keys.Length; i++)
        {
            foreach (var kind in new[] { NodeKind.Object, NodeKind.Dictionary, NodeKind.Hashtable })
            {
                var value = (byte)((i * KindCount) + (int)kind);
                yield return (FormattableString.Invariant($"cycle-under-key-{i}-of-{kind}"), [1, value, 2, 1, value, 2, 1]);
            }
        }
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

    private sealed class RenamedGraphNode
    {
        public const string SecondName = "a\n\"b\\\u2029";

        public object? First { get; set; }

        [HumanReadablePropertyName(SecondName)]
        public object? Second { get; set; }
    }

    private struct GraphStruct
    {
        public object? Value { get; set; }
    }
}
