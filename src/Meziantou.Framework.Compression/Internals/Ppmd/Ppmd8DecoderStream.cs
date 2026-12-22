namespace Meziantou.Framework.Compression.Internals.Ppmd;

/// <summary>
/// Decodes zip method 98: PPMd var.I rev. 1 with the restore methods 0 (restart) and 1 (cut off). The 2-byte header of the
/// zip data (order, memory size and restore method) is parsed by the caller.
/// </summary>
internal sealed class Ppmd8DecoderStream : PpmdDecoderStreamBase
{
    private readonly int _order;
    private readonly uint _memorySize;
    private readonly int _restoreMethod;
    private readonly PpmdMemoryPool? _memoryPool;
    private Ppmd8Model? _model;

    /// <param name="input">The compressed data, after the 2-byte header.</param>
    /// <param name="order">The model order, from 2 to 16.</param>
    /// <param name="memorySize">The size of the model memory in bytes.</param>
    /// <param name="restoreMethod">0 to restart the model when its memory is full, 1 to cut it off.</param>
    /// <param name="outputLength">The number of bytes to decode, or -1 to decode up to the end marker.</param>
    /// <param name="maxMemoryUsage">The maximum memory size the decoder accepts.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="input"/> open when the stream is disposed.</param>
    /// <param name="memoryPool">The pool that gives the memory of the model, to reuse the one of another stream.</param>
    /// <exception cref="InvalidDataException">
    /// The order, the memory size or the restore method is not valid, or the memory size exceeds <paramref name="maxMemoryUsage"/>.
    /// </exception>
    public Ppmd8DecoderStream(Stream input, int order, uint memorySize, int restoreMethod, long outputLength, long maxMemoryUsage, bool leaveOpen, PpmdMemoryPool? memoryPool = null)
        : base(input, outputLength, leaveOpen)
    {
        Ppmd8Model.ValidateParameters(order, memorySize, restoreMethod, maxMemoryUsage);

        _order = order;
        _memorySize = memorySize;
        _restoreMethod = restoreMethod;
        _memoryPool = memoryPool;
    }

    protected override int ExtraBytes => _model!.ExtraBytes;

    protected override bool Initialize(PpmdByteSource source)
    {
        _model = new Ppmd8Model(_memorySize, _memoryPool);
        if (!_model.InitRangeDecoder(source))
            return false;

        _model.Init(_order, _restoreMethod);
        return true;
    }

    protected override int DecodeSymbols(Span<byte> buffer, out int symbol)
    {
        var model = _model!;
        symbol = 0;
        for (var i = 0; i < buffer.Length; i++)
        {
            symbol = model.DecodeSymbol();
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
