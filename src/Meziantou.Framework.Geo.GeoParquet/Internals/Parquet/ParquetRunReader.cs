namespace Meziantou.Framework.Geo.Internals.Parquet;

/// <summary>
/// Reads the values of the RLE/bit-packing hybrid encoding (levels, dictionary indexes and booleans), or of the deprecated
/// BIT_PACKED encoding of the levels, one at a time: a run of a billion values takes a few bytes in the file, and no more here.
/// </summary>
internal sealed class ParquetRunReader
{
    private readonly ArraySegment<byte> _data;
    private readonly int _bitWidth;
    private readonly bool _isBigEndian;

    // The position after the current run
    private int _position;

    // The current run: the number of values left, and the repeated value or the position of the packed values
    private long _remaining;
    private bool _isPacked;
    private int _repeatedValue;
    private int _packedPosition;
    private long _packedBitOffset;

    /// <summary>Initializes a reader of the RLE/bit-packing hybrid encoding, without a length prefix.</summary>
    public ParquetRunReader(ArraySegment<byte> data, int bitWidth)
    {
        if (bitWidth is < 0 or > 32)
            throw new FormatException($"The bit width {bitWidth} of a column of the Parquet file is not valid.");

        _data = data;
        _bitWidth = bitWidth;
    }

    private ParquetRunReader(ArraySegment<byte> data, int bitWidth, int count)
        : this(data, bitWidth)
    {
        _isBigEndian = true;
        _isPacked = true;
        _remaining = count;
        _position = data.Count;
    }

    /// <summary>Creates a reader of the deprecated BIT_PACKED encoding of the levels: the bits from the most significant one.</summary>
    /// <param name="data">The data, which can continue after the values.</param>
    /// <param name="bitWidth">The number of bits of a value.</param>
    /// <param name="count">The number of values.</param>
    /// <param name="length">The number of bytes of the values.</param>
    public static ParquetRunReader CreateBitPacked(ArraySegment<byte> data, int bitWidth, int count, out int length)
    {
        var byteLength = (((long)count * bitWidth) + 7) / 8;
        if (byteLength > data.Count)
            throw ParquetEncodings.Truncated();

        length = (int)byteLength;
        return new ParquetRunReader(data[..length], bitWidth, count);
    }

    /// <summary>Creates a reader at the same position.</summary>
    public ParquetRunReader Clone() => (ParquetRunReader)MemberwiseClone();

    public int Read()
    {
        while (_remaining is 0)
        {
            ReadRunHeader();
        }

        _remaining--;
        return _isPacked ? ReadPackedValue() : _repeatedValue;
    }

    /// <summary>Moves past values.</summary>
    public void Skip(int count)
    {
        while (count > 0)
        {
            var length = GetRunLength(count);
            _packedBitOffset += _isPacked ? (long)length * _bitWidth : 0;
            _remaining -= length;
            count -= length;
        }
    }

    /// <summary>Moves past values, and returns how many of them are equal to a value.</summary>
    public int CountEqual(int count, int value)
    {
        var result = 0;
        while (count > 0)
        {
            var length = GetRunLength(count);
            if (_isPacked)
            {
                for (var i = 0; i < length; i++)
                {
                    result += ReadPackedValue() == value ? 1 : 0;
                }
            }
            else if (_repeatedValue == value)
            {
                result += length;
            }

            _remaining -= length;
            count -= length;
        }

        return result;
    }

    // The number of values of the current run, or of the next one, up to a maximum
    private int GetRunLength(int maxLength)
    {
        while (_remaining is 0)
        {
            ReadRunHeader();
        }

        return (int)Math.Min(maxLength, _remaining);
    }

    private int ReadPackedValue()
    {
        var bitOffset = _packedBitOffset;
        _packedBitOffset += _bitWidth;
        ReadOnlySpan<byte> packed = _data.AsSpan(_packedPosition);
        if (!_isBigEndian)
            return (int)ParquetEncodings.ReadBits(packed, bitOffset, _bitWidth);

        var value = 0;
        for (var bit = 0; bit < _bitWidth; bit++)
        {
            var index = bitOffset + bit;
            value = (value << 1) | ((packed[(int)(index >> 3)] >> (7 - (int)(index & 7))) & 1);
        }

        return value;
    }

    private void ReadRunHeader()
    {
        ReadOnlySpan<byte> data = _data;
        var header = ParquetEncodings.ReadVarint(data, ref _position);
        _isPacked = (header & 1) is not 0 && _bitWidth > 0;
        if (_isPacked)
        {
            // Groups of 8 bit-packed values, of bitWidth bytes each; the last group may be padded
            var groups = header >> 1;
            if (groups > (ulong)((data.Length - _position) / _bitWidth))
                throw ParquetEncodings.Truncated();

            _remaining = (long)groups * 8;
            _packedPosition = _position;
            _packedBitOffset = 0;
            _position += (int)groups * _bitWidth;
            return;
        }

        if ((header & 1) is not 0)
        {
            // The values of bit width 0 take no space, so the data does not limit the number of groups: they are a run of zeros
            _remaining = (long)Math.Min(header >> 1, long.MaxValue / 8) * 8;
            _repeatedValue = 0;
            return;
        }

        var byteWidth = (_bitWidth + 7) / 8;
        if (byteWidth > data.Length - _position)
            throw ParquetEncodings.Truncated();

        var value = 0;
        for (var i = 0; i < byteWidth; i++)
        {
            value |= data[_position + i] << (8 * i);
        }

        _position += byteWidth;
        if (_bitWidth < 32 && (uint)value >= 1u << _bitWidth)
            throw new FormatException("A repeated value of a page of the Parquet file does not fit in its bit width.");

        _remaining = (long)(header >> 1);
        _repeatedValue = value;
    }
}
