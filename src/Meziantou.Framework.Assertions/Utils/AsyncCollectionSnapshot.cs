using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Assertions;

internal sealed class AsyncCollectionSnapshot<T> : IAsyncEnumerable<T>, IAsyncDisposable
{
    private readonly WindowedItemBuffer<T> _cache;
    private readonly IAsyncEnumerable<T> _source;
    private IAsyncEnumerator<T>? _enumerator;
    private bool _isComplete;
    private ExceptionDispatchInfo? _disposeError;
    private bool _isFailureReported;

    public AsyncCollectionSnapshot(IAsyncEnumerable<T> source)
    {
        _source = source;
        _cache = new WindowedItemBuffer<T>();
    }

    /// <summary>Creates a snapshot that retains only the first and the most recent observed items.</summary>
    public AsyncCollectionSnapshot(IAsyncEnumerable<T> source, int prefixCapacity, int recentCapacity)
    {
        _source = source;
        _cache = new WindowedItemBuffer<T>(prefixCapacity, recentCapacity);
    }

    public bool IsComplete => _isComplete;

    public int ObservedCount => _cache.Count;

    public IReadOnlyList<T> Items => _cache;

    public Enumerator GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        return new Enumerator(this, cancellationToken);
    }

    /// <inheritdoc cref="CollectionSnapshot{T}.GetCountText"/>
    public string GetCountText()
    {
        return CollectionSnapshot.FormatCount(ObservedCount, IsComplete);
    }

    /// <inheritdoc cref="CollectionSnapshot{T}.GetReportedItems"/>
    public IReadOnlyList<T> GetReportedItems()
    {
        _isFailureReported = true;

        return Items;
    }

    /// <inheritdoc cref="CollectionSnapshot{T}.StopDiscardingItems"/>
    public void StopDiscardingItems()
    {
        _cache.RetainAll();
    }

    public async ValueTask<(bool Success, T Item)> TryGetItem(int index, CancellationToken cancellationToken = default)
    {
        if (index < _cache.Count)
        {
            return (true, _cache[index]);
        }

        if (_isComplete)
        {
            return (false, default!);
        }

        _enumerator ??= _source.GetAsyncEnumerator(cancellationToken);

        Debug.Assert(_enumerator is not null);
        while (_cache.Count <= index && await _enumerator.MoveNextAsync().ConfigureAwait(false))
        {
            var item = _enumerator.Current;
            _cache.Add(item);
        }

        if (index < _cache.Count)
        {
            return (true, _cache[index]);
        }

        await CompleteEnumerationAsync().ConfigureAwait(false);

        return (false, default!);
    }

    public async ValueTask EnsureCompleteAsync(CancellationToken cancellationToken = default)
    {
        if (_isComplete)
            return;

        _enumerator ??= _source.GetAsyncEnumerator(cancellationToken);

        Debug.Assert(_enumerator is not null);
        while (await _enumerator.MoveNextAsync().ConfigureAwait(false))
        {
            _cache.Add(_enumerator.Current);
        }

        await CompleteEnumerationAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await DisposeEnumeratorAsync().ConfigureAwait(false);
        if (!_isFailureReported)
        {
            _disposeError?.Throw();
        }
    }

    private async ValueTask CompleteEnumerationAsync()
    {
        _isComplete = true;
        await DisposeEnumeratorAsync().ConfigureAwait(false);
    }

    /// <summary>Disposes the enumerator, and keeps the exception it throws for <see cref="DisposeAsync"/>: the result of the assertion is not known yet.</summary>
    private async ValueTask DisposeEnumeratorAsync()
    {
        if (_enumerator is null)
            return;

        var enumerator = _enumerator;
        _enumerator = null;
        try
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _disposeError ??= ExceptionDispatchInfo.Capture(exception);
        }
    }

    IAsyncEnumerator<T> IAsyncEnumerable<T>.GetAsyncEnumerator(CancellationToken cancellationToken)
    {
        return GetAsyncEnumerator(cancellationToken);
    }

    public sealed class Enumerator(AsyncCollectionSnapshot<T> snapshot, CancellationToken cancellationToken) : IAsyncEnumerator<T>
    {
        private int _index = -1;

        public T Current { get; private set; } = default!;

        public async ValueTask<bool> MoveNextAsync()
        {
            _index++;
            var (success, item) = await snapshot.TryGetItem(_index, cancellationToken).ConfigureAwait(false);
            if (success)
            {
                Current = item;
                return true;
            }

            Current = default!;

            return false;
        }

        public ValueTask DisposeAsync()
        {
            return default;
        }
    }
}
