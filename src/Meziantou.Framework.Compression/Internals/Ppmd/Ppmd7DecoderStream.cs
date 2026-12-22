namespace Meziantou.Framework.Compression.Internals.Ppmd;

/// <summary>
/// Decodes the 7z PPMd coder (03 04 01): the PPMd var.H model with the 7z range coder. The 7z properties (5 bytes: the order,
/// then the memory size as a little-endian UInt32) are parsed by the caller.
/// </summary>
internal sealed class Ppmd7DecoderStream : PpmdDecoderStreamBase
{
    private readonly int _order;
    private readonly uint _memorySize;
    private readonly PpmdMemoryPool? _memoryPool;
    private Ppmd7Model? _model;
    private Ppmd7zRangeDecoder _rangeDecoder;

    /// <param name="input">The packed stream.</param>
    /// <param name="order">The model order, from 2 to 64.</param>
    /// <param name="memorySize">The size of the model memory in bytes.</param>
    /// <param name="outputLength">The number of bytes to decode, or -1 to decode up to the end marker.</param>
    /// <param name="maxMemoryUsage">The maximum memory size the decoder accepts.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="input"/> open when the stream is disposed.</param>
    /// <param name="memoryPool">The pool that gives the memory of the model, to reuse the one of another stream.</param>
    /// <exception cref="InvalidDataException">The order or the memory size is not valid, or the memory size exceeds <paramref name="maxMemoryUsage"/>.</exception>
    public Ppmd7DecoderStream(Stream input, int order, uint memorySize, long outputLength, long maxMemoryUsage, bool leaveOpen, PpmdMemoryPool? memoryPool = null)
        : base(input, outputLength, leaveOpen)
    {
        Ppmd7Model.ValidateParameters(order, memorySize, maxMemoryUsage);

        _order = order;
        _memorySize = memorySize;
        _memoryPool = memoryPool;
    }

    protected override int ExtraBytes => _rangeDecoder.ExtraBytes;

    protected override bool Initialize(PpmdByteSource source)
    {
        if (!_rangeDecoder.Initialize(source))
            return false;

        _model = new Ppmd7Model(_memorySize, _memoryPool);
        _model.Init(_order);
        return true;
    }

    protected override int DecodeSymbols(Span<byte> buffer, out int symbol)
    {
        var model = _model!;
        symbol = 0;
        for (var i = 0; i < buffer.Length; i++)
        {
            symbol = model.DecodeSymbol(ref _rangeDecoder);
            if (symbol < 0)
                return i;

            buffer[i] = (byte)symbol;
        }

        return buffer.Length;
    }

    protected override void ReleaseModel()
    {
        _model?.ReleaseMemory();
        _model = null;
    }
}
