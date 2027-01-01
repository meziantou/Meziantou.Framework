using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Css;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

#pragma warning disable CA5394 // The changes are reproducible (seeded), not secret

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>The collections of the layout whose items are in blocks, which are never large objects.</summary>
public sealed class BlockCollectionTests
{
    private static readonly string?[] PseudoElements = [null, "before", "after"];

    [Fact]
    public void BlockList_BlocksAreNotLargeObjects()
    {
        Assert.True(BlockList<BreakCandidate>.BlockSize > 1);
        Assert.True((BlockList<BreakCandidate>.BlockSize * Unsafe.SizeOf<BreakCandidate>()) + 100 < 85_000);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(1000)]
    public void BlockList_HasTheItemsOfAList(int count)
    {
        var random = new Random(count);
        var list = new BlockList<BreakCandidate>();
        var expected = new List<BreakCandidate>();
        for (var i = 0; i < count; i++)
        {
            // (several candidates at the same position)
            var candidate = new BreakCandidate(random.Next(count / 4), i, BreakAppeal.Perfect) { Sequence = random.Next(3) };
            list.Add(candidate);
            expected.Add(candidate);
        }

        AssertItems();
        for (var i = 0; i < count / 10; i++)
        {
            var index = random.Next(expected.Count);
            list.RemoveAt(index);
            expected.RemoveAt(index);
            index = random.Next(expected.Count);
            list[index] = list[index] with { Appeal = BreakAppeal.Forced };
            expected[index] = expected[index] with { Appeal = BreakAppeal.Forced };
        }

        AssertItems();
        list.SortStable(static (ref readonly left, ref readonly right) => left.Sequence.CompareTo(right.Sequence));
        expected = [.. expected.OrderBy(candidate => candidate.Sequence)];
        AssertItems();

        // The equal items are in the same order as in a list
        list.Sort(static (ref readonly left, ref readonly right) => left.Position.CompareTo(right.Position));
        expected.Sort(static (left, right) => left.Position.CompareTo(right.Position));
        AssertItems();
        list.Sort(static (ref readonly left, ref readonly right) => left.Position.CompareTo(right.Position));
        expected.Sort(static (left, right) => left.Position.CompareTo(right.Position));
        AssertItems();

        void AssertItems()
        {
            var items = new List<BreakCandidate>();
            foreach (ref readonly var item in list)
            {
                items.Add(item);
            }

            Assert.Equal(expected.Count, list.Count);
            Assert.Equal(expected, items);
        }
    }

    [Fact]
    public void BlockList_IndexOutOfRange_Throws()
    {
        var list = new BlockList<int>();
        Assert.Throws<ArgumentOutOfRangeException>(() => list[0]);
        list.Add(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => list.RemoveAt(1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(17)]
    [InlineData(6000)]
    public void NodeTable_HasTheEntriesOfADictionary(int count)
    {
        var random = new Random(count);
        var document = new Document();
        var nodes = Enumerable.Range(0, count).Select(_ => document.CreateTextNode("")).ToArray();
        var table = new NodeTable<Text, string>();
        var expected = new Dictionary<(Text Node, string? PseudoElement), string>();
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < count * 2; i++)
            {
                var key = (nodes[random.Next(count)], PseudoElements[random.Next(PseudoElements.Length)]);
                var value = i.ToString(CultureInfo.InvariantCulture);
                switch (random.Next(4))
                {
                    case 0:
                        Assert.Equal(expected.Remove(key, out var removedExpected), table.Remove(key, out var removed));
                        Assert.Same(removedExpected, removed);
                        break;
                    case 1:
                        Assert.Equal(expected.TryAdd(key, value), table.TryAdd(key, value));
                        break;
                    default:
                        expected[key] = value;
                        table[key] = value;
                        break;
                }
            }

            AssertEntries();

            // The entries can be removed while they are enumerated
            foreach (var key in table.Keys)
            {
                if (key.PseudoElement is null)
                {
                    table.Remove(key);
                }
            }

            foreach (var key in expected.Keys)
            {
                if (key.PseudoElement is null)
                {
                    expected.Remove(key);
                }
            }

            AssertEntries();
            if (pass == 0)
            {
                table.Clear();
                expected.Clear();
                AssertEntries();
            }
        }

        void AssertEntries()
        {
            Assert.Equal(expected.Count, table.Count);
            Assert.Equal(expected.ToArray(), table.ToArray());
            foreach (var node in nodes)
            {
                foreach (var pseudoElement in PseudoElements)
                {
                    Assert.Same(expected.GetValueOrDefault((node, pseudoElement)), table.GetValueOrDefault((node, pseudoElement)));
                    Assert.Equal(expected.ContainsKey((node, pseudoElement)), table.TryGetValue((node, pseudoElement), out _));
                }
            }
        }
    }
}
