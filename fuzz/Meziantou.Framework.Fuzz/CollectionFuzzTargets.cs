using System.Globalization;
using Meziantou.Framework.Collections;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.FrameworkFuzz;

/// <summary>
/// A list of operations read from the input gives the same content for a collection as for a collection of .NET. An operation is a
/// byte that selects it, then a byte for its value.
/// </summary>
public static class CollectionFuzzTargets
{
    // The values are the characters of the keys: a small alphabet makes long chains, a large one makes many children
    private const string SmallAlphabet = "ab";
    private const string LargeAlphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    [FuzzTarget("framework-sets")]
    [FuzzSeedSource(nameof(GetOperationSeeds))]
    internal static void Sets(ReadOnlySpan<byte> data)
    {
        var tree = new BTree<int>();
        var skipList = new SkipList<int>();
        var expected = new SortedSet<int>();
        while (!data.IsEmpty)
        {
            var operation = FuzzReader.ReadByte(ref data);
            int value = FuzzReader.ReadByte(ref data);
            switch (operation % 8)
            {
                case 0 or 1 or 2 or 3:
                    var added = expected.Add(value);
                    FuzzAssert.Equal(added, tree.Add(value), "BTree.Add");
                    FuzzAssert.Equal(added, skipList.Add(value), "SkipList.Add");
                    break;
                case 4 or 5:
                    var removed = expected.Remove(value);
                    FuzzAssert.Equal(removed, tree.Remove(value), "BTree.Remove");
                    FuzzAssert.Equal(removed, skipList.Remove(value), "SkipList.Remove");
                    break;
                case 6:
                    FuzzAssert.Equal(expected.Contains(value), tree.Contains(value), "BTree.Contains");
                    FuzzAssert.Equal(expected.Contains(value), skipList.Contains(value), "SkipList.Contains");
                    break;
                case 7 when value is 0:
                    expected.Clear();
                    tree.Clear();
                    skipList.Clear();
                    break;
            }
        }

        AssertSequence(expected, tree, tree.Count, nameof(tree));
        AssertSequence(expected, skipList, skipList.Count, nameof(skipList));
    }

    [FuzzTarget("framework-sorted-list")]
    [FuzzSeedSource(nameof(GetOperationSeeds))]
    internal static void SortedList(ReadOnlySpan<byte> data)
    {
        var comparer = new ThrowingComparer();
        var list = new Meziantou.Framework.Collections.SortedList<int>(comparer);
        var expected = new List<int>();
        while (!data.IsEmpty)
        {
            var operation = FuzzReader.ReadByte(ref data);

            // Few values, so the list has duplicates
            var value = FuzzReader.ReadByte(ref data) % 32;
            switch (operation % 8)
            {
                case 0 or 1 or 2:
                    list.Add(value);
                    expected.Add(value);
                    break;
                case 3:
                    int[] values = [value, value / 2, 31 - value];

                    // The other bits of the operation are the number of comparisons before the comparer throws
                    comparer.RemainingComparisons = operation < 8 ? int.MaxValue : (operation / 8) - 1;
                    if (TryAddRange(list, values))
                    {
                        expected.AddRange(values);
                    }

                    comparer.RemainingComparisons = int.MaxValue;
                    break;
                case 4:
                    FuzzAssert.Equal(expected.Remove(value), list.Remove(value), "Remove");
                    break;
                case 5 when value < expected.Count:
                    list.RemoveAt(value);
                    expected.RemoveAt(value);
                    break;
                case 6:
                    FuzzAssert.Equal(expected.IndexOf(value), list.FirstIndexOf(value), "FirstIndexOf");
                    FuzzAssert.Equal(expected.LastIndexOf(value), list.LastIndexOf(value), "LastIndexOf");
                    var index = list.IndexOf(value);
                    FuzzAssert.True(index < 0 ? !expected.Contains(value) : expected[index] == value, $"IndexOf({value}) returns {index}");
                    break;
                case 7 when value is 0:
                    list.Clear();
                    expected.Clear();
                    break;
                case 7:
                    FuzzAssert.False(TryAddRange(list, GetThrowingSequence(value)), "AddRange ignores the exception of the sequence");
                    break;
            }

            expected.Sort();
        }

        AssertSequence(expected, list, list.Count, nameof(list));

        // Returns false when the comparer or the sequence throws: the list must not change
        static bool TryAddRange(Meziantou.Framework.Collections.SortedList<int> list, IEnumerable<int> values)
        {
            var items = list.ToArray();
            using var enumerator = list.GetEnumerator();
            try
            {
                list.AddRange(values);
                return true;
            }
            catch (Exception ex) when (ex is InvalidTimeZoneException or InvalidOperationException { InnerException: InvalidTimeZoneException })
            {
                // Array.Sort wraps the exceptions of the comparer
                AssertSequence(items, list, list.Count, "The list after a failed AddRange");
                FuzzAssert.Equal(items.Length > 0, enumerator.MoveNext(), "MoveNext after a failed AddRange");
                return false;
            }
        }

        static IEnumerable<int> GetThrowingSequence(int count)
        {
            for (var i = 0; i < count; i++)
            {
                yield return i;
            }

            throw new InvalidTimeZoneException();
        }
    }

    private sealed class ThrowingComparer : IComparer<int>
    {
        public int RemainingComparisons { get; set; } = int.MaxValue;

        public int Compare(int x, int y)
        {
            if (RemainingComparisons is 0)
                throw new InvalidTimeZoneException();

            RemainingComparisons--;
            return x.CompareTo(y);
        }
    }

    /// <summary>The first byte of the input is the capacity.</summary>
    [FuzzTarget("framework-circular-collections")]
    [FuzzSeedSource(nameof(GetOperationSeeds))]
    internal static void CircularCollections(ReadOnlySpan<byte> data)
    {
        var capacity = (FuzzReader.ReadByte(ref data) % 20) + 1;
        var buffer = new CircularBuffer<int>(capacity) { AllowOverwrite = true };
        var limitList = new LimitList<int>(capacity);
        var expectedLimited = new List<int>();
        var queue = new DoubleEndedQueue<int>(capacity);
        var expected = new List<int>();
        while (!data.IsEmpty)
        {
            var operation = FuzzReader.ReadByte(ref data);
            var value = FuzzReader.ReadByte(ref data) % 32;
            switch (operation % 9)
            {
                case 0 or 1:
                    buffer.AddFirst(value);
                    limitList.AddFirst(value);
                    if (expectedLimited.Count == capacity)
                    {
                        expectedLimited.RemoveAt(capacity - 1);
                    }

                    expectedLimited.Insert(0, value);
                    queue.AddFirst(value);
                    expected.Insert(0, value);
                    break;
                case 2 or 3 or 4:
                    buffer.AddLast(value);
                    limitList.AddLast(value);
                    if (expectedLimited.Count == capacity)
                    {
                        expectedLimited.RemoveAt(0);
                    }

                    expectedLimited.Add(value);
                    queue.AddLast(value);
                    expected.Add(value);
                    break;
                case 5 when expected.Count > 0:
                    FuzzAssert.Equal(expected[0], queue.RemoveFirst(), "DoubleEndedQueue.RemoveFirst");
                    expected.RemoveAt(0);
                    if (expectedLimited.Count > 0)
                    {
                        FuzzAssert.Equal(expectedLimited[0], buffer.RemoveFirst(), "CircularBuffer.RemoveFirst");
                        limitList.RemoveFirst();
                        expectedLimited.RemoveAt(0);
                    }

                    break;
                case 6 when expected.Count > 0:
                    FuzzAssert.Equal(expected[^1], queue.RemoveLast(), "DoubleEndedQueue.RemoveLast");
                    expected.RemoveAt(expected.Count - 1);
                    if (expectedLimited.Count > 0)
                    {
                        FuzzAssert.Equal(expectedLimited[^1], buffer.RemoveLast(), "CircularBuffer.RemoveLast");
                        limitList.RemoveLast();
                        expectedLimited.RemoveAt(expectedLimited.Count - 1);
                    }

                    break;
                case 7:
                    FuzzAssert.Equal(expected.IndexOf(value), queue.IndexOf(value), "DoubleEndedQueue.IndexOf");
                    FuzzAssert.Equal(expectedLimited.IndexOf(value), buffer.IndexOf(value), "CircularBuffer.IndexOf");
                    FuzzAssert.Equal(expectedLimited.IndexOf(value), limitList.IndexOf(value), "LimitList.IndexOf");
                    break;
                case 8 when value is 0:
                    buffer.Clear();
                    limitList.Clear();
                    expectedLimited.Clear();
                    queue.Clear();
                    expected.Clear();
                    break;
            }
        }

        AssertSequence(expectedLimited, buffer, buffer.Count, nameof(buffer));
        AssertSequence(expectedLimited, limitList, limitList.Count, nameof(limitList));
        AssertSequence(expected, queue, queue.Count, nameof(queue));

        var copy = new int[expected.Count + 2];
        queue.CopyTo(copy, 1);
        AssertSequence([0, .. expected, 0], copy, copy.Length, "queue.CopyTo");
        copy = new int[expectedLimited.Count + 2];
        buffer.CopyTo(copy, 1);
        AssertSequence([0, .. expectedLimited, 0], copy, copy.Length, "buffer.CopyTo");
    }

    /// <summary>LimitList also has operations in the middle of the list, which move the items of the circular buffer.</summary>
    [FuzzTarget("framework-limit-list")]
    [FuzzSeedSource(nameof(GetOperationSeeds))]
    internal static void LimitList(ReadOnlySpan<byte> data)
    {
        var capacity = (FuzzReader.ReadByte(ref data) % 20) + 1;
        var list = new LimitList<int>(capacity);
        var expected = new List<int>();
        while (!data.IsEmpty)
        {
            var operation = FuzzReader.ReadByte(ref data);
            int value = FuzzReader.ReadByte(ref data);
            var index = value % (expected.Count + 1);
            switch (operation % 4)
            {
                case 0 or 1:
                    list.Insert(index, value);
                    if (expected.Count == capacity)
                    {
                        // Inserting at the end removes the first item
                        if (index == capacity)
                        {
                            expected.RemoveAt(0);
                            index--;
                        }
                        else
                        {
                            expected.RemoveAt(capacity - 1);
                        }
                    }

                    expected.Insert(index, value);
                    break;
                case 2 when index < expected.Count:
                    list.RemoveAt(index);
                    expected.RemoveAt(index);
                    break;
                case 3 when index < expected.Count:
                    FuzzAssert.Equal(expected[index], list[index], "The items are not the same");
                    list[index] = value;
                    expected[index] = value;
                    break;
            }
        }

        AssertSequence(expected, list, list.Count, nameof(list));
    }

    /// <summary>The first byte of the input is the alphabet of the keys. A value is the length of a key, whose characters come next.</summary>
    [FuzzTarget("framework-tries")]
    [FuzzSeedSource(nameof(GetTrieSeeds))]
    internal static void Tries(ReadOnlySpan<byte> data)
    {
        var alphabet = (FuzzReader.ReadByte(ref data) & 1) is 0 ? SmallAlphabet : LargeAlphabet;
        var trie = new Trie<int>();
        var expected = new Dictionary<string, int>(StringComparer.Ordinal);
        var tree = new PruningRadixTree();
        var expectedFrequencies = new Dictionary<string, long>(StringComparer.Ordinal);
        var count = 0;
        while (!data.IsEmpty)
        {
            var operation = FuzzReader.ReadByte(ref data);
            var key = ReadKey(ref data, alphabet);
            count++;
            switch (operation % 8)
            {
                case 0 or 1 or 2 or 3:
                    if (expected.TryAdd(key, count))
                    {
                        trie.Add(key, count);
                    }

                    // Few frequencies, and a very large one
                    var frequency = operation > 250 ? long.MaxValue - 2 : (operation >> 5) + 1;
                    var sum = Int128.Min(long.MaxValue, (Int128)expectedFrequencies.GetValueOrDefault(key) + frequency);
                    expectedFrequencies[key] = (long)sum;
                    if ((operation & 4) is 0)
                    {
                        tree.Add(key, frequency);
                    }
                    else
                    {
                        tree.AddRange([new(key, frequency)]);
                    }

                    break;
                case 4 or 5:
                    FuzzAssert.Equal(expected.Remove(key), trie.Remove(key), "Trie.Remove");
                    FuzzAssert.Equal(expectedFrequencies.Remove(key), tree.Remove(key), "PruningRadixTree.Remove");
                    break;
                case 6:
                    var found = expected.TryGetValue(key, out var expectedValue);
                    FuzzAssert.True(found == trie.TryGetValue(key, out var value) && value == expectedValue, $"Trie.TryGetValue({key}) returns {value}, expected {expectedValue}");
                    found = expectedFrequencies.TryGetValue(key, out var expectedFrequency);
                    FuzzAssert.True(found == tree.TryGetValue(key, out var actualFrequency) && actualFrequency == expectedFrequency, $"PruningRadixTree.TryGetValue({key}) returns {actualFrequency}, expected {expectedFrequency}");
                    break;
                case 7:
                    AssertPrefix(key, (operation >> 3) + 1);
                    break;
            }
        }

        FuzzAssert.Equal(expected.Count, trie.Count, "Trie.Count");
        FuzzAssert.Equal(expectedFrequencies.Count, tree.Count, "PruningRadixTree.Count");
        AssertPrefix("", expectedFrequencies.Count + 1);

        void AssertPrefix(string prefix, int topK)
        {
            var actual = trie.StartsWith(prefix).ToList();
            for (var i = 1; i < actual.Count; i++)
            {
                FuzzAssert.False(actual[i - 1].Key.StartsWith(actual[i].Key, StringComparison.Ordinal), $"The key {actual[i].Key} is after {actual[i - 1].Key}, which extends it");
            }

            AssertSequence(
                expected.Where(item => item.Key.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(item => item.Key, StringComparer.Ordinal),
                actual.OrderBy(item => item.Key, StringComparer.Ordinal),
                actual.Count,
                "Trie.StartsWith");

            var expectedTerms = expectedFrequencies
                .Where(item => item.Key.StartsWith(prefix, StringComparison.Ordinal))
                .OrderByDescending(item => item.Value)
                .ThenBy(item => item.Key, StringComparer.Ordinal)
                .Take(topK)
                .ToList();
            foreach (var pruning in new[] { true, false })
            {
                var terms = tree.GetTopTermsByPrefix(prefix, topK, out _, pruning);
                AssertSequence(expectedTerms, terms, terms.Count, "PruningRadixTree.GetTopTermsByPrefix");
            }
        }
    }

    private static string ReadKey(ref ReadOnlySpan<byte> data, string alphabet)
    {
        var key = new char[FuzzReader.ReadByte(ref data) % 8];
        foreach (ref var c in key.AsSpan())
        {
            c = alphabet[FuzzReader.ReadByte(ref data) % alphabet.Length];
        }

        return new string(key);
    }

    private static void AssertSequence<T>(IEnumerable<T> expected, IEnumerable<T> actual, int actualCount, string name)
    {
        var expectedItems = expected.ToList();
        var actualItems = actual.ToList();
        FuzzAssert.Equal(expectedItems.Count, actualCount, name + ": the count is not the expected one");
        FuzzAssert.True(expectedItems.SequenceEqual(actualItems), $"{name}: [{string.Join(", ", actualItems)}], expected [{string.Join(", ", expectedItems)}]");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOperationSeeds()
    {
        yield return ("empty", []);
        yield return ("add-and-remove", [3, 0, 1, 0, 2, 2, 3, 2, 4, 5, 0, 6, 0, 4, 2, 7, 3, 6, 1]);
        yield return ("clear", [3, 0, 1, 0, 2, 7, 0, 8, 0, 2, 3]);

        // SortedList.AddRange: a comparer that throws after each number of comparisons, then sequences that throw
        yield return ("failed-add-range", [0, 10, 0, 20, 0, 30, .. Enumerable.Range(1, 31).SelectMany(i => new byte[] { (byte)((i * 8) + 3), 1 }), 7, 1, 7, 16, 7, 17]);

        // Enough operations to split and merge the nodes
        foreach (var step in new[] { 1, 7, 85 })
        {
            var data = new List<byte> { (byte)(step + 4) };
            for (var i = 0; i < 300; i++)
            {
                data.Add((byte)(i < 200 ? i % 4 : i % 9));
                data.Add((byte)(i * step));
            }

            yield return (string.Create(CultureInfo.InvariantCulture, $"many-{step}"), [.. data]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTrieSeeds()
    {
        yield return ("empty", []);
        yield return ("prefixes", [0, 0, 0, 0, 1, 0, 33, 2, 0, 1, 1, 3, 0, 1, 0, 65, 3, 0, 1, 0, 7, 1, 0, 4, 2, 0, 1, 6, 1, 0, 15, 0]);
        yield return ("overflow", [0, 251, 1, 0, 251, 1, 0, 6, 1, 0, 7, 0]);

        // A node with many children, added then removed
        var data = new List<byte> { 1 };
        foreach (var operation in new byte[] { 0, 4 })
        {
            for (byte i = 0; i < 40; i++)
            {
                data.AddRange([operation, 2, 5, i]);
            }

            data.AddRange([7, 1, 5]);
        }

        yield return ("many-children", [.. data]);
    }
}
