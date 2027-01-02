using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Reads the bits of a JPEG XR codestream, most significant bit first. Bits past the end are zero, so that the entropy
/// decoder does not test the end for each symbol: it calls <see cref="EnsureNotPastEnd"/> after each macroblock.
/// </summary>
internal sealed class JpegXrBitReader
{
    private readonly byte[] _data;
    private readonly int _end;
    private long _position;

    /// <summary>Creates a reader of a part of a buffer.</summary>
    /// <param name="data">The buffer.</param>
    /// <param name="offset">The offset of the first byte to read.</param>
    /// <param name="end">The offset after the last byte that can be read.</param>
    public JpegXrBitReader(byte[] data, int offset, int end)
    {
        _data = data;
        _end = end;
        _position = offset * 8L;
    }

    /// <summary>Gets the offset of the byte that holds the next bit, in the buffer.</summary>
    public long BytePosition => _position >> 3;

    /// <summary>Gets a value indicating whether bits past the end were read.</summary>
    public bool IsPastEnd => _position > _end * 8L;

    /// <summary>Gets the next bits without consuming them.</summary>
    /// <param name="count">The number of bits, from 1 to 32.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Peek(int count)
    {
        var offset = _position >> 3;
        var value = offset + 8 <= _end ? BinaryPrimitives.ReadUInt64BigEndian(_data.AsSpan((int)offset, 8)) : LoadLast(offset);
        return (uint)((value << (int)(_position & 7)) >> (64 - count));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Skip(int count) => _position += count;

    /// <summary>Reads bits.</summary>
    /// <param name="count">The number of bits, from 0 to 32.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Read(int count)
    {
        if (count == 0)
            return 0;

        var value = Peek(count);
        _position += count;
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ReadBoolean() => Read(1) != 0;

    /// <summary>Reads a sign bit: -1 when it is set, otherwise 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadSign() => -(int)Read(1);

    /// <summary>Reads a magnitude, followed by a sign when it is not zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadSigned(int count)
    {
        var value = (int)Peek(count + 1);
        var magnitude = value >> 1;
        if (magnitude == 0)
        {
            _position += count;
            return 0;
        }

        _position += count + 1;
        return (value & 1) != 0 ? -magnitude : magnitude;
    }

    /// <summary>Reads the low bits of a coefficient: a magnitude with the sign of the coefficient, or with its own sign, after it, when the coefficient is zero and the magnitude is not.</summary>
    /// <param name="value">The coefficient.</param>
    /// <param name="count">The number of bits, from 1 to 31.</param>
    /// <remarks>The signs are random: there is no branch on them, which the processor would mispredict.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadRefinement(int value, int count)
    {
        var bits = (int)Peek(count + 1);
        var magnitude = (int)((uint)bits >> 1);

        // All the bits are set when the value is zero, or when it is not, respectively
        var isZero = ~((value | -value) >> 31);
        var hasMagnitude = (magnitude | -magnitude) >> 31;
        var sign = (value >> 31) | (isZero & -(bits & 1));
        _position += count + (isZero & hasMagnitude & 1);
        return (magnitude ^ sign) - sign;
    }

    public void AlignToByte() => _position = (_position + 7) & ~7L;

    /// <exception cref="InvalidImageContentException">Bits past the end were read.</exception>
    public void EnsureNotPastEnd()
    {
        if (IsPastEnd)
            throw JpegXrFormat.Invalid("The JPEG XR codestream ends before its last macroblock.");
    }

    private ulong LoadLast(long offset)
    {
        ulong value = 0;
        for (var i = 0; i < 8; i++)
        {
            value = (value << 8) | (offset + i < _end ? _data[offset + i] : 0u);
        }

        return value;
    }
}
