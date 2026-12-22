using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Ppmd;

/// <summary>
/// Encodes the 7z PPMd coder (03 04 01): the PPMd var.H model with the 7z range coder, without an end marker, as 7-Zip does.
/// Disposing the stream flushes the range encoder.
/// </summary>
internal sealed class Ppmd7EncoderStream : WriteOnlyStreamBase
{
    private static readonly byte[] DefaultOrders = [3, 4, 4, 5, 5, 6, 8, 16, 24, 32];

    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private readonly Ppmd7Model _model;
    private Ppmd7zRangeEncoder _rangeEncoder;
    private bool _failed;
    private bool _disposed;

    /// <param name="output">The stream the packed data is written to.</param>
    /// <param name="order">The model order, from 2 to 64.</param>
    /// <param name="memorySize">The size of the model memory in bytes.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="output"/> open when the stream is disposed.</param>
    /// <param name="memoryPool">The pool that gives the memory of the model, to reuse the one of another stream.</param>
    public Ppmd7EncoderStream(Stream output, int order, uint memorySize, bool leaveOpen, PpmdMemoryPool? memoryPool = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfLessThan(order, Ppmd7Model.MinOrder);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(order, Ppmd7Model.MaxOrder);
        ArgumentOutOfRangeException.ThrowIfLessThan(memorySize, Ppmd7Model.MinMemorySize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(memorySize, Ppmd7Model.MaxMemorySize);

        _output = output;
        _leaveOpen = leaveOpen;
        _model = new Ppmd7Model(memorySize, memoryPool);
        _model.Init(order);
        _rangeEncoder.Initialize(output, new byte[16384]);
    }

    /// <summary>
    /// Gets the order and the memory size 7-Zip uses for a compression level (0 to 9, -1 for the default level 5): the memory
    /// size is 2^(level + 19) bytes (16 MiB at level 5) and the orders are 3, 4, 4, 5, 5, 6, 8, 16, 24 and 32. When the length
    /// of the data is known, the memory size is reduced, as 7-Zip does, to the smallest power of two, from 64 KiB, that is at
    /// least 16 times the length.
    /// </summary>
    public static (int Order, uint MemorySize) GetDefaultParameters(int level, long knownLength = -1)
    {
        if (level < 0)
        {
            level = 5;
        }
        else if (level > 9)
        {
            level = 9;
        }

        var memorySize = 1u << (level + 19);
        return (DefaultOrders[level], knownLength >= 0 ? ReduceMemorySize(memorySize, knownLength) : memorySize);
    }

    /// <summary>Reduces a memory size to the smallest power of two, from 64 KiB, that is at least 16 times the length of the data, as 7-Zip.</summary>
    internal static uint ReduceMemorySize(uint memorySize, long dataLength)
    {
        for (var i = 16; i < 32; i++)
        {
            var size = 1u << i;
            if (size >= memorySize)
                break;

            if (dataLength <= size / 16)
                return size;
        }

        return memorySize;
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ThrowIfNotUsable();
        var model = _model;

        // The data miss a part of the input when the output throws
        _failed = true;
        foreach (var value in buffer)
        {
            model.EncodeSymbol(ref _rangeEncoder, value);
        }

        _failed = false;
    }

    /// <summary>Writes the bytes the range encoder completed to the output stream. The last bytes are written when the stream is disposed.</summary>
    public override void Flush()
    {
        ThrowIfNotUsable();
        _failed = true;
        _rangeEncoder.FlushBuffer();
        _failed = false;
        _output.Flush();
    }

    private void ThrowIfNotUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_failed)
            throw new IOException("A previous write to the stream failed: the compressed data are incomplete.");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try
            {
                // After a failed write, the end of the data would make them look valid
                if (!_failed)
                {
                    _rangeEncoder.FlushData();
                    _rangeEncoder.FlushBuffer();
                    _output.Flush();
                }
            }
            finally
            {
                _model.ReleaseMemory();
                if (!_leaveOpen)
                {
                    _output.Dispose();
                }
            }
        }

        base.Dispose(disposing);
    }
}
