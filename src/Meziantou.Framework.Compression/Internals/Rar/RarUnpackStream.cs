using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>The decoded content of a compressed entry. At the end of the content, the decoder finishes the file so that the next file of a solid stream can follow.</summary>
internal sealed class RarUnpackStream : ReadOnlyStreamBase
{
    private const int DrainBufferSize = 81920;

    private readonly RarUnpacker _unpacker;
    private readonly Stream _packed;
    private bool _disposed;
    private bool _isReading;

    public RarUnpackStream(RarUnpacker unpacker, Stream packed)
    {
        _unpacker = unpacker;
        _packed = packed;
    }

    /// <summary>Gets a value indicating whether the content was read to its end.</summary>
    public bool IsCompleted { get; private set; }

    public RarUnpacker Unpacker => _unpacker;

    /// <summary>
    /// Gets a value indicating whether <see cref="Unpacker"/> can start to decode another file: the stream is disposed, and
    /// no asynchronous read that started before still uses the decoder.
    /// </summary>
    public bool CanReuseUnpacker => _disposed && !_isReading;

    protected override int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty || IsCompleted)
            return 0;

        var read = _unpacker.Read(buffer);
        if (read is 0)
        {
            _unpacker.FinishFile();
            IsCompleted = true;
        }

        return read;
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_isReading)
            throw new InvalidOperationException("Another read of the stream is pending.");

        if (buffer.IsEmpty || IsCompleted)
            return 0;

        _isReading = true;
        try
        {
            var read = await _unpacker.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read is 0)
            {
                await _unpacker.FinishFileAsync(cancellationToken).ConfigureAwait(false);
                IsCompleted = true;
            }

            return read;
        }
        finally
        {
            _isReading = false;
        }
    }

    /// <summary>Reads the rest of the content and discards it.</summary>
    public void Drain()
    {
        var buffer = new byte[DrainBufferSize];
        while (Read(buffer) > 0)
        {
        }
    }

    /// <summary>Reads the rest of the content asynchronously and discards it.</summary>
    public async ValueTask DrainAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[DrainBufferSize];
        while (await ReadAsync(buffer, cancellationToken).ConfigureAwait(false) > 0)
        {
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _packed.Dispose();
        }

        base.Dispose(disposing);
    }
}
