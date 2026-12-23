using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Assertions.Fuzz;

/// <summary>
/// <c>assertions-json</c> and <c>assertions-dictionaries</c>: two trees of values are compared with
/// <c>Assert.Equivalent</c>, as JSON documents and as dictionaries. The result must match a model: each tree is written as
/// a canonical text, in which equivalent values are written the same way, and the trees are equivalent exactly when their
/// texts are equal. The assertions must not throw anything but an <see cref="AssertionException"/>.
/// </summary>
/// <remarks>
/// The input starts with three option bytes: the flags (<see cref="TreeFlags"/>), the types of the two roots, and the
/// node of the actual tree to change. The rest is read as a tree: each node is a byte, whose low 3 bits are its kind and
/// whose high bits are its value or its number of children. An entry of an object reads its name before its value.
/// </remarks>
public static partial class AssertionsFuzzTargets
{
    private const int MaxTreeNodes = 500;
    private const int MaxTreeDepth = 40;

    // The names and the texts, as they are written in a JSON document, and the text they hold. A document can escape a
    // lone surrogate, which is not a valid text. Several names only differ by case, or by how they are escaped.
    private static readonly (string Json, string Text)[] TreeTexts =
    [
        ("a", "a"), ("A", "A"), ("b", "b"), ("B", "B"), ("", ""), ("1", "1"), ("\\u0061", "a"), ("a\\n\\\"", "a\n\""),
        ("\\ud800", "\uD800"), ("\\uD800", "\uD800"), ("\\ud801", "\uD801"), ("\\\\ud800", "\\ud800"), ("\\ud800a", "\uD800a"), ("\\ud800A", "\uD800A"), ("\\ud83d\\ude00", "\U0001F600"), ("\U0001F600", "\U0001F600"),
    ];

    // Some of the numbers are equal
    private static readonly string[] TreeNumbers = ["0", "1", "1.0", "1e0", "2", "-1", "0.5", "5e-1", "100", "1e2", "10000000000"];

    [Flags]
    private enum TreeFlags : byte
    {
        None = 0,
        IgnoreStringCase = 0x01,
        IgnoreCollectionOrder = 0x02,

        /// <summary>The entries of the objects of the actual tree are in reverse order.</summary>
        ReverseEntries = 0x04,

        /// <summary>The items of the arrays of the actual tree are in reverse order.</summary>
        ReverseItems = 0x08,

        /// <summary>The case of the names and of the texts of the actual tree is changed.</summary>
        ChangeCase = 0x10,

        /// <summary>A node of the actual tree is replaced.</summary>
        ReplaceNode = 0x20,

        /// <summary>The actual tree is read from the rest of the input, instead of being a copy of the expected one.</summary>
        OtherTree = 0x40,
    }

    private enum TreeKind
    {
        Null,
        Boolean,
        Number,
        Text,
        Array,
        Object,
    }

    [FuzzTarget("assertions-json", MaxLength = 2048)]
    [FuzzSeedSource(nameof(GetTreeSeeds))]
    internal static void Json(byte flagsByte, byte types, byte replaced, ReadOnlySpan<byte> data)
    {
        var flags = (TreeFlags)flagsByte;
        var (expectedTree, actualTree) = ReadTrees(flags, replaced, data);
        var expectedNode = (types & 1) is not 0;
        var actualNode = (types & 2) is not 0;
        var expected = ParseJson(expectedTree, expectedNode);
        var actual = ParseJson(actualTree, actualNode);

        // JsonObject cannot read an object that has a name with a lone surrogate, so it is not equivalent to anything
        var isReadable = !(expectedNode && HasInvalidName(expectedTree)) && !(actualNode && HasInvalidName(actualTree));
        CheckEquivalent(expected, actual, flags, isReadable && AreTreesEquivalent(expectedTree, actualTree, flags), $"the JSON documents {ToJson(expectedTree)} and {ToJson(actualTree)}");
    }

    [FuzzTarget("assertions-dictionaries", MaxLength = 2048)]
    [FuzzSeedSource(nameof(GetTreeSeeds))]
    internal static void Dictionaries(byte flagsByte, byte types, byte replaced, ReadOnlySpan<byte> data)
    {
        var flags = (TreeFlags)flagsByte;
        var (expectedTree, actualTree) = ReadTrees(flags, replaced, data);
        var expected = ToValue(expectedTree, types & 3);
        var actual = ToValue(actualTree, (types >> 2) & 3);

        CheckEquivalent(expected, actual, flags, AreTreesEquivalent(expectedTree, actualTree, flags, areEmptyCollectionsEqual: true), $"the dictionaries {ToJson(expectedTree)} and {ToJson(actualTree)}");
    }

    private static void CheckEquivalent(object? expected, object? actual, TreeFlags flags, bool expectedResult, string description)
    {
        var options = new EquivalentOptions
        {
            IgnoreStringCase = flags.HasFlag(TreeFlags.IgnoreStringCase),
            IgnoreCollectionOrder = flags.HasFlag(TreeFlags.IgnoreCollectionOrder),
        };

        FuzzAssert.Equal(expectedResult, Passes(() => Assert.Equivalent(expected, actual, options)), $"Equivalent of {description} ({flags})");
        FuzzAssert.Equal(expectedResult, Passes(() => Assert.Equivalent(actual, expected, options)), $"Equivalent of {description}, exchanged ({flags})");
        FuzzAssert.Equal(!expectedResult, Passes(() => Assert.NotEquivalent(expected, actual, options)), $"NotEquivalent of {description} ({flags})");
    }

    // Without any item, a dictionary is the same collection as an array, contrary to a JSON object
    private static bool AreTreesEquivalent(TreeNode expected, TreeNode actual, TreeFlags flags, bool areEmptyCollectionsEqual = false)
    {
        return ToCanonicalText(expected, flags, areEmptyCollectionsEqual) == ToCanonicalText(actual, flags, areEmptyCollectionsEqual);
    }

    private static string ToCanonicalText(TreeNode node, TreeFlags flags, bool areEmptyCollectionsEqual)
    {
        if (areEmptyCollectionsEqual && node is { Kind: TreeKind.Array or TreeKind.Object, Children.Count: 0 })
            return "[]";

        return node.Kind switch
        {
            TreeKind.Null => "null",
            TreeKind.Boolean => node.Value % 2 is 0 ? "false" : "true",
            TreeKind.Number => node.Number.ToString("0.#", CultureInfo.InvariantCulture),
            TreeKind.Text => ToCanonicalName(node.Value, flags),
            TreeKind.Array => "[" + string.Join(',', flags.HasFlag(TreeFlags.IgnoreCollectionOrder) ? node.Children.Select(child => ToCanonicalText(child.Node, flags, areEmptyCollectionsEqual)).Order(StringComparer.Ordinal) : node.Children.Select(child => ToCanonicalText(child.Node, flags, areEmptyCollectionsEqual))) + "]",
            _ => "{" + string.Join(',', node.Children.Select(child => ToCanonicalName(child.Name, flags) + ":" + ToCanonicalText(child.Node, flags, areEmptyCollectionsEqual)).Order(StringComparer.Ordinal)) + "}",
        };
    }

    // Written as numbers, so that a text never looks like the syntax of the canonical text
    private static string ToCanonicalName(int name, TreeFlags flags)
    {
        var text = TreeTexts[name].Text;
        return "'" + string.Join(' ', (flags.HasFlag(TreeFlags.IgnoreStringCase) ? text.ToUpperInvariant() : text).Select(c => (int)c)) + "'";
    }

    private static bool HasInvalidName(TreeNode node)
    {
        return node.Children.Any(child => HasInvalidName(child.Node) || (node.Kind is TreeKind.Object && TreeTexts[child.Name].Text is ['\uD800' or '\uD801', ..]));
    }

    private static object? ParseJson(TreeNode tree, bool asNode)
    {
        var json = ToJson(tree);
        if (asNode)
            return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = MaxTreeDepth + 2 });

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxTreeDepth + 2 });
        return document.RootElement.Clone();
    }

    private static string ToJson(TreeNode node)
    {
        return node.Kind switch
        {
            TreeKind.Null => "null",
            TreeKind.Boolean => node.Value % 2 is 0 ? "false" : "true",
            TreeKind.Number => TreeNumbers[node.Value % TreeNumbers.Length],
            TreeKind.Text => $"\"{TreeTexts[node.Value].Json}\"",
            TreeKind.Array => "[" + string.Join(',', node.Children.Select(child => ToJson(child.Node))) + "]",
            _ => "{" + string.Join(',', node.Children.Select(child => $"\"{TreeTexts[child.Name].Json}\":{ToJson(child.Node)}")) + "}",
        };
    }

    /// <summary>Converts a tree to .NET values. The types of the collections and of the numbers depend on <paramref name="types"/>, and do not change the result of the comparison.</summary>
    private static object? ToValue(TreeNode node, int types)
    {
        switch (node.Kind)
        {
            case TreeKind.Null:
                return null;

            case TreeKind.Boolean:
                return node.Value % 2 is not 0;

            case TreeKind.Number:
                return types switch
                {
                    1 => (double)node.Number,
                    2 when decimal.IsInteger(node.Number) => (long)node.Number,
                    _ => node.Number,
                };

            case TreeKind.Text:
                return TreeTexts[node.Value].Text;

            case TreeKind.Array:
                var items = node.Children.Select(child => ToValue(child.Node, types));
                return types % 2 is 0 ? items.ToArray() : items.ToList();

            default:
                var entries = node.Children.ToDictionary(child => TreeTexts[child.Name].Text, child => ToValue(child.Node, types), StringComparer.Ordinal);
                return types switch
                {
                    1 => new SortedDictionary<string, object?>(entries, StringComparer.Ordinal),
                    2 => new ReadOnlyDictionary<string, object?>(entries),
                    3 => new System.Collections.Hashtable(entries),
                    _ => entries,
                };
        }
    }

    private static (TreeNode Expected, TreeNode Actual) ReadTrees(TreeFlags flags, byte replaced, ReadOnlySpan<byte> data)
    {
        var remainingNodes = MaxTreeNodes;
        var expected = ReadTree(ref data, ref remainingNodes, depth: 0);
        remainingNodes = MaxTreeNodes;
        var actual = flags.HasFlag(TreeFlags.OtherTree) ? ReadTree(ref data, ref remainingNodes, depth: 0) : expected;

        var index = 0;
        return (expected, Change(actual, flags, replaced, FuzzReader.ReadByte(ref data), ref index));
    }

    private static TreeNode ReadTree(ref ReadOnlySpan<byte> data, ref int remainingNodes, int depth)
    {
        remainingNodes--;
        var value = FuzzReader.ReadByte(ref data);
        var kind = (TreeKind)((value & 7) % 6);
        value >>= 3;
        if (kind is not (TreeKind.Array or TreeKind.Object))
            return new TreeNode(kind, value % TreeTexts.Length, []);

        var children = new List<(int Name, TreeNode Node)>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < value && remainingNodes > 0 && depth < MaxTreeDepth && !data.IsEmpty; i++)
        {
            var name = kind is TreeKind.Object ? FuzzReader.ReadByte(ref data) % TreeTexts.Length : 0;
            var child = ReadTree(ref data, ref remainingNodes, depth + 1);

            // An object with twice the same name is not a dictionary, and JsonObject does not read it
            if (kind is TreeKind.Array || names.Add(TreeTexts[name].Text))
            {
                children.Add((name, child));
            }
        }

        return new TreeNode(kind, 0, children);
    }

    private static TreeNode Change(TreeNode node, TreeFlags flags, byte replacedIndex, byte replacement, ref int index)
    {
        if (flags.HasFlag(TreeFlags.ReplaceNode) && index++ == replacedIndex)
            return new TreeNode((TreeKind)(replacement % 4), (replacement >> 2) % TreeTexts.Length, []);

        var children = new List<(int Name, TreeNode Node)>(node.Children.Count);
        foreach (var child in node.Children)
        {
            children.Add((flags.HasFlag(TreeFlags.ChangeCase) ? ChangeCase(child.Name) : child.Name, Change(child.Node, flags, replacedIndex, replacement, ref index)));
        }

        if (flags.HasFlag(node.Kind is TreeKind.Object ? TreeFlags.ReverseEntries : TreeFlags.ReverseItems))
        {
            children.Reverse();
        }

        var value = node.Kind is TreeKind.Text && flags.HasFlag(TreeFlags.ChangeCase) ? ChangeCase(node.Value) : node.Value;
        return new TreeNode(node.Kind, value, children);

        // Exchanges the names that only differ by case, so that the names of an object remain distinct
        static int ChangeCase(int text) => TreeTexts[text].Json switch
        {
            "a" or "\\u0061" => 1,
            "A" => 0,
            "b" => 3,
            "B" => 2,
            "\\ud800a" => 13,
            "\\ud800A" => 12,
            _ => text,
        };
    }

    /// <summary>
    /// The documents of the unit tests (AssertEqualByStructureTests): an object whose properties are in another order, an
    /// array ignoring the order, names that only differ by case, lone surrogates in a text and in a name, null values, and a
    /// difference in an object nested in others, whose comparison took a time exponential in the depth.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetTreeSeeds()
    {
        const TreeFlags IgnoreAll = TreeFlags.IgnoreStringCase | TreeFlags.IgnoreCollectionOrder;
        byte[] simple = [Object(2), 0, Number(1), 2, Array(3), Boolean(1), Text(0), Null()];
        byte[] cases = [Object(4), 0, Number(1), 1, Number(4), 2, Text(0), 3, Text(1)];

        for (byte types = 0; types < 16; types++)
        {
            yield return TreeSeed($"object-{types}", TreeFlags.ReverseEntries, types, 0, simple);
        }

        yield return TreeSeed("array", TreeFlags.ReverseItems, 0, 0, simple);
        yield return TreeSeed("array-unordered", TreeFlags.ReverseItems | IgnoreAll, 0, 0, simple);
        yield return TreeSeed("replaced", TreeFlags.ReplaceNode, 0, 1, [.. simple, 2 | (4 << 2)]);
        yield return TreeSeed("equal-numbers", TreeFlags.ReplaceNode, 0, 1, [.. simple, 2 | (2 << 2)]);
        yield return TreeSeed("null-value", TreeFlags.OtherTree, 1, 0, [Object(1), 0, Null(), Object(0)]);
        yield return TreeSeed("empty", TreeFlags.OtherTree, 0, 0, [Object(0), Array(0)]);
        yield return TreeSeed("null", TreeFlags.OtherTree, 1, 0, [Null(), Null()]);
        yield return TreeSeed("case", TreeFlags.ChangeCase, 0, 0, cases);
        yield return TreeSeed("ignore-case", TreeFlags.ChangeCase | IgnoreAll, 0, 0, cases);
        yield return TreeSeed("surrogate-text", TreeFlags.OtherTree, 0, 0, [Array(2), Text(8), Text(9), Array(2), Text(9), Text(8)]);
        yield return TreeSeed("surrogate-text-node", TreeFlags.OtherTree, 3, 0, [Array(1), Text(8), Array(1), Text(10)]);
        yield return TreeSeed("surrogate-name", TreeFlags.OtherTree, 0, 0, [Object(1), 8, Number(1), Object(1), 9, Number(2)]);
        yield return TreeSeed("surrogate-name-node", TreeFlags.None, 3, 0, [Object(1), 8, Number(1)]);

        byte[] nested = [.. Enumerable.Repeat<byte[]>([Object(1), 0], 30).SelectMany(bytes => bytes), Number(1)];
        yield return TreeSeed("nested", TreeFlags.ReplaceNode, 0, 30, [.. nested, 2 | (4 << 2)]);
        yield return TreeSeed("nested-node-ignore-case", TreeFlags.ReplaceNode | IgnoreAll, 3, 30, [.. nested, 2 | (4 << 2)]);

        static byte Null() => (byte)TreeKind.Null;
        static byte Boolean(int value) => (byte)((int)TreeKind.Boolean | (value << 3));
        static byte Number(int value) => (byte)((int)TreeKind.Number | (value << 3));
        static byte Text(int value) => (byte)((int)TreeKind.Text | (value << 3));
        static byte Array(int count) => (byte)((int)TreeKind.Array | (count << 3));
        static byte Object(int count) => (byte)((int)TreeKind.Object | (count << 3));
        static (string Name, byte[] Data) TreeSeed(string name, TreeFlags flags, byte types, byte replaced, byte[] tree) => ($"tree-{name}", [(byte)flags, types, replaced, .. tree]);
    }

    private sealed record TreeNode(TreeKind Kind, int Value, List<(int Name, TreeNode Node)> Children)
    {
        public decimal Number => decimal.Parse(TreeNumbers[Value % TreeNumbers.Length], NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
