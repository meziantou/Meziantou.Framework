using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Deflate;

/// <summary>Encodes raw Deflate or Deflate64 data with <see cref="OptimalDeflateEncoder"/>. The data ends when the encoder is disposed.</summary>
internal sealed class DeflateEncoderStream : WriteOnlyStreamBase
{
    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private readonly OptimalDeflateEncoder _encoder;
    private bool _disposed;

    /// <param name="output">The stream the compressed data are written to.</param>
    /// <param name="settings">The parameters of the encoder.</param>
    /// <param name="leaveOpen">Whether <paramref name="output"/> stays open when the encoder is disposed.</param>
    /// <param name="deflate64">Whether to encode Deflate64 data, which a Deflate decoder cannot read.</param>
    public DeflateEncoderStream(Stream output, DeflateEncoderSettings settings, bool leaveOpen, bool deflate64 = false)
    {
        _output = output;
        _leaveOpen = leaveOpen;
        _encoder = new OptimalDeflateEncoder(settings, deflate64);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _encoder.Write(buffer, _output);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try
            {
                _encoder.Finish(_output);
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

        _disposed = true;
        base.Dispose(disposing);
    }
}
