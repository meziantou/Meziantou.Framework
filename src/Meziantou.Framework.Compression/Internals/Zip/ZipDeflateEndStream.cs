using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.Deflate64;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zip;

/// <summary>
/// The deflate or Deflate64 data of a streamed entry of the forward-only reader: when the data end, the bytes the decoder
/// read after them go back to the input, which is then at the data descriptor. The reader owns the decoder, which it uses for
/// several entries: disposing the stream of an entry does not dispose it, as the reader decodes the rest of the data to find
/// the descriptor.
/// </summary>
internal sealed class ZipDeflateEndStream : ReadOnlyStreamBase
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The reader owns the input")]
    private readonly PushbackStream _input;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The reader owns the decoder")]
    private readonly Deflate64DecoderStream _decoder;
    private bool _ended;

    /// <param name="input">The input of the decoder, at the start of the data.</param>
    /// <param name="decoder">The decoder.</param>
    public ZipDeflateEndStream(PushbackStream input, Deflate64DecoderStream decoder)
    {
        _input = input;
        _decoder = decoder;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        if (_ended || buffer.IsEmpty)
            return 0;

        var read = _decoder.Read(buffer);
        if (read is 0)
        {
            End();
        }

        return read;
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (_ended || buffer.IsEmpty)
            return 0;

        var read = await _decoder.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (read is 0)
        {
            End();
        }

        return read;
    }

    private void End()
    {
        if (!_decoder.IsCompleted)
            throw new InvalidDataException("The deflate data of the zip entry are truncated.");

        _ended = true;
        _input.Unread(_decoder.GetUnconsumedInput().Span);
    }
}
