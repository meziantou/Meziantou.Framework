namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// Reads the body of a response that arrives over time (https://fetch.spec.whatwg.org/#concept-body-stream): the bytes
/// received with the headers, then the chunks of <see cref="DocumentResource.RemainingContentBytes"/>, one chunk at a time
/// (the <c>ReadableStream</c> of the body of <c>fetch()</c> pulls them as it is read). The reading stops when the fetch is
/// aborted (the cancellation token) or when the reader is canceled; the chunks are not read before they are needed.
/// </summary>
internal sealed class FetchBodyReader
{
    private readonly Lock _lock = new();
    private readonly ReadOnlyMemory<byte> _first;
    private readonly IAsyncEnumerable<ReadOnlyMemory<byte>> _remaining;
    private readonly CancellationToken _cancellationToken;
    private IAsyncEnumerator<ReadOnlyMemory<byte>>? _enumerator;
    private bool _firstRead;
    private bool _reading;
    private bool _closed;
    private long _length;

    private FetchBodyReader(ReadOnlyMemory<byte> first, IAsyncEnumerable<ReadOnlyMemory<byte>> remaining, CancellationToken cancellationToken)
    {
        _first = first;
        _remaining = remaining;
        _cancellationToken = cancellationToken;
        (remaining as IReusableChunksBody)?.ReuseChunks();
    }

    /// <summary>Returns a reader of the body of a response whose body arrives over time, or null when the body is complete.</summary>
    public static FetchBodyReader? Create(FetchResponse response, CancellationToken cancellationToken)
        => response.Resource is { ContentBytes: { } first, RemainingContentBytes: { } remaining } ? new FetchBodyReader(first, remaining, cancellationToken) : null;

    /// <summary>Returns a reader of the rest of a body, that only <see cref="Cancel"/> stops.</summary>
    public static FetchBodyReader Create(IAsyncEnumerable<ReadOnlyMemory<byte>> remaining) => new(ReadOnlyMemory<byte>.Empty, remaining, CancellationToken.None);

    /// <summary>The number of bytes of the body read so far.</summary>
    public long Length => Interlocked.Read(ref _length);

    /// <summary>
    /// Returns the next chunk of the body (never empty), or null at the end of the body. The memory of the chunk can be reused
    /// for the next one: the caller copies the bytes that it keeps before it calls the method again. The task fails with an
    /// <see cref="OperationCanceledException"/> when the fetch is aborted or the reader is canceled, and with another
    /// exception when the body fails (e.g. the connection is closed before the end of the body).
    /// </summary>
    public async Task<ReadOnlyMemory<byte>?> ReadAsync()
    {
        IAsyncEnumerator<ReadOnlyMemory<byte>> enumerator;
        lock (_lock)
        {
            if (_closed || _cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(_cancellationToken);

            if (_reading)
                throw new InvalidOperationException("A chunk is already being read");

            if (!_firstRead)
            {
                _firstRead = true;
                if (!_first.IsEmpty)
                {
                    _length += _first.Length;
                    return _first;
                }
            }

            _reading = true;
            enumerator = _enumerator ??= _remaining.GetAsyncEnumerator(_cancellationToken);
        }

        var end = true;
        try
        {
            while (await enumerator.MoveNextAsync().ConfigureAwait(false))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (!enumerator.Current.IsEmpty)
                {
                    end = false;
                    Interlocked.Add(ref _length, enumerator.Current.Length);
                    return enumerator.Current;
                }
            }

            // A body that is discarded because the fetch is aborted can end without exception: it is not complete
            _cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        finally
        {
            bool dispose;
            lock (_lock)
            {
                _reading = false;
                dispose = end || _closed || _cancellationToken.IsCancellationRequested;
                _closed |= dispose;
            }

            if (dispose)
            {
                await DisposeEnumeratorAsync(enumerator).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Stops reading the body (the stream is canceled, or the fetch is aborted): the rest of the body is not read.</summary>
    public void Cancel()
    {
        IAsyncEnumerator<ReadOnlyMemory<byte>>? enumerator;
        bool isEnumerated;
        lock (_lock)
        {
            if (_closed)
                return;

            _closed = true;
            isEnumerated = _enumerator is not null;

            // A chunk being read is disposed when the read completes
            enumerator = _reading ? null : _enumerator;
        }

        if (enumerator is not null)
        {
            _ = DisposeEnumeratorAsync(enumerator);
        }

        // What sends a body that is not read yet is released (e.g. the stream of a service worker is canceled). Another sequence
        // must not be enumerated twice: an async iterator that ends at the same time would be started again
        if (!isEnumerated || _remaining is IDiscardableBody)
        {
            ResponseBodies.Discard(_remaining);
        }
    }

    private static async Task DisposeEnumeratorAsync(IAsyncEnumerator<ReadOnlyMemory<byte>> enumerator)
    {
        try
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The rest of the body is not needed
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
