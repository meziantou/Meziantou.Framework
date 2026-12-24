using System.Buffers.Binary;

namespace Meziantou.Framework.Geo.Internals.Parquet;

/// <summary>The encodings of Parquet, and the integers they share: varints, and values packed on a number of bits.</summary>
internal static class ParquetEncodings
{
    public const int Plain = 0;
    public const int PlainDictionary = 2;
    public const int Rle = 3;
    public const int BitPacked = 4;
    public const int DeltaBinaryPacked = 5;
    public const int DeltaLengthByteArray = 6;
    public const int DeltaByteArray = 7;
    public const int RleDictionary = 8;
    public const int ByteStreamSplit = 9;

    /// <summary>Gets the number of bits of the values from 0 to a maximum value, as the levels are encoded.</summary>
    public static int GetBitWidth(int maxValue) => maxValue is 0 ? 0 : 32 - int.LeadingZeroCount(maxValue);

    /// <summary>Reads a value of up to 64 bits, packed from the least significant bit.</summary>
    public static ulong ReadBits(ReadOnlySpan<byte> data, long bitOffset, int bitWidth)
    {
        if (bitWidth is 0)
            return 0;

        var start = (int)(bitOffset >> 3);
        var shift = (int)(bitOffset & 7);
        var byteCount = (shift + bitWidth + 7) / 8;
        if (start + byteCount > data.Length)
            throw Truncated();

        ulong low = 0;
        if (data.Length - start >= sizeof(ulong))
        {
            low = BinaryPrimitives.ReadUInt64LittleEndian(data[start..]);
        }
        else
        {
            for (var i = 0; i < byteCount; i++)
            {
                low |= (ulong)data[start + i] << (8 * i);
            }
        }

        var result = low >> shift;
        if (byteCount > 8)
        {
            result |= (ulong)data[start + 8] << (64 - shift);
        }

        return bitWidth is 64 ? result : result & ((1UL << bitWidth) - 1);
    }

    /// <summary>Reads the 4-byte length prefix of levels or booleans encoded with RLE, and returns the encoded data.</summary>
    public static ArraySegment<byte> ReadLengthPrefixed(ArraySegment<byte> data, out int length)
    {
        if (data.Count < 4)
            throw Truncated();

        var size = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (size < 0 || size > data.Count - 4)
            throw Truncated();

        length = 4 + size;
        return data.Slice(4, size);
    }

    public static ulong ReadVarint(ReadOnlySpan<byte> data, ref int position)
    {
        ulong result = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (position >= data.Length)
                throw Truncated();

            var b = data[position++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) is 0)
                return result;
        }

        throw new FormatException("An integer of a page of the Parquet file is too long.");
    }

    public static long ReadZigZag(ReadOnlySpan<byte> data, ref int position)
    {
        var value = ReadVarint(data, ref position);
        return (long)(value >> 1) ^ -(long)(value & 1);
    }

    public static FormatException Truncated() => new("A page of the Parquet file is truncated.");
}
