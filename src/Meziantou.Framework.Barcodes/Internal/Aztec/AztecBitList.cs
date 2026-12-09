namespace Meziantou.Framework.Barcodes.Internal.Aztec;

// The bits are packed in words of 64 bits, the first bit in the most significant bit of the first word
internal sealed class AztecBitList
{
    private ulong[] _words = new ulong[4];

    public int Count { get; private set; }

    public bool this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count, nameof(index));
            return ((_words[index >> 6] >> (63 - (index & 63))) & 1) is not 0;
        }
    }

    // The bits of the value, most significant first, for a bit count of 0 to 32
    public void Append(int value, int bitCount)
    {
        if (bitCount is 0)
            return;

        var end = Count + bitCount;
        if (end > _words.Length * 64)
        {
            Array.Resize(ref _words, Math.Max(_words.Length * 2, (end + 63) / 64));
        }

        var bits = (ulong)(uint)value & (ulong.MaxValue >> (64 - bitCount));
        var word = Count >> 6;
        var shift = 64 - (Count & 63) - bitCount;
        if (shift >= 0)
        {
            _words[word] |= bits << shift;
        }
        else
        {
            _words[word] |= bits >> -shift;
            _words[word + 1] |= bits << (64 + shift);
        }

        Count = end;
    }

    // The bits from the index, most significant first, for a bit count of 1 to 32. The bits past the end are 0.
    public int GetBits(int index, int bitCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if (index >= Count)
            return 0;

        var word = index >> 6;
        var offset = index & 63;
        var high = _words[word] << offset;
        if (offset + bitCount > 64 && word + 1 < _words.Length)
        {
            high |= _words[word + 1] >> (64 - offset);
        }

        return (int)(high >> (64 - bitCount));
    }
}
