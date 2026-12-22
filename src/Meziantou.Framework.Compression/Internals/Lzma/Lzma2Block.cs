using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>A block of the data that <see cref="Lzma2BlockCompressor"/> compresses, and the result.</summary>
internal sealed class Lzma2Block : IDisposable
{
    /// <summary>Gets or sets the data of the block.</summary>
    public SegmentedBuffer Input { get; set; } = new();

    /// <summary>Gets the LZMA2 chunks of the block, without the end of the stream.</summary>
    public SegmentedBuffer Output { get; } = new();

    /// <summary>Gets the number of bytes of data of the block. <see cref="Input"/> is released once it is compressed.</summary>
    public long UncompressedLength { get; set; }

    /// <summary>Gets the XZ check of the data.</summary>
    public byte[] Check { get; set; } = [];

    /// <summary>Gets or sets the error of the compression.</summary>
    public ExceptionDispatchInfo? Exception { get; set; }

    /// <summary>Gets or sets a value indicating whether the block is compressed, or failed.</summary>
    public bool IsCompleted { get; set; }

    public void Dispose()
    {
        Input.Dispose();
        Output.Dispose();
    }
}
