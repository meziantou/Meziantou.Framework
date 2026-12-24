namespace Meziantou.Framework.Geo.Internals.Parquet;

/// <summary>
/// Reads the integers of the DELTA_BINARY_PACKED encoding one at a time: the first value, then blocks of miniblocks of
/// bit-packed differences with the previous value.
/// </summary>
internal sealed class ParquetDeltaReader
{
    private readonly ArraySegment<byte> _data;
    private readonly int _miniblockCount;
    private readonly int _valuesPerMiniblock;
    private readonly int _firstBlockPosition;

    // The position after the current miniblock
    private int _position;
    private int _read;
    private long _value;

    // The current block
    private long _minDelta;
    private int _bitWidthsPosition;
    private int _nextMiniblock;

    // The current miniblock
    private int _bitWidth;
    private int _packedPosition;
    private int _indexInMiniblock;

    /// <summary>Initializes a new instance of the <see cref="ParquetDeltaReader"/> class.</summary>
    /// <param name="data">The data, which can continue after the values.</param>
    /// <param name="maxCount">The number of values of the page: the header cannot declare more.</param>
    public ParquetDeltaReader(ArraySegment<byte> data, int maxCount)
    {
        ReadOnlySpan<byte> span = data;
        var position = 0;
        var blockSize = ParquetEncodings.ReadVarint(span, ref position);
        var miniblockCount = ParquetEncodings.ReadVarint(span, ref position);
        var totalCount = ParquetEncodings.ReadVarint(span, ref position);
        var firstValue = ParquetEncodings.ReadZigZag(span, ref position);
        if (blockSize is 0 || blockSize % 128 is not 0 || miniblockCount is 0 || blockSize % miniblockCount is not 0 || (blockSize / miniblockCount) % 32 is not 0 || blockSize > int.MaxValue)
            throw new FormatException("The header of a DELTA_BINARY_PACKED page of the Parquet file is not valid.");

        if (totalCount > (ulong)maxCount)
            throw new FormatException("A DELTA_BINARY_PACKED page of the Parquet file has more values than its header declares.");

        _data = data;
        _miniblockCount = (int)miniblockCount;
        _valuesPerMiniblock = (int)(blockSize / miniblockCount);
        _firstBlockPosition = position;
        _position = position;
        _value = firstValue;

        // The first value reads the first block
        _nextMiniblock = _miniblockCount;
        _indexInMiniblock = _valuesPerMiniblock;
        Count = (int)totalCount;
    }

    /// <summary>Gets the number of values.</summary>
    public int Count { get; }

    /// <summary>Gets the number of bytes of the encoded values: the headers of the blocks are read, not the values.</summary>
    public int GetEncodedLength()
    {
        var reader = (ParquetDeltaReader)MemberwiseClone();
        reader._position = _firstBlockPosition;
        reader._nextMiniblock = _miniblockCount;
        for (var count = 1L; count < Count; count += _valuesPerMiniblock)
        {
            reader.MoveToNextMiniblock();
        }

        return reader._position;
    }

    public long Read()
    {
        if (_read >= Count)
            throw ParquetEncodings.Truncated();

        if (_read++ is 0)
            return _value;

        if (_indexInMiniblock == _valuesPerMiniblock)
        {
            MoveToNextMiniblock();
        }

        var delta = ParquetEncodings.ReadBits(_data.AsSpan(_packedPosition, _position - _packedPosition), (long)_indexInMiniblock++ * _bitWidth, _bitWidth);
        _value = unchecked(_value + _minDelta + (long)delta);
        return _value;
    }

    private void MoveToNextMiniblock()
    {
        ReadOnlySpan<byte> data = _data;
        if (_nextMiniblock == _miniblockCount)
        {
            _minDelta = ParquetEncodings.ReadZigZag(data, ref _position);
            if (_miniblockCount > data.Length - _position)
                throw ParquetEncodings.Truncated();

            _bitWidthsPosition = _position;
            _position += _miniblockCount;
            _nextMiniblock = 0;
        }

        _bitWidth = data[_bitWidthsPosition + _nextMiniblock++];
        if (_bitWidth > 64)
            throw new FormatException("A bit width of a DELTA_BINARY_PACKED page of the Parquet file is not valid.");

        var byteLength = (long)_valuesPerMiniblock / 8 * _bitWidth;
        if (byteLength > data.Length - _position)
            throw ParquetEncodings.Truncated();

        _packedPosition = _position;
        _position += (int)byteLength;
        _indexInMiniblock = 0;
    }
}
