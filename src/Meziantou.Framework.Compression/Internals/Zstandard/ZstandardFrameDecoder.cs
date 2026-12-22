namespace Meziantou.Framework.Compression.Internals.Zstandard;

/// <summary>
/// Decodes the frames that <see cref="ZstandardDecoderStream"/> finds in its input. The data given to a method stay valid
/// until <see cref="Read"/> returns 0, which the stream waits for before it calls another method.
/// </summary>
internal abstract class ZstandardFrameDecoder : IDisposable
{
    /// <summary>Starts a frame.</summary>
    /// <param name="header">The header of the frame.</param>
    /// <param name="data">The magic number and the header.</param>
    public abstract void BeginFrame(in ZstdDecoder.FrameHeader header, ReadOnlyMemory<byte> data);

    /// <summary>Decodes a block, whose header was checked.</summary>
    /// <param name="blockHeader">The header of the block.</param>
    /// <param name="data">The header and the content of the block.</param>
    public abstract void DecodeBlock(int blockHeader, ReadOnlyMemory<byte> data);

    /// <summary>Checks the checksum that follows the last block of a frame.</summary>
    public abstract void VerifyChecksum(ReadOnlyMemory<byte> data);

    /// <summary>Reads the content that is decoded. Returns 0 when there is no more until the next block.</summary>
    public abstract int Read(Span<byte> buffer);

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }
}
