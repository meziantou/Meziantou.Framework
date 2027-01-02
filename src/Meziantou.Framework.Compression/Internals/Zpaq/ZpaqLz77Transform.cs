namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// LZ77 with codes of variable length, read from the low bits of the bytes:
/// <list type="bullet">
/// <item><c>00</c>, the length, and the literals.</item>
/// <item><c>mm,mmm</c> (the number of bits of the offset, plus 8), the length with its 2 low bits apart, the low bits of the
/// offset, if any, and the other bits of the offset.</item>
/// </list>
/// A length is written with a 1 before each bit that follows the highest one, and a 0 at the end.
/// </summary>
internal sealed class ZpaqLz77Transform(int memoryBits, int lowBits, bool x86) : ZpaqWindowTransform(memoryBits, x86)
{
    private State _state;
    private uint _length;
    private int _offsetBits;
    private uint _offsetLowBits;
    private uint _bits;
    private int _bitCount;

    private enum State
    {
        Code,
        MatchLength,
        OffsetLowBits,
        Offset,
        LiteralLength,
        Literals,
    }

    protected override void Reset()
    {
        _state = State.Code;
        _bits = 0;
        _bitCount = 0;
    }

    public override int Process(ReadOnlySpan<byte> input, Span<byte> output, ref int written)
    {
        var position = 0;
        while (position < input.Length && GetAvailableLength(output, written) > 0)
        {
            if (_state is State.Literals && _bitCount < 8)
            {
                position += ReadLiterals(input[position..], output, ref written);
                continue;
            }

            _bits += (uint)input[position++] << _bitCount;
            _bitCount += 8;
            ReadCodes(output, ref written);
            if (IsSuspended)
                break;
        }

        return position;
    }

    private void ReadCodes(Span<byte> output, ref int written)
    {
        if (_state is State.Code)
        {
            _length = 1;
            var type = _bits & 3;
            if (type is 0)
            {
                Skip(2);
                _state = State.LiteralLength;
            }
            else
            {
                _offsetBits = (int)(((type - 1) * 8) + ((_bits >> 2) & 7));
                Skip(5);
                _state = State.MatchLength;
            }
        }

        while (_state is State.MatchLength && _bitCount >= 3)
        {
            if ((_bits & 1) is 1)
            {
                _length = (_length * 2) + ((_bits >> 1) & 1);
                Skip(2);
            }
            else
            {
                _length = (_length * 4) + ((_bits >> 1) & 3);
                Skip(3);
                _state = lowBits > 0 ? State.OffsetLowBits : State.Offset;
            }
        }

        if (_state is State.OffsetLowBits && _bitCount >= lowBits)
        {
            _offsetLowBits = _bits & ((1u << lowBits) - 1);
            Skip(lowBits);
            _state = State.Offset;
        }

        if (_state is State.Offset && _bitCount >= _offsetBits)
        {
            var offset = (1u << _offsetBits) | (_bits & ((1u << _offsetBits) - 1));
            if (lowBits > 0)
            {
                offset = (offset << lowBits) + _offsetLowBits - ((1u << lowBits) - 1);
            }

            Skip(_offsetBits);
            _state = State.Code;
            Copy(offset, _length, output, ref written);
            return;
        }

        while (_state is State.LiteralLength && _bitCount >= 2)
        {
            if ((_bits & 1) is 1)
            {
                _length = (_length * 2) + ((_bits >> 1) & 1);
                Skip(2);
            }
            else
            {
                Skip(1);
                _state = State.Literals;
            }
        }

        if (_state is State.Literals && _bitCount >= 8)
        {
            var literals = GetLiterals(1);
            literals[0] = (byte)_bits;
            WriteLiterals(literals, output, ref written);
            Skip(8);
            EndLiterals(1);
        }
    }

    private int ReadLiterals(ReadOnlySpan<byte> input, Span<byte> output, ref int written)
    {
        // A length of 0 is 2^32
        var count = (int)Math.Min(_length - 1, (uint)Math.Min(input.Length, GetAvailableLength(output, written)) - 1) + 1;
        var literals = GetLiterals(count);
        input = input[..literals.Length];
        if (_bitCount is 0)
        {
            input.CopyTo(literals);
        }
        else
        {
            var bits = _bits;
            var bitCount = _bitCount;
            for (var i = 0; i < literals.Length; i++)
            {
                bits |= (uint)input[i] << bitCount;
                literals[i] = (byte)bits;
                bits >>= 8;
            }

            _bits = bits;
        }

        WriteLiterals(literals, output, ref written);
        EndLiterals(literals.Length);
        return literals.Length;
    }

    private void EndLiterals(int count)
    {
        _length -= (uint)count;
        if (_length is 0)
        {
            _state = State.Code;
        }
    }

    private void Skip(int count)
    {
        _bits >>= count;
        _bitCount -= count;
    }
}
