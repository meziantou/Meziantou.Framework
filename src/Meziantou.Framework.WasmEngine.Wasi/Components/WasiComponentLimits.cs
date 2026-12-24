using Meziantou.Framework.WasmEngine.Components;

namespace Meziantou.Framework.WasmEngine.Wasi.Components;

/// <summary>The limits of the sockets, of HTTP and of the streams of a component (see <see cref="WasiOptions"/>).</summary>
internal sealed class WasiComponentLimits(int maxOpenSockets, int maxConcurrentHttpRequests, int maxConcurrentNameLookups, long maxHttpFieldsSize)
{
    /// <summary>The limits of the default options.</summary>
    public WasiComponentLimits()
        : this(WasiOptions.DefaultMaxOpenSockets, WasiOptions.DefaultMaxConcurrentHttpRequests, WasiOptions.DefaultMaxConcurrentNameLookups, WasiOptions.DefaultMaxHttpFieldsSize)
    {
    }

    /// <summary>The sockets that are open.</summary>
    public WasiLimiter Sockets { get; } = new(maxOpenSockets);

    /// <summary>The HTTP requests that are open.</summary>
    public WasiLimiter HttpRequests { get; } = new(maxConcurrentHttpRequests);

    /// <summary>The name lookups that are running.</summary>
    public WasiLimiter NameLookups { get; } = new(maxConcurrentNameLookups);

    /// <summary>The size of the HTTP fields that the component holds.</summary>
    public WasiSizeLimit HttpFields { get; } = new(maxHttpFieldsSize);

    /// <summary>The buffers of the streams of the host that the component reads.</summary>
    public WasiReadBuffers ReadBuffers { get; } = new();
}

/// <summary>A limit of the number of resources of a kind.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "A semaphore whose wait handle is not used has nothing to release")]
internal sealed class WasiLimiter(int maximum)
{
    private readonly SemaphoreSlim _available = new(maximum);

    /// <summary>Takes a place, or returns null when the limit is reached.</summary>
    public Lease? TryAcquire() => _available.WaitAsync(0) is { IsCompletedSuccessfully: true, Result: true } ? new Lease(_available) : null;

    /// <summary>Takes a place once there is one.</summary>
    public async ValueTask<Lease> AcquireAsync(CancellationToken cancellationToken)
    {
        await _available.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Lease(_available);
    }

    /// <summary>A place, that is released once.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The limiter owns the semaphore")]
    public sealed class Lease(SemaphoreSlim available) : IDisposable
    {
        private SemaphoreSlim? _available = available;

        public void Dispose() => Interlocked.Exchange(ref _available, null)?.Release();
    }
}

/// <summary>A limit of a total size, in bytes.</summary>
internal sealed class WasiSizeLimit(long maximum)
{
    private long _size;

    public long Size => Interlocked.Read(ref _size);

    /// <summary>Counts bytes: returns false, without counting them, when the total is beyond the limit.</summary>
    public bool TryAdd(long size)
    {
        if (Interlocked.Add(ref _size, size) <= maximum)
            return true;

        Remove(size);
        return false;
    }

    public void Remove(long size) => Interlocked.Add(ref _size, -size);
}

/// <summary>
/// The copies of the streams of the host to the streams of the component. A copy reads a chunk when the component reads its
/// stream, and keeps it until the component has read it all: the chunks of a component that reads many streams at the same
/// time are smaller and smaller, down to <see cref="MinChunkSize"/>, so that the memory of all the chunks is limited.
/// </summary>
internal sealed class WasiReadBuffers
{
    internal const int MaxChunkSize = 64 * 1024;
    internal const int MinChunkSize = 256;
    internal const int MaxSize = 2 * 1024 * 1024;

    private long _size;

    /// <summary>The size of the chunks of the copies that are running.</summary>
    public long Size => Interlocked.Read(ref _size);

    /// <summary>
    /// Copies the bytes that <paramref name="read"/> returns to a stream of the component, until it returns 0 or the
    /// component drops the stream.
    /// </summary>
    /// <param name="read">Reads bytes: returns 0 at the end.</param>
    /// <param name="writer">The stream of the component.</param>
    /// <param name="storeDisposed">The token cancelled when the store is disposed: the copy does not continue then, and releases its chunk.</param>
    /// <param name="unread">Receives the bytes that the component did not read when it dropped the stream, or null.</param>
    public async Task CopyAsync(Func<Memory<byte>, ValueTask<int>> read, ComponentStreamWriter writer, CancellationToken storeDisposed, Action<ReadOnlyMemory<byte>>? unread = null)
    {
        using var chunk = new Chunk(this, storeDisposed);
        while (await writer.WaitForReaderAsync(storeDisposed).ConfigureAwait(true))
        {
            var buffer = chunk.GetBuffer();
            var count = await read(buffer).ConfigureAwait(true);
            if (count == 0)
                return;

            var written = await writer.WriteAsync(buffer[..count]).ConfigureAwait(true);
            if (written < count)
            {
                unread?.Invoke(buffer[written..count]);
            }
        }

        storeDisposed.ThrowIfCancellationRequested();
    }

    /// <summary>The buffer of a copy, whose size is counted.</summary>
    private sealed class Chunk : IDisposable
    {
        private readonly WasiReadBuffers _buffers;
        private readonly CancellationTokenRegistration _registration;
        private readonly Lock _lock = new();
        private byte[] _buffer = [];
        private bool _disposed;

        public Chunk(WasiReadBuffers buffers, CancellationToken storeDisposed)
        {
            _buffers = buffers;
            _registration = storeDisposed.Register(static chunk => ((Chunk)chunk!).Release(), this);
        }

        /// <summary>Returns a buffer whose size depends on the size of the buffers of the other copies.</summary>
        public Memory<byte> GetBuffer()
        {
            lock (_lock)
            {
                var others = Interlocked.Add(ref _buffers._size, -_buffer.Length);
                var size = (int)Math.Clamp((MaxSize - others) / 8, MinChunkSize, MaxChunkSize);

                // The size of a buffer is a power of 2: the copies do not allocate a buffer for each small change
                size = 1 << System.Numerics.BitOperations.Log2((uint)size);
                if (_disposed)
                {
                    _buffer = [];
                    return new byte[size];
                }

                if (_buffer.Length != size)
                {
                    _buffer = new byte[size];
                }

                Interlocked.Add(ref _buffers._size, size);
                return _buffer;
            }
        }

        private void Release()
        {
            lock (_lock)
            {
                if (_disposed)
                    return;

                _disposed = true;
                Interlocked.Add(ref _buffers._size, -_buffer.Length);
                _buffer = [];
            }
        }

        public void Dispose()
        {
            _registration.Dispose();
            Release();
        }
    }
}
