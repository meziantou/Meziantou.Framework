using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Compression.Internals.IO;

/// <summary>A read-only view of a stream that does not dispose it.</summary>
internal sealed class NonClosingStream : ReadOnlyStreamBase
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The view does not own the stream")]
    private readonly Stream _inner;
    private bool _disposed;

    public NonClosingStream(Stream inner)
    {
        _inner = inner;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _inner.Read(buffer);
    }

    protected override ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _inner.ReadAsync(buffer, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        _disposed = true;
        base.Dispose(disposing);
    }
}
