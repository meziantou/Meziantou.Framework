using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>Encodes an LZMA2 stream on the calling thread, as one block. Disposing the stream encodes the rest of the input and writes the end of the stream.</summary>
internal sealed class Lzma2EncoderStream : WriteOnlyStreamBase
{
    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private readonly Lzma2ChunkEncoder _encoder;
    private bool _disposed;

    /// <param name="output">The stream that receives the compressed data.</param>
    /// <param name="settings">The settings of the encoder: LZMA2 requires lc + lp &lt;= 4.</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="output"/> open when the stream is disposed.</param>
    public Lzma2EncoderStream(Stream output, LzmaEncoderSettings settings, bool leaveOpen)
    {
        _encoder = new Lzma2ChunkEncoder(output, settings);
        _output = output;
        _leaveOpen = leaveOpen;
        DictionaryProperty = LzmaConstants.GetLzma2DictionaryProperty((uint)settings.DictionarySize);
    }

    /// <summary>Gets the LZMA2 dictionary property (the byte of the properties of the XZ and 7z LZMA2 filters).</summary>
    public byte DictionaryProperty { get; }

    /// <summary>Gets the number of compressed bytes written to the output.</summary>
    internal long CompressedLength { get; private set; }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _encoder.Write(buffer);
    }

    /// <summary>Encodes the buffered input and ends the current chunk, so that the data written so far can be decoded.</summary>
    public void FlushChunk()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _encoder.FlushChunk();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try
            {
                _encoder.Finish();
                _output.WriteByte(0);
                CompressedLength = _encoder.CompressedLength + 1;
                _output.Flush();
            }
            finally
            {
                _encoder.Dispose();
                if (!_leaveOpen)
                {
                    _output.Dispose();
                }
            }
        }

        base.Dispose(disposing);
    }
}
