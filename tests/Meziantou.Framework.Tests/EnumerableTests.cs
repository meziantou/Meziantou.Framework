using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Tests;

public class EnumerableTests
{
    [Fact]
    public void ReplaceTests_01()
    {
        // Arrange
        var list = new List<int>() { 1, 2, 3 };

        // Act
        list.Replace(2, 5);
        Assert.Equal(new List<int> { 1, 5, 3 }, list);
    }

    [Fact]
    public void ReplaceTests_02()
    {
        // Arrange
        var list = new List<int>() { 1, 2, 3 };

        // Act
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Replace(10, 5));
    }

    [Fact]
    public void AddOrReplaceTests_01()
    {
        // Arrange
        var list = new List<int>() { 1, 2, 3 };

        // Act
        list.AddOrReplace(10, 5);
        Assert.Equal([1, 2, 3, 5], list);
    }

    [Fact]
    public void AddOrReplaceTests_02()
    {
        // Arrange
        var list = new List<string>();

        // Act
        list.AddOrReplace(null, "");
        Assert.Equal([""], list);
    }

    [Fact]
    public void AddOrReplaceTests_03()
    {
        // Arrange
        var list = new List<int> { 1, 2, 3 };

        // Act
        list.AddOrReplace(2, 5);
        Assert.Equal([1, 5, 3], list);
    }

    [Fact]
    public async Task ForEachAsync()
    {
        var bag = new ConcurrentBag<int>();
        await Enumerable.Range(1, 100).ForEachAsync(async i =>
        {
            await Task.Yield();
            bag.Add(i);
        });

        Assert.HasCount(100, bag);
    }

    [Fact]
    public async Task ParallelForEachAsync()
    {
        var bag = new ConcurrentBag<int>();
        await Enumerable.Range(1, 100).ParallelForEachAsync(async i =>
        {
            await Task.Yield();
            bag.Add(i);
        });

        Assert.HasCount(100, bag);
    }

    [Fact]
    public void TimeSpan_Sum()
    {
        // Arrange
        var list = new List<TimeSpan>() { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(20) };

        // Act
        var sum = list.Sum();
        Assert.Equal(TimeSpan.FromSeconds(23), sum);
    }

    [Fact]
    public void TimeSpan_Average()
    {
        // Arrange
        var list = new List<TimeSpan>() { TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20) };

        // Act
        var sum = list.Average();
        Assert.Equal(TimeSpan.FromSeconds(9), sum);
    }

    [Fact]
    public void EmptyIfNull_Null()
    {
        IEnumerable<string>? items = null;
        Assert.Equal([], items.EmptyIfNull());
    }

    [Fact]
    public void EmptyIfNull_NotNull()
    {
        var items = new string[] { "" };
        Assert.Same(items, items.EmptyIfNull());
    }

#nullable enable
    [Fact]
    [SuppressMessage("Style", "IDE0007:Use implicit type", Justification = "Need to validate the type is non-nullable")]
    public void WhereNotNull()
    {
        // Arrange
        var list = new List<string?>() { "", null, "a" };

        // Act
        // Do not use var, so we can validate the nullable annotations
        List<string> actual = list.WhereNotNull().ToList();
        Assert.Equal(["", "a"], actual);
    }

    [Fact]
    [SuppressMessage("Style", "IDE0007:Use implicit type", Justification = "Need to validate the type is non-nullable")]
    public void WhereNotNull_Struct()
    {
        // Arrange
        var list = new List<int?>() { 0, null, 2 };

        // Act
        // Do not use var, so we can validate the nullable annotations
        List<int> actual = list.WhereNotNull().ToList();
        Assert.Equal([0, 2], actual);
    }
#nullable disable

    [Fact]
    public void ForeachEnumerator()
    {
        var items = new List<int>();
        foreach (var item in CustomEnumerator())
        {
            items.Add(item);
        }

        Assert.Equal([1, 2], items);

        static IEnumerator<int> CustomEnumerator()
        {
            yield return 1;
            yield return 2;
        }
    }

    [Fact]
    public async Task ForeachAsyncEnumerator()
    {
        var items = new List<int>();
        await foreach (var item in CustomEnumerator())
        {
            items.Add(item);
        }

        Assert.Equal([1, 2], items);

        static async IAsyncEnumerator<int> CustomEnumerator()
        {
            await Task.Yield();
            yield return 1;
            yield return 2;
        }
    }

    [Fact]
    public void IsDistinct_MultipleNulls()
    {
        var array = new[] { "a", null, null };
        Assert.False(array.IsDistinct(StringComparer.Ordinal));
    }

    [Fact]
    public void IsDistinct_MultipleIdenticalValues()
    {
        var array = new[] { "a", "b", "a" };
        Assert.False(array.IsDistinct(StringComparer.Ordinal));
    }

    [Fact]
    public void IsDistinct()
    {
        var array = new[] { "a", "b", "c" };
        Assert.True(array.IsDistinct(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ToListAsync()
    {
        var data = await GetDataAsync().ToListAsync();
        Assert.Equal(["a", "b", "c"], data);

        static async Task<IEnumerable<string>> GetDataAsync()
        {
            await Task.Yield();
            return ["a", "b", "c"];
        }
    }

    [Fact]
    public void AsEnumerableOnceTest()
    {
        var data = new[] { "a" }.AsEnumerableOnce();
        _ = data.ToList();
        Assert.Throws<InvalidOperationException>(() => data.ToList());
    }

    [Fact]
    public void ParallelSort_Span_SortsValues()
    {
        var values = Enumerable.Range(0, 20_000).Reverse().ToArray();
        values.AsSpan().ParallelSort();

        Assert.Equal(Enumerable.Range(0, 20_000).ToArray(), values);
    }

    [Fact]
    public void ParallelSort_Span_WithComparer()
    {
        int[] values = [1, 5, 2, 3, 4];
        values.AsSpan().ParallelSort(Comparer<int>.Create((left, right) => right.CompareTo(left)));

        Assert.Equal([5, 4, 3, 2, 1], values);
    }

    [Fact]
    public void ParallelSort_Span_WithDegreeOfParallelismAndComparer()
    {
        var values = Enumerable.Range(0, 20_000).Reverse().ToArray();
        values.AsSpan().ParallelSort(2, Comparer<int>.Default);

        Assert.Equal(Enumerable.Range(0, 20_000).ToArray(), values);
    }

    [Fact]
    public void ParallelSort_Array_DelegatesToSpan()
    {
        var values = Enumerable.Range(0, 20_000).Reverse().ToArray();
        values.ParallelSort(2);

        Assert.Equal(Enumerable.Range(0, 20_000).ToArray(), values);
    }

    [Fact]
    public void ParallelSort_List_DelegatesToSpan()
    {
        var values = Enumerable.Range(0, 20_000).Reverse().ToList();
        values.ParallelSort(2);

        Assert.Equal(Enumerable.Range(0, 20_000).ToArray(), values.ToArray());
    }

    [Fact]
    public void ParallelSort_List_WithComparer()
    {
        var values = new List<int> { 1, 5, 2, 3, 4 };
        values.ParallelSort(Comparer<int>.Create((left, right) => right.CompareTo(left)));

        Assert.Equal([5, 4, 3, 2, 1], values);
    }

    [Fact]
    public void ParallelSort_InvalidDegree_Throws()
    {
        int[] values = [2, 1];
        Assert.Throws<ArgumentOutOfRangeException>(() => values.AsSpan().ParallelSort(0));
    }

    [Fact]
    public void ParallelSort_NullArray_Throws()
    {
        int[] values = null;
        Assert.Throws<ArgumentNullException>(() => values!.ParallelSort());
    }

    [Fact]
    public void ParallelSort_NullList_Throws()
    {
        List<int> values = null!;
        Assert.Throws<ArgumentNullException>(() => values.ParallelSort());
    }

    [Fact]
    public void ParallelStableSort_PreservesOrderForEqualValues()
    {
        var values = new[]
        {
            new StableSortableValue(2, 0),
            new StableSortableValue(1, 1),
            new StableSortableValue(2, 2),
            new StableSortableValue(1, 3),
        };

        values.AsSpan().ParallelStableSort(2, StableSortableValueComparer.Instance);

        Assert.Equal(
            [
                new StableSortableValue(1, 1),
                new StableSortableValue(1, 3),
                new StableSortableValue(2, 0),
                new StableSortableValue(2, 2),
            ],
            values);
    }

    [Fact]
    public void ParallelStableSort_Array_DelegatesToSpan()
    {
        var values = new[]
        {
            new StableSortableValue(2, 0),
            new StableSortableValue(1, 1),
            new StableSortableValue(2, 2),
            new StableSortableValue(1, 3),
        };

        values.ParallelStableSort(2, StableSortableValueComparer.Instance);

        Assert.Equal(
            [
                new StableSortableValue(1, 1),
                new StableSortableValue(1, 3),
                new StableSortableValue(2, 0),
                new StableSortableValue(2, 2),
            ],
            values);
    }

    [Fact]
    public void ParallelStableSort_List_DelegatesToSpan()
    {
        var values = new List<StableSortableValue>
        {
            new StableSortableValue(2, 0),
            new StableSortableValue(1, 1),
            new StableSortableValue(2, 2),
            new StableSortableValue(1, 3),
        };

        values.ParallelStableSort(2, StableSortableValueComparer.Instance);

        Assert.Equal(
            [
                new StableSortableValue(1, 1),
                new StableSortableValue(1, 3),
                new StableSortableValue(2, 0),
                new StableSortableValue(2, 2),
            ],
            values);
    }

    [Fact]
    public void ParallelStableSort_WithCustomComparer_IsStable()
    {
        var values = Enumerable.Range(0, 10_000).Reverse().ToArray();
        var expected = values.Where(value => (value & 1) is 0).Concat(values.Where(value => (value & 1) is 1)).ToArray();

        values.AsSpan().ParallelStableSort(2, IntParityComparer.Instance);

        Assert.Equal(expected, values);
    }

    [Fact]
    public void ParallelStableSort_ImplicitStableType_DefaultComparer_Sorts()
    {
        var values = Enumerable.Range(0, 20_000).Reverse().ToArray();
        values.AsSpan().ParallelStableSort(2);

        Assert.Equal(Enumerable.Range(0, 20_000).ToArray(), values);
    }

    [Fact]
    public void ParallelStableSort_Enum_DefaultComparer_Sorts()
    {
        BranchCoverageEnum[] values = [BranchCoverageEnum.C, BranchCoverageEnum.A, BranchCoverageEnum.B];
        values.AsSpan().ParallelStableSort(2);

        Assert.Equal([BranchCoverageEnum.B, BranchCoverageEnum.A, BranchCoverageEnum.C], values);
    }

    [Fact]
    public void ParallelStableSort_ReferenceType_DefaultComparer_IsStable()
    {
        var values = new[]
        {
            new ComparableReferenceValue(2, 0),
            new ComparableReferenceValue(1, 1),
            new ComparableReferenceValue(2, 2),
            new ComparableReferenceValue(1, 3),
        };

        values.AsSpan().ParallelStableSort(2);

        Assert.Equal([1, 3, 0, 2], values.Select(value => value.Order).ToArray());
    }

    [Fact]
    public void ParallelStableSort_InvalidDegree_Throws()
    {
        int[] values = [2, 1];
        Assert.Throws<ArgumentOutOfRangeException>(() => values.AsSpan().ParallelStableSort(0));
    }

    [Fact]
    public void ParallelStableSort_NullArray_Throws()
    {
        int[] values = null;
        Assert.Throws<ArgumentNullException>(() => values!.ParallelStableSort());
    }

    [Fact]
    public void ParallelStableSort_NullList_Throws()
    {
        List<int> values = null!;
        Assert.Throws<ArgumentNullException>(() => values.ParallelStableSort());
    }

    [Fact]
    public async Task ToAsyncEnumerable_BindsToSystemLinq()
    {
        // Not ambiguous with System.Linq.AsyncEnumerable.ToAsyncEnumerable while Meziantou.Framework is in scope
        var actual = new[] { 1, 2 }.ToAsyncEnumerable();

        await Assert.Equal([1, 2], actual);
    }

    [Fact]
    public async Task ToAsyncEnumerable_HonorsCancellation()
    {
        using var cts = new CancellationTokenSource();
#pragma warning disable CS0618 // Type or member is obsolete
        var enumerable = EnumerableExtensions.ToAsyncEnumerable(new[] { 1, 2, 3 });
#pragma warning restore CS0618

        await using var enumerator = enumerable.GetAsyncEnumerator(cts.Token);
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal(1, enumerator.Current);

        await cts.CancelAsync();
        await Assert.ThrowsAny<OperationCanceledException>(async () => { await enumerator.MoveNextAsync(); });
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct StableSortableValue(int Key, int Order);

    private sealed class StableSortableValueComparer : IComparer<StableSortableValue>
    {
        public static StableSortableValueComparer Instance { get; } = new();

        public int Compare(StableSortableValue x, StableSortableValue y)
        {
            return x.Key.CompareTo(y.Key);
        }
    }

    private sealed class IntParityComparer : IComparer<int>
    {
        public static IntParityComparer Instance { get; } = new();

        public int Compare(int x, int y)
        {
            return (x & 1).CompareTo(y & 1);
        }
    }

    private sealed class ComparableReferenceValue(int key, int order) : IComparable<ComparableReferenceValue>, IEquatable<ComparableReferenceValue>
    {
        public int Key { get; } = key;
        public int Order { get; } = order;

        public int CompareTo(ComparableReferenceValue other)
        {
            if (other is null)
                return 1;

            return Key.CompareTo(other.Key);
        }

        public bool Equals(ComparableReferenceValue other)
        {
            if (other is null)
                return false;

            return Key == other.Key && Order == other.Order;
        }

        public override bool Equals(object obj)
        {
            return obj is ComparableReferenceValue other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Key, Order);
        }

        public static bool operator <(ComparableReferenceValue left, ComparableReferenceValue right)
        {
            return Comparer<ComparableReferenceValue>.Default.Compare(left, right) < 0;
        }

        public static bool operator <=(ComparableReferenceValue left, ComparableReferenceValue right)
        {
            return Comparer<ComparableReferenceValue>.Default.Compare(left, right) <= 0;
        }

        public static bool operator >(ComparableReferenceValue left, ComparableReferenceValue right)
        {
            return Comparer<ComparableReferenceValue>.Default.Compare(left, right) > 0;
        }

        public static bool operator >=(ComparableReferenceValue left, ComparableReferenceValue right)
        {
            return Comparer<ComparableReferenceValue>.Default.Compare(left, right) >= 0;
        }

        public static bool operator ==(ComparableReferenceValue left, ComparableReferenceValue right)
        {
            return object.Equals(left, right);
        }

        public static bool operator !=(ComparableReferenceValue left, ComparableReferenceValue right)
        {
            return !object.Equals(left, right);
        }
    }

    private enum BranchCoverageEnum : short
    {
        B = 1,
        A = 2,
        C = 3,
    }

    [Fact]
    public void TimeSpanAverage_EmptySequenceThrowsInvalidOperationException()
    {
        Assert.Throws<InvalidOperationException>(() => Array.Empty<TimeSpan>().Average());
    }

    [Fact]
    public void TimeSpanAverage_OverflowingSumThrows()
    {
        var values = new[] { TimeSpan.MaxValue, TimeSpan.MaxValue };

        Assert.Throws<OverflowException>(() => values.Average());
    }

    [Fact]
    public void TimeSpanAverage_ComputesTheAverage()
    {
        var values = new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3) };

        Assert.Equal(TimeSpan.FromSeconds(2), values.Average());
    }

#nullable enable
    [Fact]
    public void Documentation_Filtering()
    {
        #region EnumerableExtensions_Filtering
        string?[] values = ["a", null, "", " ", "b"];

        // Remove null values, and get a sequence of non-nullable items
        IEnumerable<string> notNull = values.WhereNotNull();
        Assert.Equal(["a", "", " ", "b"], notNull);
        Assert.Equal(["a", " ", "b"], values.WhereNotNullOrEmpty());
        Assert.Equal(["a", "b"], values.WhereNotNullOrWhiteSpace());

        // Treat a null sequence as an empty one
        IEnumerable<int>? missing = null;
        Assert.Empty(missing.EmptyIfNull());
        #endregion
    }
#nullable disable

    [Fact]
    public void Documentation_Checks()
    {
        #region EnumerableExtensions_Checks
        Assert.True(new[] { 1, 2, 3 }.IsDistinct());
        Assert.False(new[] { "a", "A" }.IsDistinct(StringComparer.OrdinalIgnoreCase));
        Assert.False(new[] { (Id: 1, Name: "a"), (Id: 1, Name: "b") }.IsDistinctBy(item => item.Id));

        Assert.Equal(1, new[] { "a", "b" }.IndexOf("b", StringComparer.Ordinal));
        Assert.True(new[] { "Alpha", "Beta" }.ContainsIgnoreCase("beta"));

        Assert.Equal(TimeSpan.FromMinutes(3), new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2) }.Sum());
        #endregion
    }

    [Fact]
    public void Documentation_Collections()
    {
        #region EnumerableExtensions_Collections
        ICollection<int> numbers = new List<int> { 1, 2, 3, 4 };
        numbers.AddRange(5, 6);
        numbers.RemoveAll(number => number % 2 == 0);
        Assert.Equal([1, 3, 5], numbers);

        IList<string> names = ["a", "b"];
        names.Replace("a", "A"); // Throws when the item is not in the list
        names.AddOrReplace("c", "C"); // Adds the item when it is not in the list
        Assert.Equal(["A", "b", "C"], names);
        #endregion
    }

    [Fact]
    public async Task Documentation_ForEachAsync()
    {
        #region EnumerableExtensions_ForEachAsync
        var processed = new ConcurrentBag<int>();

        // One item at a time, in order
        await new[] { 1, 2, 3 }.ForEachAsync(async item =>
        {
            await Task.Yield();
            processed.Add(item);
        });

        // Up to 2 items at the same time
        await new[] { 4, 5, 6 }.ParallelForEachAsync(degreeOfParallelism: 2, async item =>
        {
            await Task.Yield();
            processed.Add(item);
        });

        Assert.Equal([1, 2, 3, 4, 5, 6], processed.Order());
        #endregion
    }

    [Fact]
    public void Documentation_AsEnumerableOnce()
    {
        #region EnumerableExtensions_AsEnumerableOnce
        var once = new[] { 1, 2 }.AsEnumerableOnce();
        Assert.Equal(3, once.Sum());

        // A second enumeration throws, which reveals code that enumerates a sequence twice
        Assert.Throws<InvalidOperationException>(() => once.Sum());
        #endregion
    }

    [Fact]
    public void RemoveAll_ItemsThatAreEqual_RemovesTheMatchingItems()
    {
        foreach (var createList in new Func<IEnumerable<EqualById>, IList<EqualById>>[]
        {
            items => new List<EqualById>(items),
            items => new Collection<EqualById>(items.ToList()),
            items => new ObservableCollection<EqualById>(items),
            items => new CustomList<EqualById>(items),
        })
        {
            EqualById[] items = [new(1, "keep"), new(1, "remove"), new(2, "remove"), new(1, "keep"), new(3, "keep"), new(3, "remove")];
            var calls = new List<EqualById>();
            var list = createList(items);

            list.RemoveAll(item =>
            {
                calls.Add(item);
                return item.Name is "remove";
            });

            Assert.HasCount(3, list);
            Assert.Same(items[0], list[0]);
            Assert.Same(items[3], list[1]);
            Assert.Same(items[4], list[2]);

            // Each item is tested once, in order
            Assert.HasCount(items.Length, calls);
            Assert.All(calls, (item, index) => Assert.Same(items[index], item));
        }
    }

    [Fact]
    public void RemoveAll_CollectionWithEqualItemsThatIsNotAList_RemovesTheMatchingItems()
    {
        foreach (var createCollection in new Func<IEnumerable<EqualById>, ICollection<EqualById>>[]
        {
            items => new LinkedList<EqualById>(items),
            CreateSortedList,
        })
        {
            // Sorted by id: the sorted list keeps this order
            EqualById[] items = [new(1, "keep"), new(1, "remove"), new(1, "keep"), new(2, "remove"), new(3, "keep"), new(3, "remove"), new(3, "remove")];
            var calls = new List<EqualById>();
            var collection = createCollection(items);

            collection.RemoveAll(item =>
            {
                calls.Add(item);
                return item.Name is "remove";
            });

            Assert.HasCount(3, collection);
            Assert.All(collection, (item, index) => Assert.Same(items[index * 2], item));

            // Each item is tested once, in order
            Assert.HasCount(items.Length, calls);
            Assert.All(calls, (item, index) => Assert.Same(items[index], item));

            collection.RemoveAll(_ => false);
            Assert.HasCount(3, collection);

            collection.RemoveAll(_ => true);
            Assert.Empty(collection);
        }

        static ICollection<EqualById> CreateSortedList(IEnumerable<EqualById> items)
        {
            var list = new Meziantou.Framework.Collections.SortedList<EqualById>(Comparer<EqualById>.Create((x, y) => x.GetHashCode().CompareTo(y.GetHashCode())));
            foreach (var item in items)
            {
                list.AddRange([item]);
            }

            return list;
        }
    }

    [Fact]
    public void RemoveAll_PredicateThrows_KeepsTheCollection()
    {
        foreach (var collection in new ICollection<int>[] { new LinkedList<int>([1, 2, 3]), new Meziantou.Framework.Collections.SortedList<int> { 1, 2, 3 } })
        {
            Assert.Throws<InvalidTimeZoneException>(() => collection.RemoveAll(item => item is 3 ? throw new InvalidTimeZoneException() : true));
            Assert.Equal([1, 2, 3], collection);
        }
    }

    [Fact]
    public void RemoveAll_ObservableCollection_RaisesTheEvents()
    {
        var collection = new ObservableCollection<int>(Enumerable.Range(0, 10));
        var events = new List<int>();
        collection.CollectionChanged += (_, e) =>
        {
            Assert.Equal(NotifyCollectionChangedAction.Remove, e.Action);
            events.Add((int)e.OldItems![0]!);
        };

        collection.RemoveAll(item => item % 3 is 0);

        Assert.Equal([1, 2, 4, 5, 7, 8], collection);
        Assert.Equal([0, 3, 6, 9], events.Order());
    }

    [Fact]
    public void RemoveAll_CollectionThatIsNotAList()
    {
        ICollection<int> set = new HashSet<int>(Enumerable.Range(0, 10));
        set.RemoveAll(item => item % 2 is 0);
        Assert.Equal([1, 3, 5, 7, 9], set.Order());
    }

    [Fact]
    public void IndexOf_AgreesForAllCollections()
    {
        double[] values = [1, -0d, double.NaN, 2, 2];
        foreach (var (value, expected) in new[] { (1d, 0), (0d, 1), (double.NaN, 2), (2d, 3), (5d, -1) })
        {
            AssertIndexOf(values, value, expected);
        }

        string[] strings = ["a", null, "b", "b"];
        foreach (var (value, expected) in new[] { ("a", 0), (default(string), 1), ("b", 2), ("c", -1) })
        {
            AssertIndexOf(strings, value, expected);
        }

        static void AssertIndexOf<T>(T[] items, T value, int expected)
        {
            Assert.Equal(expected, items.IndexOf(value));
            Assert.Equal(expected, EnumerableExtensions.IndexOf(items, value));
            Assert.Equal(expected, EnumerableExtensions.IndexOf(items.ToList(), value));
            Assert.Equal(expected, EnumerableExtensions.IndexOf(new CustomList<T>(items), value));
            Assert.Equal(expected, EnumerableExtensions.IndexOf(items.Select(item => item), value));
            Assert.Equal(expected, EnumerableExtensions.IndexOf(items, value, EqualityComparer<T>.Default));
        }
    }

    [Fact]
    public void IndexOf_WithComparer()
    {
        Assert.Equal(1, EnumerableExtensions.IndexOf(new[] { "a", "B" }, "b", StringComparer.OrdinalIgnoreCase));
        Assert.Equal(1, EnumerableExtensions.IndexOf(new List<string> { "a", "B" }, "b", StringComparer.OrdinalIgnoreCase));
        Assert.Equal(-1, EnumerableExtensions.IndexOf(new List<string> { "a", "B" }, "b", comparer: null));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(5_000)]
    [InlineData(40_000)]
    public void ParallelSort_ExceptionsDoNotDependOnTheLength(int length)
    {
        var values = new object[length];
        for (var i = 0; i < length; i++)
        {
            values[i] = new object();
        }

        // The same exceptions as Array.Sort
        Assert.Throws<InvalidOperationException>(() => values.ParallelSort(degreeOfParallelism: 4));
        Assert.Throws<InvalidOperationException>(() => values.ParallelStableSort(degreeOfParallelism: 4));

        var throwing = Comparer<object>.Create((_, _) => throw new NotSupportedException("boom"));
        Assert.IsType<NotSupportedException>(Assert.Throws<InvalidOperationException>(() => values.ParallelSort(degreeOfParallelism: 4, throwing)).InnerException);
        Assert.IsType<NotSupportedException>(Assert.Throws<InvalidOperationException>(() => values.ParallelStableSort(degreeOfParallelism: 4, throwing)).InnerException);
    }

    [Theory]
    [InlineData(4_096)]
    [InlineData(16_383)]
    [InlineData(16_384)]
    [InlineData(100_003)]
    public void ParallelSort_SortsLargeArrays(int length)
    {
        var values = new int[length];
        var state = 42u;
        for (var i = 0; i < length; i++)
        {
            state = (state * 1_664_525u) + 1_013_904_223u;
            values[i] = (int)(state >> 8) % 1_000;
        }

        var expected = values.Order().ToArray();
        foreach (var comparer in new[] { null, Comparer<int>.Create((left, right) => left.CompareTo(right)) })
        {
            var actual = (int[])values.Clone();
            actual.ParallelSort(degreeOfParallelism: 4, comparer);
            Assert.Equal(expected, actual);
        }
    }

    private sealed class EqualById(int id, string name)
    {
        public string Name { get; } = name;

        public override bool Equals(object obj) => obj is EqualById other && other.GetHashCode() == GetHashCode();
        public override int GetHashCode() => id;
    }

    private sealed class CustomList<T>(IEnumerable<T> items) : IList<T>
    {
        private readonly List<T> _items = [.. items];

        public T this[int index] { get => _items[index]; set => _items[index] = value; }
        public int Count => _items.Count;
        public bool IsReadOnly => false;
        public void Add(T item) => _items.Add(item);
        public void Clear() => _items.Clear();
        public bool Contains(T item) => _items.Contains(item);
        public void CopyTo(T[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);
        public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();
        public int IndexOf(T item) => _items.IndexOf(item);
        public void Insert(int index, T item) => _items.Insert(index, item);
        public bool Remove(T item) => _items.Remove(item);
        public void RemoveAt(int index) => _items.RemoveAt(index);
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
