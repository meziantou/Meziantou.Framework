using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Assertions.Fuzz;

/// <summary>
/// <c>assertions-unordered</c>: <c>Assert.EqualUnordered</c> compares key-value pairs and tuples that contain a collection
/// with a permutation of the same items, in which one item may be replaced. It succeeds exactly when both sides have the
/// same items, compared by content, and <c>Assert.NotEqualUnordered</c> gives the opposite result.
/// </summary>
/// <remarks>
/// The input starts with an option byte (bit 0: replace an item, bit 1: tuples instead of pairs, bit 2: as lazy
/// sequences), the index of the item to replace and the seed of the permutation. Then each item reads its key and its
/// collection: a byte whose low bits are the number of values, followed by the values.
/// </remarks>
public static partial class AssertionsFuzzTargets
{
    private const int MaxUnorderedItems = 60;

    [FuzzTarget("assertions-unordered", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetUnorderedSeeds))]
    internal static void Unordered(byte flags, byte replaced, byte seed, ReadOnlySpan<byte> data)
    {
        var items = new List<(int Key, int[] Values)>();
        while (!data.IsEmpty && items.Count < MaxUnorderedItems)
        {
            items.Add(ReadItem(ref data));
        }

        var expected = items.ToArray();
        if ((flags & 1) is not 0 && expected.Length >= 2)
        {
            // The last item replaces another one
            items[replaced % (items.Count - 1)] = items[^1];
            expected = expected[..^1];
            items.RemoveAt(items.Count - 1);
        }

        var actual = items.ToArray();
#pragma warning disable CA5394 // Do not use insecure randomness: the permutation only depends on the input
        new Random(seed).Shuffle(actual);
#pragma warning restore CA5394

        var model = expected.Select(Describe).Order(StringComparer.Ordinal).SequenceEqual(actual.Select(Describe).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        var isLazy = (flags & 4) is not 0;
        if ((flags & 2) is not 0)
        {
            Check(Array.ConvertAll(expected, item => (item.Key, item.Values)), Array.ConvertAll(actual, item => (item.Key, (int[])item.Values.Clone())));
            Check(Array.ConvertAll(expected, item => Tuple.Create(item.Values.ToList(), "a")), Array.ConvertAll(actual, item => Tuple.Create(item.Values.ToList(), "a")), ignoreKey: true);
        }
        else
        {
            Check(Array.ConvertAll(expected, item => KeyValuePair.Create(item.Key, item.Values)), Array.ConvertAll(actual, item => KeyValuePair.Create(item.Key, (int[])item.Values.Clone())));
            Check(Array.ConvertAll(expected, item => KeyValuePair.Create(item.Values.ToList(), item.Key)), Array.ConvertAll(actual, item => KeyValuePair.Create(item.Values.ToList(), item.Key)));
        }

        void Check<T>(T[] expectedItems, T[] actualItems, bool ignoreKey = false)
        {
            var result = !ignoreKey ? model : expected.Select(item => Describe((0, item.Values))).Order(StringComparer.Ordinal).SequenceEqual(actual.Select(item => Describe((0, item.Values))).Order(StringComparer.Ordinal), StringComparer.Ordinal);
            var expectedSequence = isLazy ? Lazy(expectedItems) : expectedItems;
            var actualSequence = isLazy ? Lazy(actualItems) : actualItems;
            var description = $"{typeof(T)}: {string.Join(", ", expected.Select(Describe))} and {string.Join(", ", actual.Select(Describe))}";
            FuzzAssert.Equal(result, Passes(() => Assert.EqualUnordered(expectedSequence, actualSequence)), $"EqualUnordered of {description}");
            FuzzAssert.Equal(!result, Passes(() => Assert.NotEqualUnordered(expectedSequence, actualSequence)), $"NotEqualUnordered of {description}");
        }

        static string Describe((int Key, int[] Values) item) => $"{item.Key}=[{string.Join(' ', item.Values)}]";
    }

    private static (int Key, int[] Values) ReadItem(ref ReadOnlySpan<byte> data)
    {
        // Few different values, so that several items are often equal
        var key = FuzzReader.ReadByte(ref data) % 4;
        var values = new int[FuzzReader.ReadByte(ref data) % 5];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = FuzzReader.ReadByte(ref data) % 8;
        }

        return (key, values);
    }

    /// <summary>The pairs and the tuples of the unit tests (AssertEqualUnorderedTests), and enough items for the indexed comparison.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetUnorderedSeeds()
    {
        byte[] few = [1, 2, 1, 2, 2, 2, 3, 4, 1, 2, 1, 3];
        byte[] many = [.. Enumerable.Range(0, 50).SelectMany(i => new byte[] { (byte)i, 3, (byte)(i / 7), (byte)(i % 5), 1 })];
        for (byte flags = 0; flags < 8; flags++)
        {
            yield return ($"unordered-few-{flags}", [flags, 0, 1, .. few]);
            yield return ($"unordered-many-{flags}", [flags, 7, 2, .. many]);
            yield return ($"unordered-empty-{flags}", [flags, 0, 0]);
        }
    }
}
