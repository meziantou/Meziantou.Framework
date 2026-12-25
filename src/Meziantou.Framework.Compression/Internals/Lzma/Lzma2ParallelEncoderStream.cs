using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Encodes an LZMA2 stream of independent blocks on several threads (see <see cref="Lzma2BlockCompressor"/>). Disposing the
/// stream encodes the rest of the input and writes the end of the stream.
/// </summary>
internal sealed class Lzma2ParallelEncoderStream : WriteOnlyStreamBase
{
    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private readonly Lzma2BlockCompressor _compressor;
    private bool _disposed;

    public Lzma2ParallelEncoderStream(Stream output, LzmaEncoderSettings settings, long blockSize, int maxDegreeOfParallelism, bool leaveOpen, int minMatchFinderThreadLength = Lzma2BlockCompressor.DefaultMinMatchFinderThreadLength, long? maxInputLength = null)
    {
        _output = output;
        _leaveOpen = leaveOpen;
        _compressor = new Lzma2BlockCompressor(settings, blockSize, maxDegreeOfParallelism, checkType: 0, block => block.Output.WriteTo(_output), minMatchFinderThreadLength, maxInputLength: maxInputLength);
        DictionaryProperty = LzmaConstants.GetLzma2DictionaryProperty((uint)settings.DictionarySize);
    }

    /// <summary>Gets the LZMA2 dictionary property.</summary>
    public byte DictionaryProperty { get; }

    /// <summary>Gets the size of the blocks that 7-Zip uses for a dictionary size: 4 times the dictionary, from 1 MiB to 256 MiB, and at least the dictionary.</summary>
    public static long GetDefaultBlockSize(int dictionarySize)
    {
        const long MinSize = 1 << 20;
        const long MaxSize = 1 << 28;
        var blockSize = Math.Max(Math.Clamp((long)dictionarySize * 4, MinSize, MaxSize), dictionarySize);
        return (blockSize + MinSize - 1) & ~(MinSize - 1);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _compressor.Write(buffer);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try
            {
                _compressor.Flush();
                _output.WriteByte(0);
                _output.Flush();
            }
            finally
            {
                _compressor.Dispose();
                if (!_leaveOpen)
                {
                    _output.Dispose();
                }
            }
        }

        base.Dispose(disposing);
    }
}
