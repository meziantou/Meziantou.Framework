using System.Globalization;
using System.Runtime.InteropServices;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The targets of the collections whose items are in blocks (see <c>BlockList</c> and <c>NodeTable</c>): they have the same items, in
/// the same order, as a <see cref="List{T}"/> and a <see cref="Dictionary{TKey, TValue}"/> that had the same changes.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int BlockCollectionsMaxLength = 256;
    private static readonly string?[] NodeTablePseudoElements = [null, "before", "after", "marker"];

    [FuzzTarget("webplatform-block-list", MaxLength = BlockCollectionsMaxLength)]
    [FuzzSeedSource(nameof(GetBlockCollectionsSeeds))]
    public static void BlockListTarget(ReadOnlySpan<byte> data)
    {
        // (the items are so large that a block only has a few of them)
        var list = new BlockList<FuzzLargeItem>();
        var model = new List<(int Key, int Id)>();
        for (var i = 0; i < data.Length; i++)
        {
            // The change, and the key of an item or its index
            var argument = data[i] >> 3;
            switch (data[i] & 7)
            {
                case 1 when model.Count > 0:
                    list.RemoveAt(argument % model.Count);
                    model.RemoveAt(argument % model.Count);
                    break;
                case 2 when model.Count > 0:
                    list[argument % model.Count] = new FuzzLargeItem(argument, i);
                    model[argument % model.Count] = (argument, i);
                    break;
                case 4:
                    list.Sort(static (ref readonly left, ref readonly right) => left.Key.CompareTo(right.Key));
                    model.Sort(static (left, right) => left.Key.CompareTo(right.Key));
                    break;
                case 5:
                    list.SortStable(static (ref readonly left, ref readonly right) => left.Key.CompareTo(right.Key));
                    model = [.. model.OrderBy(item => item.Key)];
                    break;
                default:
                    list.Add(new FuzzLargeItem(argument, i));
                    model.Add((argument, i));
                    break;
            }
        }

        FuzzAssert.Equal(model.Count, list.Count, "The number of items");
        var index = 0;
        foreach (ref readonly var item in list)
        {
            FuzzAssert.Equal(model[index], (item.Key, item.Id), "The enumerated item");
            FuzzAssert.Equal(model[index], (list[index].Key, list[index].Id), "The item at an index");
            index++;
        }

        FuzzAssert.Equal(model.Count, index, "The number of enumerated items");
    }

    [FuzzTarget("webplatform-node-table", MaxLength = BlockCollectionsMaxLength)]
    [FuzzSeedSource(nameof(GetBlockCollectionsSeeds))]
    public static void NodeTableTarget(ReadOnlySpan<byte> data)
    {
        const int RunLength = 64;
        var document = new Document();
        var nodes = new List<Text>();
        var table = new NodeTable<Text, object>();
        var model = new Dictionary<(Text Node, string? PseudoElement), object>();
        for (; data.Length >= 2; data = data[2..])
        {
            // The change, the name of pseudo-element of the key, and its node
            var key = (Node: GetNode(data[1]), PseudoElement: NodeTablePseudoElements[(data[0] >> 3) % NodeTablePseudoElements.Length]);
            var value = new object();
            switch (data[0] & 7)
            {
                case 1:
                    FuzzAssert.Equal(model.Remove(key, out var expected), table.Remove(key, out var removed), "An entry is removed");
                    FuzzAssert.True(ReferenceEquals(expected, removed), "The value of the removed entry");
                    break;
                case 2:
                    FuzzAssert.Equal(model.TryAdd(key, value), table.TryAdd(key, value), "An entry is added");
                    break;
                case 4:
                    // (enough entries for several blocks)
                    for (var i = 0; i < RunLength; i++)
                    {
                        var node = GetNode((data[1] * RunLength) + i);
                        model[(node, key.PseudoElement)] = value;
                        table[(node, key.PseudoElement)] = value;
                    }

                    break;
                case 5:
                    // (the entries can be removed while they are enumerated)
                    var index = 0;
                    foreach (var current in table.Keys)
                    {
                        if (index++ % (data[1] + 1) == 0)
                        {
                            table.Remove(current);
                        }
                    }

                    index = 0;
                    foreach (var current in model.Keys)
                    {
                        if (index++ % (data[1] + 1) == 0)
                        {
                            model.Remove(current);
                        }
                    }

                    break;
                case 6 when data[1] < 16:
                    table.Clear();
                    model.Clear();
                    break;
                default:
                    model[key] = value;
                    table[key] = value;
                    break;
            }

            FuzzAssert.Equal(model.Count, table.Count, "The number of entries");
            FuzzAssert.True(ReferenceEquals(model.GetValueOrDefault(key), table.GetValueOrDefault(key)), "The value of a key");
        }

        foreach (var node in nodes)
        {
            foreach (var pseudoElement in NodeTablePseudoElements)
            {
                FuzzAssert.True(ReferenceEquals(model.GetValueOrDefault((node, pseudoElement)), table.GetValueOrDefault((node, pseudoElement))), "The value of a key");
            }
        }

        FuzzAssert.True(model.SequenceEqual(table.ToArray()), "The entries are enumerated in the order of a dictionary");

        Text GetNode(int index)
        {
            while (nodes.Count <= index)
            {
                nodes.Add(document.CreateTextNode(""));
            }

            return nodes[index];
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBlockCollectionsSeeds()
    {
        // Additions only, then other changes
        yield return ("block-collections-add", [.. Enumerable.Range(0, 40).Select(i => (byte)((i * 56) & 0xF8))]);
        yield return ("block-collections-sort", [.. Enumerable.Range(0, 40).Select(i => (byte)((i * 56) & 0xF8)), 4, 5]);
        yield return ("block-collections-stable-sort", [.. Enumerable.Range(0, 40).Select(i => (byte)((i * 24) & 0x38)), 5, 4]);
        yield return ("block-collections-runs", [4, 0, 4, 5, 12, 9, 5, 3, 20, 2, 5, 1, 4, 30, 1, 7, 6, 0, 4, 40]);
        var random = new Random(42);
        for (var i = 0; i < 8; i++)
        {
            var data = new byte[BlockCollectionsMaxLength >> (i % 4)];
#pragma warning disable CA5394 // The seeds are reproducible, not secret
            random.NextBytes(data);
#pragma warning restore CA5394
            yield return ("block-collections-" + i.ToString(CultureInfo.InvariantCulture), data);
        }
    }

    [StructLayout(LayoutKind.Sequential, Size = 8 * 1024)]
    private struct FuzzLargeItem(int key, int id)
    {
        public int Key = key;
        public int Id = id;
    }
}
