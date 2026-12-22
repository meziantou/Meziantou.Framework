using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Compression.Internals.IO;

/// <summary>
/// The base of the decoders that keep their state when the input ends in the middle of the data: the input is read, with a
/// synchronous or an asynchronous read, only when the decoder cannot return a byte without it. The data that are already
/// decoded thus never wait for a connection that stays open, and are returned before the error of the data that follow them.
/// </summary>
internal abstract class ResumableDecoderStream : ReadOnlyStreamBase
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Disposed unless the stream stays open")]
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private bool _disposed;

    protected ResumableDecoderStream(Stream stream, int bufferSize, bool leaveOpen)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        Input = new DecoderInputBuffer(stream, bufferSize);
    }

    protected DecoderInputBuffer Input { get; }

    /// <summary>Decodes the buffered input until some output is available.</summary>
    /// <param name="buffer">The buffer to fill, which is not empty.</param>
    /// <param name="written">The number of bytes written: 0 at the end of the data.</param>
    /// <returns><see langword="false"/> when no byte can be returned without more input. The decoder is then called again after bytes are added to the input, or after its end is reached.</returns>
    protected abstract bool TryDecode(Span<byte> buffer, out int written);

    protected sealed override int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        int written;
        while (!TryDecode(buffer, out written))
        {
            Input.Fill();
        }

        return written;
    }

    protected sealed override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        int written;
        while (!TryDecode(buffer.Span, out written))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Input.FillAsync(cancellationToken).ConfigureAwait(false);
        }

        return written;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            Release();
            Input.Dispose();
            if (!_leaveOpen)
            {
                _stream.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    /// <summary>Releases the buffers of the decoder. It is not called while the decoder decodes; a pending read of the input does not use them.</summary>
    protected virtual void Release()
    {
    }
}
