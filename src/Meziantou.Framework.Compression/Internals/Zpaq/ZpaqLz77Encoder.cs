using System.Numerics;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>Encodes data for <see cref="ZpaqLz77Transform"/>, or for <see cref="ZpaqByteLz77Transform"/>.</summary>
internal sealed class ZpaqLz77Encoder
{
    private readonly ZpaqOutputBuffer _output;
    private readonly int _minLength;
    private readonly int _lowBits;
    private readonly bool _isByteAligned;
    private ulong _bits;
    private int _bitCount;

    private ZpaqLz77Encoder(ZpaqOutputBuffer output, int minLength, int lowBits, bool isByteAligned)
    {
        _output = output;
        _minLength = minLength;
        _lowBits = lowBits;
        _isByteAligned = isByteAligned;
    }

    /// <summary>Encodes data with codes of variable length.</summary>
    /// <param name="data">The data.</param>
    /// <param name="finder">The matches.</param>
    /// <param name="minLength">The minimum length of a match, at least 4.</param>
    /// <param name="lowBits">The number of low bits of an offset that are stored apart.</param>
    public static byte[] Encode(ReadOnlySpan<byte> data, ZpaqLz77MatchFinder finder, int minLength, int lowBits)
    {
        return new ZpaqLz77Encoder(new ZpaqOutputBuffer((data.Length / 2) + 64), minLength, lowBits, isByteAligned: false).Encode(data, finder);
    }

    /// <summary>Encodes data with codes aligned on bytes.</summary>
    public static byte[] EncodeBytes(ReadOnlySpan<byte> data, ZpaqLz77MatchFinder finder, int minLength)
    {
        return new ZpaqLz77Encoder(new ZpaqOutputBuffer((data.Length / 2) + 64), minLength, lowBits: 0, isByteAligned: true).Encode(data, finder);
    }

    private byte[] Encode(ReadOnlySpan<byte> data, ZpaqLz77MatchFinder finder)
    {
        var position = 0;
        var literalStart = 0;
        while (position < data.Length)
        {
            var match = finder.Find(position, hasLiterals: literalStart < position);
            var minLength = _minLength + (!_isByteAligned ? 0 : match.Offset >= 1 << 24 ? 2 : match.Offset >= 1 << 16 ? 1 : 0);
            if (match.Length < minLength)
            {
                finder.Advance(position, 1);
                position++;
                continue;
            }

            var length = match.LiteralCount + match.Length;
            WriteLiterals(data[literalStart..(position + match.LiteralCount)]);
            WriteMatch((uint)match.Length, (uint)match.Offset);
            finder.Advance(position, length);
            position += length;
            literalStart = position;
        }

        WriteLiterals(data[literalStart..]);
        if (_bitCount > 0)
        {
            _output.Write((byte)_bits);
        }

        return _output.ToArray();
    }

    private void WriteLiterals(ReadOnlySpan<byte> literals)
    {
        if (literals.IsEmpty)
            return;

        if (_isByteAligned)
        {
            while (!literals.IsEmpty)
            {
                var count = Math.Min(literals.Length, 64);
                _output.Write((byte)(count - 1));
                _output.Write(literals[..count]);
                literals = literals[count..];
            }

            return;
        }

        WriteBits(0, 2);
        WriteLength((uint)literals.Length);
        foreach (var literal in literals)
        {
            WriteBits(literal, 8);
        }
    }

    private void WriteMatch(uint length, uint offset)
    {
        if (_isByteAligned)
        {
            WriteByteMatch(length, offset - 1);
            return;
        }

        offset += (1u << _lowBits) - 1;
        var offsetBits = BitOperations.Log2(offset) - _lowBits;
        WriteBits((uint)(offsetBits + 8) >> 3, 2);
        WriteBits((uint)offsetBits & 7, 3);
        WriteLength(length >> 2);
        WriteBits(length & 3, 2);
        WriteBits(offset & ((1u << _lowBits) - 1), _lowBits);

        // The highest bit is implied
        WriteBits((offset >> _lowBits) & ((1u << offsetBits) - 1), offsetBits);
    }

    private void WriteByteMatch(uint length, uint offset)
    {
        // A long match is split into matches of the minimum length at least
        var minLength = (uint)_minLength;
        var offsetLength = offset < 1 << 16 ? 2 : offset < 1 << 24 ? 3 : 4;
        while (length > 0)
        {
            var count = length > (minLength * 2) + 63 ? minLength + 63 : length > minLength + 63 ? length - minLength : length;
            _output.Write((byte)(((uint)(offsetLength - 1) << 6) + count - minLength));
            for (var i = offsetLength - 1; i >= 0; i--)
            {
                _output.Write((byte)(offset >> (i * 8)));
            }

            length -= count;
        }
    }

    /// <summary>Writes the bits of a length that follow the highest one, each one after a 1, and a 0.</summary>
    private void WriteLength(uint length)
    {
        for (var i = BitOperations.Log2(length) - 1; i >= 0; i--)
        {
            WriteBits(1 | (((length >> i) & 1) << 1), 2);
        }

        WriteBits(0, 1);
    }

    private void WriteBits(uint value, int count)
    {
        _bits |= (ulong)value << _bitCount;
        _bitCount += count;
        while (_bitCount >= 8)
        {
            _output.Write((byte)_bits);
            _bits >>= 8;
            _bitCount -= 8;
        }
    }
}
