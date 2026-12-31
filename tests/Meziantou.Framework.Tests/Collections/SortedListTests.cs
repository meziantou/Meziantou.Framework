using System.Globalization;
using Meziantou.Framework.Collections;

namespace Meziantou.Framework.Tests.Collections;

public sealed class SortedListTests
{
    [Fact]
    public void Test()
    {
        var list = new SortedList<int> { 1, 3, 2, 1 };
        Assert.Equal([1, 1, 2, 3], list);
        Assert.Contains(1, list);
        Assert.DoesNotContain(42, list);
        Assert.Equal(1, list.IndexOf(1));
        Assert.Equal(2, list.IndexOf(2));
        Assert.Equal(-1, list.IndexOf(42));
        Assert.Equal(0, list.FirstIndexOf(1));
        Assert.Equal(1, list.LastIndexOf(1));

        list.Remove(2);
        Assert.Equal([1, 1, 3], list);

        list.Remove(1);
        Assert.Equal([1, 3], list);

        list.Remove(1);
        list.Remove(3);
        Assert.Empty(list);
    }

    [Fact]
    public void IndexOf()
    {
        var list = new SortedList<int> { 1, 2, 2, 2, 3 };
        Assert.Equal(0, list.IndexOf(1));
        Assert.Equal(0, list.FirstIndexOf(1));
        Assert.Equal(0, list.LastIndexOf(1));
        Assert.Equal(2, list.IndexOf(2));
        Assert.Equal(1, list.FirstIndexOf(2));
        Assert.Equal(3, list.LastIndexOf(2));
        Assert.Equal(4, list.IndexOf(3));
        Assert.Equal(4, list.FirstIndexOf(3));
        Assert.Equal(4, list.LastIndexOf(3));
        Assert.Equal(-1, list.IndexOf(42));
        Assert.Equal(-1, list.FirstIndexOf(42));
        Assert.Equal(-1, list.LastIndexOf(42));
    }

    [Fact]
    public void Clear()
    {
        var list = new SortedList<int> { 1, 3, 2, 1 };
        Assert.Equal([1, 1, 2, 3], list);

        list.Clear();
        Assert.Empty(list);
    }

    [Fact]
    public void Capacity()
    {
        var list = new SortedList<int> { 1, 3, 2, 1 };
        Assert.Equal([1, 1, 2, 3], list);
        Assert.Equal(4, list.Capacity);
        list.Add(5);
        Assert.Equal(8, list.Capacity);
    }

    [Fact]
    public void AsSpan()
    {
        var list = new SortedList<int> { 1, 3, 2 };
        Assert.HasCount(3, list.UnsafeAsReadOnlySpan());
    }

    [Fact]
    public void EnumeratorBasicIteration()
    {
        var list = new SortedList<int> { 3, 1, 2 };

        var result = new List<int>();
        foreach (var item in list)
        {
            result.Add(item);
        }

        Assert.Equal([1, 2, 3], result);
    }

    [Fact]
    public void EnumeratorOnEmptyList()
    {
        var list = new SortedList<int>();

        var result = new List<int>();
        foreach (var item in list)
        {
            result.Add(item);
        }

        Assert.Empty(result);
    }

    [Fact]
    public void EnumeratorAfterRemove()
    {
        var list = new SortedList<int> { 1, 2, 3, 4 };
        list.Remove(2);

        var result = new List<int>();
        foreach (var item in list)
        {
            result.Add(item);
        }

        Assert.Equal([1, 3, 4], result);
    }

    [Fact]
    public void EnumeratorAfterRemoveAt()
    {
        var list = new SortedList<int> { 1, 2, 3, 4 };
        list.RemoveAt(1);

        var result = new List<int>();
        foreach (var item in list)
        {
            result.Add(item);
        }

        Assert.Equal([1, 3, 4], result);
    }

    [Fact]
    public void EnumeratorWithDuplicates()
    {
        var list = new SortedList<int> { 2, 1, 2, 3, 1 };

        var result = new List<int>();
        foreach (var item in list)
        {
            result.Add(item);
        }

        Assert.Equal([1, 1, 2, 2, 3], result);
    }

    [Fact]
    public void EnumeratorResetRestartsIteration()
    {
        var list = new SortedList<int> { 3, 1, 2 };

        var enumerator = (System.Collections.IEnumerator)list.GetEnumerator();
        enumerator.MoveNext();
        enumerator.MoveNext();

        enumerator.Reset();

        var result = new List<int>();
        while (enumerator.MoveNext())
        {
            result.Add((int)enumerator.Current);
        }

        Assert.Equal([1, 2, 3], result);
    }

    [Fact]
    public void EnumeratorResetMultipleTimes()
    {
        var list = new SortedList<int> { 2, 1 };

        var enumerator = (System.Collections.IEnumerator)list.GetEnumerator();
        enumerator.MoveNext();
        enumerator.Reset();
        enumerator.MoveNext();
        Assert.Equal(1, enumerator.Current);

        enumerator.Reset();
        enumerator.MoveNext();
        Assert.Equal(1, enumerator.Current);
    }

    [Fact]
    public void EnumeratorModificationThrowsException()
    {
        var list = new SortedList<int> { 1, 2, 3 };

        var enumerator = list.GetEnumerator();
        enumerator.MoveNext();

        list.Add(4);

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void EnumeratorResetAfterModificationThrowsException()
    {
        var list = new SortedList<int> { 1, 2 };

        var enumerator = (System.Collections.IEnumerator)list.GetEnumerator();
        enumerator.MoveNext();

        list.Add(3);

        Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
    }

    [Fact]
    public void EnumeratorCurrentBeforeMoveNextThrowsException()
    {
        var list = new SortedList<int> { 1 };

        var enumerator = (System.Collections.IEnumerator)list.GetEnumerator();

        Assert.Throws<InvalidOperationException>(() => _ = enumerator.Current);
    }

    [Fact]
    public void EnumeratorCurrentAfterEndThrowsException()
    {
        var list = new SortedList<int> { 1 };

        var enumerator = (System.Collections.IEnumerator)list.GetEnumerator();
        while (enumerator.MoveNext()) { }

        Assert.Throws<InvalidOperationException>(() => _ = enumerator.Current);
    }

    [Fact]
    public void EnumeratorAfterClear()
    {
        var list = new SortedList<int> { 1, 2, 3 };
        list.Clear();

        var result = new List<int>();
        foreach (var item in list)
        {
            result.Add(item);
        }

        Assert.Empty(result);
    }

    [Fact]
    public void EnumeratorGenericAndNonGeneric()
    {
        var list = new SortedList<int> { 2, 1 };

        var genericResult = new List<int>();
        using var genericEnumerator = ((IEnumerable<int>)list).GetEnumerator();
        while (genericEnumerator.MoveNext())
        {
            genericResult.Add(genericEnumerator.Current);
        }

        var nonGenericResult = new List<int>();
        var nonGenericEnumerator = ((System.Collections.IEnumerable)list).GetEnumerator();
        while (nonGenericEnumerator.MoveNext())
        {
            nonGenericResult.Add((int)nonGenericEnumerator.Current);
        }

        Assert.Equal(genericResult, nonGenericResult);
        Assert.Equal([1, 2], genericResult);
    }

    [Fact]
    public void EnumeratorDisposeIsNoOp()
    {
        var list = new SortedList<int> { 1, 2 };

        var enumerator = list.GetEnumerator();
        enumerator.MoveNext();
        enumerator.Dispose();
        enumerator.Dispose();
    }

    [Fact]
    public void EnumeratorMultipleIterations()
    {
        var list = new SortedList<int> { 3, 1, 2 };

        var firstPass = new List<int>();
        foreach (var item in list)
        {
            firstPass.Add(item);
        }

        var secondPass = new List<int>();
        foreach (var item in list)
        {
            secondPass.Add(item);
        }

        Assert.Equal([1, 2, 3], firstPass);
        Assert.Equal(firstPass, secondPass);
    }

    [Fact]
    public void EnumeratorWithCustomComparer()
    {
        var list = new SortedList<int>(Comparer<int>.Create((a, b) => b.CompareTo(a))) { 1, 3, 2 };

        var result = new List<int>();
        foreach (var item in list)
        {
            result.Add(item);
        }

        Assert.Equal([3, 2, 1], result);
    }

    [Fact]
    public void EnumeratorAfterCapacityChange()
    {
        var list = new SortedList<int>(2) { 1, 2 };
        list.Capacity = 10;

        var result = new List<int>();
        foreach (var item in list)
        {
            result.Add(item);
        }

        Assert.Equal([1, 2], result);
    }

    [Fact]
    public void EnumeratorModificationByRemoveThrowsException()
    {
        var list = new SortedList<int> { 1, 2, 3 };

        var enumerator = list.GetEnumerator();
        enumerator.MoveNext();

        list.Remove(2);

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void EnumeratorModificationByClearThrowsException()
    {
        var list = new SortedList<int> { 1, 2, 3 };

        var enumerator = list.GetEnumerator();
        enumerator.MoveNext();

        list.Clear();

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void EnumeratorSingleElement()
    {
        var list = new SortedList<int> { 42 };

        var result = new List<int>();
        foreach (var item in list)
        {
            result.Add(item);
        }

        Assert.Equal([42], result);
    }

    [Fact]
    public void Indexer_ThrowsBeyondCountEvenWhenTheBackingArrayIsLarger()
    {
        var list = new SortedList<int> { 1, 2 };

        // The test only means something while the backing array is larger than the item count
        Assert.HasCountLessThan(list.Capacity, list);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[list.Count]);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[-1]);
    }

    [Fact]
    public void CopyToSpan_CopiesOnlyTheItems()
    {
        var list = new SortedList<int> { 1, 2 };

        var destination = new int[list.Count];
        list.CopyTo(destination.AsSpan());

        Assert.Equal([1, 2], destination);
    }

    [Fact]
    public void CopyToMemory_CopiesOnlyTheItems()
    {
        var list = new SortedList<int> { 1, 2 };

        var destination = new int[list.Count];
        list.CopyTo(destination.AsMemory());

        Assert.Equal([1, 2], destination);
    }

    [Fact]
    public void CopyToSpanRange_ValidatesAgainstCount()
    {
        var list = new SortedList<int> { 1, 2 };

        var destination = new int[4];
        Assert.Throws<ArgumentOutOfRangeException>(() => list.CopyTo(0, destination.AsSpan(), list.Count + 1));
    }

    [Fact]
    public void CopyToMemoryRange_ValidatesAgainstCount()
    {
        var list = new SortedList<int> { 1, 2 };

        var destination = new int[4];
        Assert.Throws<ArgumentOutOfRangeException>(() => list.CopyTo(0, destination.AsMemory(), list.Count + 1));
    }

    [Fact]
    public void Documentation_Usage()
    {
        #region SortedList_Usage
        var scores = new SortedList<int>();
        scores.Add(42);
        scores.Add(7);
        scores.Add(42);
        scores.Add(19);

        // Items are kept sorted, duplicates included, and can be read by index
        Assert.Equal([7, 19, 42, 42], scores);
        Assert.Equal(7, scores[0]);
        Assert.Equal(2, scores.FirstIndexOf(42));
        Assert.Equal(3, scores.LastIndexOf(42));
        #endregion
    }

    [Fact]
    public void AddRange_Usage()
    {
        #region SortedList_AddRange
        var list = new SortedList<int> { 5, 1 };

        // Sorts the new items once, then merges them with the existing items
        list.AddRange([4, 2, 5, 3]);

        Assert.Equal([1, 2, 3, 4, 5, 5], list);
        #endregion
    }

    [Fact]
    public void AddRange_Empty()
    {
        var list = new SortedList<int> { 1 };
        var enumerator = list.GetEnumerator();

        list.AddRange([]);
        list.AddRange(Enumerable.Empty<int>().Where(_ => true));

        Assert.Equal([1], list);
        Assert.True(enumerator.MoveNext());
    }

    [Fact]
    public void AddRange_Enumerable()
    {
        var list = new SortedList<int>(capacity: 2) { 50 };

        list.AddRange(Enumerable.Range(0, 100).Where(i => i % 3 is 0).Reverse());

        Assert.Equal(Enumerable.Range(0, 100).Where(i => i % 3 is 0).Append(50).Order(), list);
    }

    [Fact]
    public void AddRange_Self()
    {
        var list = new SortedList<int> { 3, 1, 2 };

        list.AddRange(list);

        Assert.Equal([1, 1, 2, 2, 3, 3], list);
    }

    [Fact]
    public void AddRange_CollectionCopyingFewerItemsThanCount()
    {
        // Leave recognizable values in the shared pool: a pooled buffer of the same size would expose them
        var pooled = System.Buffers.ArrayPool<int>.Shared.Rent(3);
        pooled.AsSpan().Fill(42);
        System.Buffers.ArrayPool<int>.Shared.Return(pooled);

        var list = new SortedList<int> { 1 };

        list.AddRange(new CollectionCopyingFewerItemsThanCount(count: 3, writtenItem: 5));

        Assert.Equal([0, 0, 1, 5], list);
        Assert.DoesNotContain(42, list);
    }

    [Fact]
    public void AddRange_CustomComparer()
    {
        var list = new SortedList<string>(StringComparer.OrdinalIgnoreCase) { "b", "D" };

        list.AddRange(["c", "A"]);

        Assert.Equal(["A", "b", "c", "D"], list);
    }

    [Fact]
    public void AddRange_InvalidatesEnumerator()
    {
        var list = new SortedList<int> { 1 };
        var enumerator = list.GetEnumerator();

        list.AddRange([2]);

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic test data")]
    public void AddRange_Random_MatchesSortedItems(int seed)
    {
        var random = new Random(seed);
        var list = new SortedList<string>(StringComparer.Ordinal);
        var expected = new List<string>();
        for (var i = 0; i < 20; i++)
        {
            var items = Enumerable.Range(0, random.Next(50)).Select(_ => random.Next(100).ToString(CultureInfo.InvariantCulture)).ToArray();
            list.AddRange(items);
            expected.AddRange(items);
            expected.Sort(StringComparer.Ordinal);

            Assert.Equal(expected, list);
        }

        list.Clear();
        Assert.Empty(list);
    }

    [Fact]
    public void AddRange_ComparerThrows_KeepsTheList()
    {
        // The new item is compared with 30, 20, then 10
        AssertListIsUnchanged([10, 20, 30], [1], (10, 1));
        AssertListIsUnchanged([10, 20, 30], [1, 25], (10, 1));
        AssertListIsUnchanged(["b", "c", "d"], ["a"], ("b", "a"));
        AssertListIsUnchanged(["b", "c", "d"], ["a", "cc"], ("b", "a"));

        static void AssertListIsUnchanged<T>(T[] existingItems, T[] newItems, (T, T) throwingPair)
        {
            var isThrowing = false;
            var comparer = Comparer<T>.Create((x, y) =>
            {
                if (isThrowing && EqualityComparer<(T, T)>.Default.Equals((x, y), throwingPair))
                    throw new InvalidTimeZoneException();

                return Comparer<T>.Default.Compare(x, y);
            });

            var list = new SortedList<T>(existingItems.Length, comparer);
            list.AddRange(existingItems);
            var enumerator = list.GetEnumerator();

            isThrowing = true;
            Assert.Throws<InvalidTimeZoneException>(() => list.AddRange(newItems));
            Assert.Equal(existingItems, list);
            Assert.Equal(existingItems.Length, list.Capacity);
            Assert.True(enumerator.MoveNext());

            isThrowing = false;
            list.AddRange(newItems);
            Assert.Equal(existingItems.Concat(newItems).Order(), list);
        }
    }

    [Fact]
    public void AddRange_EqualItems_AreAddedAfterTheExistingOnes()
    {
        var list = new SortedList<(int Key, string Name)>(Comparer<(int Key, string Name)>.Create((x, y) => x.Key.CompareTo(y.Key)));
        list.AddRange([(1, "a"), (2, "a"), (3, "a")]);

        list.AddRange([(3, "b"), (0, "b"), (2, "b"), (1, "b")]);

        Assert.Equal([(0, "b"), (1, "a"), (1, "b"), (2, "a"), (2, "b"), (3, "a"), (3, "b")], list);
    }

    [Theory]
    [InlineData(0, 16)]
    [InlineData(1, 16)]
    [InlineData(17, 32)]
    public void AddRange_EnumerationThrows_KeepsTheListAndReturnsTheBuffer(int itemCount, int bufferLength)
    {
        var list = new SortedList<PooledItem>(Comparer<PooledItem>.Create((x, y) => x.Value.CompareTo(y.Value))) { new(5), new(3) };
        var enumerator = list.GetEnumerator();

        // The shared pool gives the last array that the thread returned. No other code uses this type of array, but the garbage
        // collector can trim the pool at any time, hence the attempts.
        var isBufferReturned = false;
        for (var attempt = 0; attempt < 10 && !isBufferReturned; attempt++)
        {
            var pooled = System.Buffers.ArrayPool<PooledItem>.Shared.Rent(bufferLength);
            System.Buffers.ArrayPool<PooledItem>.Shared.Return(pooled);

            Assert.Throws<InvalidTimeZoneException>(() => list.AddRange(GetItems()));

            isBufferReturned = ReferenceEquals(pooled, System.Buffers.ArrayPool<PooledItem>.Shared.Rent(bufferLength));
        }

        Assert.True(isBufferReturned);
        Assert.Equal([new(3), new(5)], list);
        Assert.True(enumerator.MoveNext());

        IEnumerable<PooledItem> GetItems()
        {
            for (var i = 0; i < itemCount; i++)
            {
                yield return new(i);
            }

            throw new InvalidTimeZoneException();
        }
    }

    private readonly record struct PooledItem(int Value);

    private sealed class CollectionCopyingFewerItemsThanCount(int count, int writtenItem) : ICollection<int>
    {
        public int Count => count;

        public bool IsReadOnly => true;

        public void CopyTo(int[] array, int arrayIndex) => array[arrayIndex] = writtenItem;

        public IEnumerator<int> GetEnumerator()
        {
            yield return writtenItem;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public void Add(int item) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public bool Contains(int item) => item == writtenItem;

        public bool Remove(int item) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(17)]
    public void FirstIndexOfAndLastIndexOf_Duplicates(int distinctCount)
    {
        var list = new SortedList<int>();
        var expected = new List<int>();
        for (var i = 0; i < distinctCount; i++)
        {
            // Odd values, each a different number of times
            for (var j = 0; j <= i; j++)
            {
                list.Add((i * 2) + 1);
                expected.Add((i * 2) + 1);
            }
        }

        for (var value = -1; value <= (distinctCount * 2) + 2; value++)
        {
            Assert.Equal(expected.IndexOf(value), list.FirstIndexOf(value));
            Assert.Equal(expected.LastIndexOf(value), list.LastIndexOf(value));
        }
    }
}
