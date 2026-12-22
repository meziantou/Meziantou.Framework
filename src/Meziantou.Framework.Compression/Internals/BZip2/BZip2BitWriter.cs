using System.Buffers;
using System.Buffers.Binary;

namespace Meziantou.Framework.Compression.Internals.BZip2;

/// <summary>Writes bits, most significant bit first, to a buffer that grows as needed.</summary>
internal sealed class BZip2BitWriter
{
    private byte[] _buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
    private int _length;
    private ulong _bits;
    private int _bitCount;

    public void Write(int count, uint value)
    {
        _bits = (_bits << count) | (value & ((1UL << count) - 1));
        _bitCount += count;
        if (_bitCount >= 32)
        {
            FlushBits();
        }
    }

    private void FlushBits()
    {
        if (_length + 8 > _buffer.Length)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(_buffer.Length * 2);
            _buffer.AsSpan(0, _length).CopyTo(buffer);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = buffer;
        }

        while (_bitCount >= 8)
        {
            _bitCount -= 8;
            _buffer[_length++] = (byte)(_bits >> _bitCount);
        }
    }

    /// <summary>Gets the state of the writer, to go back to it with <see cref="Restore"/> before the next call to <see cref="WriteTo"/>.</summary>
    public (int Length, ulong Bits, int BitCount) Save() => (_length, _bits, _bitCount);

    /// <summary>Returns the number of bits written since the call to <see cref="Save"/> that returned <paramref name="state"/>.</summary>
    public long GetBitCountSince((int Length, ulong Bits, int BitCount) state) => (8L * (_length - state.Length)) + _bitCount - state.BitCount;

    /// <summary>Removes the bits written since the call to <see cref="Save"/> that returned <paramref name="state"/>.</summary>
    public void Restore((int Length, ulong Bits, int BitCount) state) => (_length, _bits, _bitCount) = state;

    /// <summary>Writes the bits of another writer, which does not change.</summary>
    public void Append(BZip2BitWriter other)
    {
        var data = other._buffer.AsSpan(0, other._length);
        while (data.Length >= sizeof(uint))
        {
            Write(32, BinaryPrimitives.ReadUInt32BigEndian(data));
            data = data[sizeof(uint)..];
        }

        foreach (var value in data)
        {
            Write(8, value);
        }

        Write(other._bitCount, (uint)other._bits);
    }

    /// <summary>Removes all the bits.</summary>
    public void Clear()
    {
        _length = 0;
        _bits = 0;
        _bitCount = 0;
    }

    /// <summary>Writes the whole bytes to <paramref name="output"/>; the bits of an incomplete byte stay in the writer.</summary>
    public void WriteTo(Stream output)
    {
        FlushBits();
        output.Write(_buffer, 0, _length);
        _length = 0;
    }

    /// <summary>Pads the last byte with zeros and writes everything to <paramref name="output"/>.</summary>
    public void WriteFinalTo(Stream output)
    {
        if ((_bitCount & 7) is not 0)
        {
            Write(8 - (_bitCount & 7), 0);
        }

        WriteTo(output);
    }

    /// <summary>Returns the buffer to the pool: the writer cannot be used anymore.</summary>
    public void Release()
    {
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = [];
        _length = 0;
    }
}
