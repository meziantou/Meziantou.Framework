using System.Buffers.Binary;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>Reads the bits of codewords, most significant bit first: the counterpart of <see cref="BitBuffer"/>.</summary>
internal ref struct BitReader
{
    private readonly ReadOnlySpan<byte> _data;
    private readonly int _bitCount;

    public BitReader(ReadOnlySpan<byte> data, int bitCount)
    {
        _data = data;
        _bitCount = bitCount;
    }

    public int Position { get; private set; }

    public readonly int Remaining => _bitCount - Position;

    /// <summary>Reads <paramref name="count"/> bits (at most 31), or returns -1 when fewer bits remain.</summary>
    public int Read(int count)
    {
        if (count > Remaining)
            return -1;

        var value = Peek(count);
        Position += count;
        return value;
    }

    /// <summary>Reads whole bytes, which must remain.</summary>
    public void Read(Span<byte> bytes)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes.Length * 8, Remaining, nameof(bytes));
        var data = _data[(Position >> 3)..];
        var offset = Position & 7;
        Position += bytes.Length * 8;
        if (offset is 0)
        {
            data[..bytes.Length].CopyTo(bytes);
            return;
        }

        // The bits end in the byte that follows
        for (; bytes.Length >= sizeof(ulong); bytes = bytes[sizeof(ulong)..])
        {
            BinaryPrimitives.WriteUInt64BigEndian(bytes, (BinaryPrimitives.ReadUInt64BigEndian(data) << offset) | ((ulong)data[sizeof(ulong)] >> (8 - offset)));
            data = data[sizeof(ulong)..];
        }

        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)((data[i] << offset) | (data[i + 1] >> (8 - offset)));
        }
    }

    /// <summary>Reads up to <paramref name="count"/> bits without moving, padded with zeros past the end.</summary>
    public readonly int Peek(int count)
    {
        if (count is 0)
            return 0;

        // At least 57 bits of the 8 bytes follow the position
        var data = _data[Math.Min(Position >> 3, _data.Length)..];
        var window = 0UL;
        if (data.Length >= sizeof(ulong))
        {
            window = BinaryPrimitives.ReadUInt64BigEndian(data);
        }
        else
        {
            for (var i = 0; i < data.Length; i++)
            {
                window |= (ulong)data[i] << (56 - (8 * i));
            }
        }

        var value = (int)((window << (Position & 7)) >> (64 - count));
        var padding = count - Remaining;
        return padding <= 0 ? value : padding >= count ? 0 : (value >> padding) << padding;
    }
}
