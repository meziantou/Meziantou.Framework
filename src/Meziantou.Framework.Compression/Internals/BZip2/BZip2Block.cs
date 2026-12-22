using System.Buffers;
using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Compression.Internals.BZip2;

/// <summary>A block of the input, after its first run-length encoding, and its compressed data.</summary>
internal sealed class BZip2Block : IDisposable
{
    public BZip2Block(int size)
    {
        // The rented array can be longer than the block
        Data = ArrayPool<byte>.Shared.Rent(size);
    }

    public byte[] Data { get; private set; }

    public int Length { get; set; }

    /// <summary>Gets or sets the CRC of the bytes the block decompresses to.</summary>
    public uint Crc { get; set; }

    /// <summary>Gets the compressed data: one block, or several ones when they are smaller.</summary>
    public BZip2BitWriter Output { get; } = new();

    /// <summary>Gets the CRC of each block of <see cref="Output"/>.</summary>
    public List<uint> OutputCrcs { get; } = [];

    /// <summary>Gets or sets a value indicating whether the block is compressed, or failed with <see cref="Exception"/>.</summary>
    public bool IsCompleted { get; set; }

    public ExceptionDispatchInfo? Exception { get; set; }

    /// <summary>Prepares the block to be filled again.</summary>
    public void Reset()
    {
        Length = 0;
        Output.Clear();
        OutputCrcs.Clear();
        IsCompleted = false;
        Exception = null;
    }

    public void Dispose()
    {
        if (Data.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(Data);
            Data = [];
            Output.Release();
        }
    }
}
