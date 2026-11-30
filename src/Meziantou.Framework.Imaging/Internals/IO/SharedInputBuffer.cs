namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The rented copy of the encoded data of an <see cref="ImageCollection"/>, charged to the allocation scope of the
/// collection. The decodes of the entries read it in place, from several threads, and disposing the collection does not wait
/// for them: the buffer goes back to the pool once the collection is disposed and the last decode ended.
/// </summary>
internal sealed class SharedInputBuffer : IDisposable
{
    private readonly Lock _lock = new();
    private readonly PooledBuffer _buffer;
    private int _readers;
    private bool _disposed;

    /// <param name="data">The data to copy, not empty.</param>
    /// <param name="configuration">The configuration whose limits and buffer pool apply.</param>
    /// <exception cref="ImageResourceLimitException">The copy exceeds the allocation limit; nothing is allocated.</exception>
    public SharedInputBuffer(ReadOnlySpan<byte> data, ImageConfiguration configuration)
    {
        _buffer = AllocationScope.Create(configuration, "ImageCollection").Rent(data.Length, AllocationKind.DecoderState, clear: false);
        data.CopyTo(_buffer.Span);
    }

    public ReadOnlyMemory<byte> Memory => _buffer.Memory;

    /// <summary>Keeps the buffer until <see cref="Release"/> is called.</summary>
    /// <exception cref="ObjectDisposedException">The collection is disposed.</exception>
    public void Acquire()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, typeof(ImageCollection));
            _readers++;
        }
    }

    public void Release()
    {
        lock (_lock)
        {
            _readers--;
            if (!_disposed || _readers > 0)
                return;
        }

        _buffer.Dispose();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            if (_readers > 0)
                return;
        }

        _buffer.Dispose();
    }
}
