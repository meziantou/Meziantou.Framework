#if NET11_0_OR_GREATER
using System.Buffers;
using System.IO.Compression;
using System.Runtime.Versioning;

namespace Meziantou.Framework.Compression.Internals.Zstandard;

/// <summary>Decodes the frames with the decoder of the runtime (libzstd), which writes the content to the buffer of the caller.</summary>
[UnsupportedOSPlatform("browser")]
internal sealed class RuntimeZstandardFrameDecoder : ZstandardFrameDecoder
{
    // The largest window of libzstd: the stream checks the memory limit before
    private static readonly int MaxWindowLog2 = Environment.Is64BitProcess ? 31 : 30;

    private readonly ZstandardDecoder _decoder = new(MaxWindowLog2);
    private ReadOnlyMemory<byte> _data;
    private bool _hasOutput;

    public override void BeginFrame(in ZstdDecoder.FrameHeader header, ReadOnlyMemory<byte> data)
    {
        _decoder.Reset();
        _data = data;
        _hasOutput = true;
    }

    public override void DecodeBlock(int blockHeader, ReadOnlyMemory<byte> data)
    {
        _data = data;
        _hasOutput = true;
    }

    public override void VerifyChecksum(ReadOnlyMemory<byte> data)
    {
        _data = data;
        _hasOutput = true;
    }

    public override int Read(Span<byte> buffer)
    {
        if (!_hasOutput)
            return 0;

        OperationStatus status;
        int consumed;
        int written;
        try
        {
            status = _decoder.Decompress(_data.Span, buffer, out consumed, out written);
        }
        catch (IOException ex)
        {
            throw new InvalidDataException("The Zstandard data need a window that is too large.", ex);
        }

        // The content of a block is returned before the last bytes of its data are read only when the buffer is full
        _data = _data[consumed..];
        if (status is OperationStatus.InvalidData || (status is not OperationStatus.DestinationTooSmall && !_data.IsEmpty))
            throw ZstdDecoder.Corrupt("the decoder of the runtime rejects a frame.");

        _hasOutput = status is OperationStatus.DestinationTooSmall;
        return written;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _decoder.Dispose();
        }

        base.Dispose(disposing);
    }
}
#endif
