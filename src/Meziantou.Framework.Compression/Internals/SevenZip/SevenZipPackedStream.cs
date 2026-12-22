using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// A packed stream of a folder. Each read seeks the archive to its position, so several packed streams can be read
/// alternately, and at the same time by several threads when they share a lock.
/// </summary>
internal sealed class SevenZipPackedStream : ReadOnlyStreamBase
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The archive owns the stream")]
    private readonly Stream _archive;
    private readonly Lock? _lock;
    private long _position;
    private long _remaining;

    public SevenZipPackedStream(Stream archive, long offset, long length, Lock? sourceLock)
    {
        _archive = archive;
        _position = offset;
        _remaining = length;
        _lock = sourceLock;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        if (_remaining <= 0 || buffer.IsEmpty)
            return 0;

        buffer = buffer[..(int)Math.Min(buffer.Length, _remaining)];
        if (_lock is null)
            return ReadArchive(buffer);

        lock (_lock)
        {
            return ReadArchive(buffer);
        }
    }

    private int ReadArchive(Span<byte> buffer)
    {
        Seek();
        return Advance(_archive.Read(buffer));
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        // The threads that share the archive only read it synchronously
        if (_lock is not null)
            return ReadCore(buffer.Span);

        if (_remaining <= 0 || buffer.IsEmpty)
            return 0;

        buffer = buffer[..(int)Math.Min(buffer.Length, _remaining)];
        Seek();
        return Advance(await _archive.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));
    }

    private void Seek()
    {
        if (_archive.Position != _position)
        {
            _archive.Position = _position;
        }
    }

    private int Advance(int read)
    {
        _position += read;
        _remaining -= read;
        return read;
    }
}
