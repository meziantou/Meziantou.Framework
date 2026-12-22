namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>Decodes .lzma data: the header is read by the first read.</summary>
internal sealed class LzmaAloneReader : LzmaInputDecoderStream
{
    private readonly long _maxMemoryUsage;
    private readonly bool _throwOnTrailingData;
    private LzmaDecoderStream? _decoder;
    private bool _disposed;

    /// <param name="input">The .lzma data.</param>
    /// <param name="maxMemoryUsage">The number of bytes the decoder may allocate for its window.</param>
    /// <param name="throwOnTrailingData">Whether the input must end after the LZMA data.</param>
    public LzmaAloneReader(LzmaInputBuffer input, long maxMemoryUsage, bool throwOnTrailingData)
        : base(input)
    {
        _maxMemoryUsage = maxMemoryUsage;
        _throwOnTrailingData = throwOnTrailingData;
    }

    internal override int Decode(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        if (_decoder is null)
        {
            if (!Input.IsBuffered(LzmaAloneFormat.HeaderSize))
                return NeedsInput;

            _decoder = LzmaAloneFormat.CreateDecoder(Input, _maxMemoryUsage);
        }

        var read = _decoder.Decode(buffer);
        if (read == 0 && _throwOnTrailingData)
        {
            if (!_decoder.TryReadEndMarker() || !Input.IsBuffered(1))
                return NeedsInput;

            if (Input.Available > 0)
                throw new InvalidDataException("The .lzma data is followed by other data.");
        }

        return read;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _decoder?.Dispose();
        }

        base.Dispose(disposing);
    }
}
