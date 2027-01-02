namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// LZ77 with codes aligned on bytes, which a context model can predict: <c>00llllll</c> and the literals, or <c>nnllllll</c>
/// and the offset in <c>nn</c> + 1 bytes, the highest one first.
/// </summary>
internal sealed class ZpaqByteLz77Transform(int memoryBits, byte minLength, bool x86) : ZpaqWindowTransform(memoryBits, x86)
{
    private uint _length;
    private uint _offset;
    private int _literalCount;
    private int _offsetByteCount;

    protected override void Reset()
    {
        _literalCount = 0;
        _offsetByteCount = 0;
    }

    public override int Process(ReadOnlySpan<byte> input, Span<byte> output, ref int written)
    {
        var position = 0;
        while (position < input.Length && GetAvailableLength(output, written) > 0)
        {
            if (_literalCount > 0)
            {
                var literals = GetLiterals(Math.Min(_literalCount, Math.Min(input.Length - position, GetAvailableLength(output, written))));
                input.Slice(position, literals.Length).CopyTo(literals);
                WriteLiterals(literals, output, ref written);
                position += literals.Length;
                _literalCount -= literals.Length;
                continue;
            }

            var value = input[position++];
            if (_offsetByteCount > 0)
            {
                _offset = (_offset << 8) | value;
                _offsetByteCount--;
                if (_offsetByteCount is 0)
                {
                    Copy(_offset + 1, _length, output, ref written);
                    if (IsSuspended)
                        break;
                }
            }
            else if (value < 64)
            {
                _literalCount = value + 1;
            }
            else
            {
                _length = (value & 63u) + minLength;
                _offset = 0;
                _offsetByteCount = (value >> 6) + 1;
            }
        }

        return position;
    }
}
