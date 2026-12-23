using System.Collections.Immutable;
using System.Collections;
using AssertionsAssert = Meziantou.Framework.Assertions.Assert;

namespace Meziantou.Framework.Assertions.Tests;

public sealed class CollectionSnapshotTests
{
    [Fact]
    public void Create_UsesArrayDirectly()
    {
        var source = new[] { 1, 2, 3 };

        using var snapshot = CollectionSnapshot.Create<int>(source);

        AssertionsAssert.True(snapshot.IsComplete);
        AssertionsAssert.Equal(source.Length, snapshot.ObservedCount);
        AssertionsAssert.Same(source, snapshot.Items);
    }

    [Fact]
    public void Create_UsesListDirectly()
    {
        var source = new List<int> { 1, 2, 3 };

        using var snapshot = CollectionSnapshot.Create<int>(source);

        AssertionsAssert.True(snapshot.IsComplete);
        AssertionsAssert.Equal(source.Count, snapshot.ObservedCount);
        AssertionsAssert.Same(source, snapshot.Items);
    }

    [Fact]
    public void Equal_UsesReadOnlyListIndexer()
    {
        var actual = new ThrowingEnumerableReadOnlyList<int>([1, 2, 3]);

        AssertionsAssert.Equal<int>([1, 2, 3], actual);
    }

    [Fact]
    public void Equal_UsesListIndexer()
    {
        var actual = new ThrowingEnumerableList<int>([1, 2, 3]);

        AssertionsAssert.Equal<int>([1, 2, 3], actual);
    }

    [Fact]
    public void EnsureComplete_ReadOnlyList_IsNoOp()
    {
        var source = new ThrowingEnumerableReadOnlyList<int>([1, 2, 3]);

        using var snapshot = CollectionSnapshot.Create<int>(source);
        snapshot.EnsureComplete();

        AssertionsAssert.True(snapshot.IsComplete);
        AssertionsAssert.Same(source, snapshot.Items);
    }

    [Fact]
    public void Create_LazyEnumerableCachesItemsIncrementally()
    {
        var source = new TrackingEnumerable<int>([1, 2, 3]);

        using var snapshot = CollectionSnapshot.Create<int>(source);

        AssertionsAssert.False(snapshot.IsComplete);
        AssertionsAssert.Equal(0, snapshot.ObservedCount);
        AssertionsAssert.Equal(0, source.MoveNextCount);

        AssertionsAssert.True(snapshot.TryGetItem(0, out var item));
        AssertionsAssert.Equal(1, item);
        AssertionsAssert.Equal(1, snapshot.ObservedCount);
        AssertionsAssert.Equal(1, source.MoveNextCount);
        AssertionsAssert.False(snapshot.IsComplete);

        snapshot.Dispose();

        AssertionsAssert.True(source.EnumeratorDisposed);
    }

    [Fact]
    public void Create_LazyEnumerableCompletesWhenFullyObserved()
    {
        var source = new TrackingEnumerable<int>([1]);

        using var snapshot = CollectionSnapshot.Create<int>(source);

        AssertionsAssert.True(snapshot.TryGetItem(0, out var item));
        AssertionsAssert.Equal(1, item);
        AssertionsAssert.False(snapshot.TryGetItem(1, out _));
        AssertionsAssert.True(snapshot.IsComplete);
        AssertionsAssert.True(source.EnumeratorDisposed);
    }

    [Fact]
    public void Create_LazyEnumerable_CanFetchSkippedIndex()
    {
        var source = new TrackingEnumerable<int>([1, 2, 3]);

        using var snapshot = CollectionSnapshot.Create<int>(source);

        AssertionsAssert.True(snapshot.TryGetItem(2, out var item));
        AssertionsAssert.Equal(3, item);
        AssertionsAssert.Equal(3, snapshot.ObservedCount);
        AssertionsAssert.Equal(3, source.MoveNextCount);
        AssertionsAssert.False(snapshot.IsComplete);
    }

    [Fact]
    public void Create_LazyEnumerableWithLargeKnownCount_DoesNotReserveCapacityForUnobservedItems()
    {
        using var snapshot = CollectionSnapshot.Create<int>(Enumerable.Range(0, 50_000_000).Select(i => i));

        AssertionsAssert.True(snapshot.TryGetItem(0, out _));

        var cache = AssertionsAssert.IsType<List<int>>(snapshot.Items);
        AssertionsAssert.InRange(cache.Capacity, 1, 64);
    }

    [Fact]
    public void EnsureComplete_LazyEnumerableWithKnownCount_SizesTheCacheOnce()
    {
        IEnumerable<int> source = new HashSet<int>(Enumerable.Range(0, 1_000));

        using var snapshot = CollectionSnapshot.Create<int>(source);
        snapshot.EnsureComplete();

        var cache = AssertionsAssert.IsType<List<int>>(snapshot.Items);
        AssertionsAssert.HasCount(1_000, cache);
        AssertionsAssert.Equal(1_000, cache.Capacity);
    }

    [Fact]
    public async Task Create_AsyncEnumerableCachesItemsIncrementally()
    {
        var source = new TrackingAsyncEnumerable<int>([1, 2, 3]);

        await using var snapshot = CollectionSnapshot.Create<int>(source);

        AssertionsAssert.False(snapshot.IsComplete);
        AssertionsAssert.Equal(0, snapshot.ObservedCount);
        AssertionsAssert.Equal(0, source.MoveNextCount);

        var (success, item) = await snapshot.TryGetItem(0, TestContext.Current.CancellationToken);

        AssertionsAssert.True(success);
        AssertionsAssert.Equal(1, item);
        AssertionsAssert.Equal(1, snapshot.ObservedCount);
        AssertionsAssert.Equal(1, source.MoveNextCount);
        AssertionsAssert.False(snapshot.IsComplete);

        await snapshot.DisposeAsync();

        AssertionsAssert.True(source.EnumeratorDisposed);
    }

    [Fact]
    public async Task Create_AsyncEnumerable_CanFetchSkippedIndex()
    {
        var source = new TrackingAsyncEnumerable<int>([1, 2, 3]);

        await using var snapshot = CollectionSnapshot.Create<int>(source);

        var (success, item) = await snapshot.TryGetItem(2, TestContext.Current.CancellationToken);

        AssertionsAssert.True(success);
        AssertionsAssert.Equal(3, item);
        AssertionsAssert.Equal(3, snapshot.ObservedCount);
        AssertionsAssert.Equal(3, source.MoveNextCount);
        AssertionsAssert.False(snapshot.IsComplete);
    }

    [Fact]
    public async Task AsyncSnapshot_CanBeEnumerated()
    {
        var source = new TrackingAsyncEnumerable<int>([1, 2, 3]);
        var result = new List<int>();

        await using var snapshot = CollectionSnapshot.Create<int>(source);
        await foreach (var item in snapshot.WithCancellation(TestContext.Current.CancellationToken))
        {
            result.Add(item);
        }

        AssertionsAssert.Equal<int>([1, 2, 3], result);
        AssertionsAssert.True(snapshot.IsComplete);
        AssertionsAssert.True(source.EnumeratorDisposed);
    }

    [Fact]
    public void WindowedItemBuffer_RetainsOnlyTheFirstAndMostRecentItems()
    {
        var buffer = new WindowedItemBuffer<int>(prefixCapacity: 3, recentCapacity: 2);
        for (var i = 0; i < 10_000; i++)
        {
            buffer.Add(i);
        }

        AssertionsAssert.Equal(10_000, buffer.Count);
        AssertionsAssert.InRange(buffer.RetainedCount, 5, 3 + 2 + 64);
        AssertionsAssert.True(buffer.TryGetItem(2, out var prefixItem));
        AssertionsAssert.Equal(2, prefixItem);
        AssertionsAssert.True(buffer.TryGetItem(9_998, out var recentItem));
        AssertionsAssert.Equal(9_998, recentItem);
        AssertionsAssert.Equal(9_999, buffer[9_999]);
        AssertionsAssert.False(buffer.TryGetItem(5_000, out _));
        AssertionsAssert.Throws<InvalidOperationException>(() => buffer[5_000]);
        AssertionsAssert.Throws<ArgumentOutOfRangeException>(() => buffer[10_000]);
        AssertionsAssert.HasCount(10_000, buffer.ToList());
    }

    [Fact]
    public void WindowedItemBuffer_RetainAllStopsDiscarding()
    {
        var buffer = new WindowedItemBuffer<int>(prefixCapacity: 1, recentCapacity: 1);
        for (var i = 0; i < 100; i++)
        {
            buffer.Add(i);
        }

        buffer.RetainAll();
        var retainedBefore = buffer.RetainedCount;
        for (var i = 100; i < 1_000; i++)
        {
            buffer.Add(i);
        }

        AssertionsAssert.Equal(retainedBefore + 900, buffer.RetainedCount);
        AssertionsAssert.True(buffer.TryGetItem(99, out var item));
        AssertionsAssert.Equal(99, item);
    }

    [Fact]
    public void CreateSinglePass_UsesListDirectly()
    {
        var source = new List<int> { 1, 2, 3 };

        using var snapshot = CollectionSnapshot.CreateSinglePass<int>(source);

        AssertionsAssert.True(snapshot.IsComplete);
        AssertionsAssert.Same(source, snapshot.Items);
    }

    [Fact]
    public void CreateSinglePass_LazyEnumerableReadsItemsInOrder()
    {
        var source = new TrackingEnumerable<int>(Enumerable.Range(0, 1_000).ToArray());

        using var snapshot = CollectionSnapshot.CreateSinglePass<int>(source);
        for (var i = 0; i < 1_000; i++)
        {
            AssertionsAssert.True(snapshot.TryGetItem(i, out var item));
            AssertionsAssert.Equal(i, item);
        }

        AssertionsAssert.False(snapshot.TryGetItem(1_000, out _));
        AssertionsAssert.True(snapshot.IsComplete);
        AssertionsAssert.Equal(1_000, snapshot.ObservedCount);
        AssertionsAssert.Equal("1000", snapshot.GetCountText());
        AssertionsAssert.True(source.EnumeratorDisposed);
    }

    [Fact]
    public void GetCountText_IsALowerBoundForAnIncompleteSequence()
    {
        using var snapshot = CollectionSnapshot.Create<int>(AssertionTestHelpers.EndlessSequence());

        AssertionsAssert.True(snapshot.TryGetItem(4, out _));

        AssertionsAssert.Equal("at least 5", snapshot.GetCountText());
    }

    private sealed class ThrowingEnumerableReadOnlyList<T>(IReadOnlyList<T> items) : IReadOnlyList<T>
    {
        public int Count => items.Count;

        public T this[int index] => items[index];

        public IEnumerator<T> GetEnumerator() => throw new AssertionException("GetEnumerator should not be used.");

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ThrowingEnumerableList<T>(IReadOnlyList<T> items) : IList<T>
    {
        public int Count => items.Count;

        public bool IsReadOnly => true;

        public T this[int index]
        {
            get => items[index];
            set => throw new NotSupportedException();
        }

        public int IndexOf(T item) => throw new AssertionException("IndexOf should not be used.");

        public void Insert(int index, T item) => throw new NotSupportedException();

        public void RemoveAt(int index) => throw new NotSupportedException();

        public void Add(T item) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public bool Contains(T item) => throw new AssertionException("Contains should not be used.");

        public void CopyTo(T[] array, int arrayIndex) => throw new AssertionException("CopyTo should not be used.");

        public bool Remove(T item) => throw new NotSupportedException();

        public IEnumerator<T> GetEnumerator() => throw new AssertionException("GetEnumerator should not be used.");

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class TrackingEnumerable<T>(IReadOnlyList<T> items) : IEnumerable<T>
    {
        public int MoveNextCount { get; private set; }

        public bool EnumeratorDisposed { get; private set; }

        public IEnumerator<T> GetEnumerator()
        {
            return new Enumerator(this, items);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private sealed class Enumerator(TrackingEnumerable<T> owner, IReadOnlyList<T> items) : IEnumerator<T>
        {
            private int _index = -1;

            public T Current => items[_index];

            object? IEnumerator.Current => Current;

            public bool MoveNext()
            {
                owner.MoveNextCount++;
                _index++;

                return _index < items.Count;
            }

            public void Reset() => throw new NotSupportedException();

            public void Dispose()
            {
                owner.EnumeratorDisposed = true;
            }
        }
    }

    private sealed class TrackingAsyncEnumerable<T>(IReadOnlyList<T> items) : IAsyncEnumerable<T>
    {
        public int MoveNextCount { get; private set; }

        public bool EnumeratorDisposed { get; private set; }

        public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            return new Enumerator(this, items);
        }

        private sealed class Enumerator(TrackingAsyncEnumerable<T> owner, IReadOnlyList<T> items) : IAsyncEnumerator<T>
        {
            private int _index = -1;

            public T Current => items[_index];

            public ValueTask<bool> MoveNextAsync()
            {
                owner.MoveNextCount++;
                _index++;

                return ValueTask.FromResult(_index < items.Count);
            }

            public ValueTask DisposeAsync()
            {
                owner.EnumeratorDisposed = true;

                return ValueTask.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task EnumeratorWhoseDisposeThrows_DoesNotReplaceTheFailure()
    {
        var errors = new List<string>();
        Fails(() => AssertionsAssert.Equal(Values(1, 2), Values(1, 3)));
        Fails(() => AssertionsAssert.Equal(Values(1, 2), Values(1)));
        Fails(() => AssertionsAssert.NotEqual(Values(1), Values(1)));
        Fails(() => AssertionsAssert.EqualUnordered(Values(1), Values(2)));
        Fails(() => AssertionsAssert.NotEqualUnordered(Values(1, 2), Values(2, 1)));
        Fails(() => AssertionsAssert.Contains(5, Values(1, 2)));
        Fails(() => AssertionsAssert.DoesNotContain(1, Values(1, 2)));
        Fails(() => AssertionsAssert.StartsWith([2], Values(1, 2)));
        Fails(() => AssertionsAssert.DoesNotStartWith([1], Values(1, 2)));
        Fails(() => AssertionsAssert.EndsWith([1], Values(1, 2)));
        Fails(() => AssertionsAssert.DoesNotEndWith([2], Values(1, 2)));
        Fails(() => AssertionsAssert.HasCount(1, Values(1, 2)));
        Fails(() => AssertionsAssert.DoesNotHaveCount(2, Values(1, 2)));
        Fails(() => AssertionsAssert.Empty(Values(1, 2)));
        Fails(() => AssertionsAssert.NotEmpty(Values()));
        Fails(() => AssertionsAssert.Single(Values(1, 2)));
        Fails(() => AssertionsAssert.Distinct(Values(1, 1)));
        Fails(() => AssertionsAssert.NotDistinct(Values(1, 2)));
        Fails(() => AssertionsAssert.All(Values(1, 2), x => x < 2));
        Fails(() => AssertionsAssert.DoesNotAll(Values(1, 2), x => x > 0));
        Fails(() => AssertionsAssert.Collection(Values(1, 2), x => AssertionsAssert.Equal(1, x)));
        Fails(() => AssertionsAssert.Subset(Values(1), Values(2)));
        Fails(() => AssertionsAssert.NotProperSubset(Values(1, 2), Values(1)));
        Fails(() => AssertionsAssert.Equal(new[] { Values(1, 2) }, new[] { Values(1, 3) }));
        Fails(() => AssertionsAssert.Equivalent(Values(1, 2), Values(1, 3)));

        await AssertionsAssert.ThrowsAsync<AssertionException>(() => AssertionsAssert.Equal(ValuesAsync(1, 2), ValuesAsync(1, 3)));
        await AssertionsAssert.ThrowsAsync<AssertionException>(() => AssertionsAssert.Empty(ValuesAsync(1)));
        await AssertionsAssert.ThrowsAsync<AssertionException>(() => AssertionsAssert.All(ValuesAsync(1), x => x < 1));

        AssertionsAssert.Empty(errors);

        void Fails(Action action, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(action))] string? expression = null)
        {
            if (global::Xunit.Record.Exception(action) is var exception and not AssertionException)
            {
                errors.Add($"{expression} threw {exception?.GetType()}");
            }
        }

        static IEnumerable<int> Values(params int[] values) => new DisposeThrows(values);

        static IAsyncEnumerable<int> ValuesAsync(params int[] values) => new DisposeAsyncThrows(values);
    }

    [Fact]
    public void EnumeratorWhoseDisposeThrows_IsNotIgnoredWhenTheAssertionPasses()
    {
#pragma warning disable MFAS0001 // The lazy sequence is the expected value
        AssertionsAssert.Throws<NotSupportedException>(() => AssertionsAssert.Equal(new DisposeThrows(1), [1]));
#pragma warning restore MFAS0001
        AssertionsAssert.Throws<NotSupportedException>(() => AssertionsAssert.NotEmpty(new DisposeThrows(1)));
    }

    private sealed class DisposeThrows(params int[] values) : IEnumerable<int>
    {
        public IEnumerator<int> GetEnumerator() => new Enumerator(values);

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private sealed class Enumerator(int[] values) : IEnumerator<int>
        {
            private int _index = -1;

            public int Current => values[_index];

            object IEnumerator.Current => Current;

            public bool MoveNext() => ++_index < values.Length;

            public void Reset() => _index = -1;

            public void Dispose() => throw new NotSupportedException();
        }
    }

    private sealed class DisposeAsyncThrows(params int[] values) : IAsyncEnumerable<int>
    {
        public IAsyncEnumerator<int> GetAsyncEnumerator(CancellationToken cancellationToken = default) => new Enumerator(values);

        private sealed class Enumerator(int[] values) : IAsyncEnumerator<int>
        {
            private int _index = -1;

            public int Current => values[_index];

            public ValueTask<bool> MoveNextAsync() => ValueTask.FromResult(++_index < values.Length);

            public ValueTask DisposeAsync() => throw new NotSupportedException();
        }
    }

    [Fact]
    public async Task DefaultImmutableArray_FailsLikeANullCollection()
    {
        ImmutableArray<int> value = default;
        ImmutableArray<string> strings = default;
        ImmutableArray<int> one = [1];
        System.Collections.IEnumerable nonGeneric = value;

        AssertionsAssert.Equal(value, value);
        AssertionsAssert.EqualUnordered(value, value);
        AssertionsAssert.Equivalent(value, value);
        AssertionsAssert.NotEqual(value, one);
        AssertionsAssert.NotEqualUnordered(value, one);
        AssertionsAssert.NotProperSubset(one, value);
        AssertionsAssert.NotProperSuperset(one, value);

        Fails(() => AssertionsAssert.Equal(value, one));
        Fails(() => AssertionsAssert.NotEqual(value, value));
        Fails(() => AssertionsAssert.EqualUnordered(one, value));
        Fails(() => AssertionsAssert.NotEqualUnordered(value, value));
        Fails(() => AssertionsAssert.Equivalent(value, one));
        Fails(() => AssertionsAssert.NotEquivalent(value, value));
        Fails(() => AssertionsAssert.Contains(1, value));
        Fails(() => AssertionsAssert.Contains(1, nonGeneric));
        Fails(() => AssertionsAssert.Contains(value, x => x > 0));
        Fails(() => AssertionsAssert.Contains(one, value));
        Fails(() => AssertionsAssert.Contains(value, one));
        Fails(() => AssertionsAssert.DoesNotContain(1, value));
        Fails(() => AssertionsAssert.DoesNotContain(1, nonGeneric));
        Fails(() => AssertionsAssert.DoesNotContain(value, x => x > 0));
        Fails(() => AssertionsAssert.DoesNotContain(one, value));
        Fails(() => AssertionsAssert.DoesNotContain(value, one));
        Fails(() => AssertionsAssert.StartsWith(1, value));
        Fails(() => AssertionsAssert.StartsWith(one, value));
        Fails(() => AssertionsAssert.StartsWith(value, one));
        Fails(() => AssertionsAssert.StartsWith(nonGeneric, nonGeneric));
        Fails(() => AssertionsAssert.DoesNotStartWith(1, value));
        Fails(() => AssertionsAssert.DoesNotStartWith(one, value));
        Fails(() => AssertionsAssert.DoesNotStartWith(value, one));
        Fails(() => AssertionsAssert.EndsWith(1, value));
        Fails(() => AssertionsAssert.EndsWith(one, value));
        Fails(() => AssertionsAssert.EndsWith(value, one));
        Fails(() => AssertionsAssert.DoesNotEndWith(1, value));
        Fails(() => AssertionsAssert.DoesNotEndWith(one, value));
        Fails(() => AssertionsAssert.DoesNotEndWith(value, one));
#pragma warning disable MFAS0030 // These assertions are the ones under test
        Fails(() => AssertionsAssert.HasCount(0, value));
        Fails(() => AssertionsAssert.HasCount(0, nonGeneric));
        Fails(() => AssertionsAssert.HasCountGreaterThan(0, value));
        Fails(() => AssertionsAssert.HasCountGreaterThanOrEqual(0, value));
        Fails(() => AssertionsAssert.HasCountLessThan(1, value));
#pragma warning restore MFAS0030
        Fails(() => AssertionsAssert.HasCountLessThanOrEqual(1, value));
        Fails(() => AssertionsAssert.DoesNotHaveCount(1, value));
        Fails(() => AssertionsAssert.DoesNotHaveCount(1, nonGeneric));
        Fails(() => AssertionsAssert.Empty(value));
        Fails(() => AssertionsAssert.Empty(nonGeneric));
        Fails(() => AssertionsAssert.NotEmpty(value));
        Fails(() => AssertionsAssert.NotEmpty(nonGeneric));
        Fails(() => AssertionsAssert.Single(value));
        Fails(() => AssertionsAssert.Single(value, x => x > 0));
        Fails(() => AssertionsAssert.Single(nonGeneric));
        Fails(() => AssertionsAssert.All(value, x => x > 0));
        Fails(() => AssertionsAssert.All(value, (int x) => AssertionsAssert.Equal(1, x)));
        Fails(() => AssertionsAssert.All(nonGeneric, x => x is not null));
        Fails(() => AssertionsAssert.DoesNotAll(value, x => x > 0));
        Fails(() => AssertionsAssert.Collection(value, x => AssertionsAssert.Equal(1, x)));
        Fails(() => AssertionsAssert.Distinct(value));
        Fails(() => AssertionsAssert.NotDistinct(value));
        Fails(() => AssertionsAssert.Subset(one, value));
        Fails(() => AssertionsAssert.Subset(value, one));
        Fails(() => AssertionsAssert.ProperSubset(one, value));
        Fails(() => AssertionsAssert.Superset(one, value));
        Fails(() => AssertionsAssert.ProperSuperset(one, value));
        Fails(() => AssertionsAssert.NotProperSubset(value, one));
        Fails(() => AssertionsAssert.Contains<object>("a", (IEnumerable<object>)strings));
        Fails(() => AssertionsAssert.Null((object)value));

#pragma warning disable MFAS0001 // The lazy sequence is the expected value
        await AssertionsAssert.Equal(value, (IAsyncEnumerable<int>?)null);
#pragma warning restore MFAS0001
        await AssertionsAssert.ThrowsAsync<AssertionException>(() => AssertionsAssert.Equal(value, AsyncEnumerable.Range(0, 2)));
        await AssertionsAssert.ThrowsAsync<AssertionException>(() => AssertionsAssert.StartsWith(value, AsyncEnumerable.Range(0, 2)));

        static void Fails(Action action, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(action))] string? expression = null)
        {
            var exception = global::Xunit.Record.Exception(action);
            global::Xunit.Assert.True(exception is AssertionException, $"{expression} threw {exception}");
        }
    }
}
