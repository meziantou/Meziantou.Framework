using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>Reads at most a given number of bytes of a stream, and disposes it.</summary>
internal sealed class SevenZipLimitedStream : ReadOnlyStreamBase
{
    private readonly Stream _inner;
    private long _remaining;

    public SevenZipLimitedStream(Stream inner, long length)
    {
        _inner = inner;
        _remaining = length;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        if (_remaining <= 0 || buffer.IsEmpty)
            return 0;

        var read = _inner.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]);
        _remaining -= read;
        return read;
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (_remaining <= 0 || buffer.IsEmpty)
            return 0;

        var read = await _inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining)], cancellationToken).ConfigureAwait(false);
        _remaining -= read;
        return read;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
