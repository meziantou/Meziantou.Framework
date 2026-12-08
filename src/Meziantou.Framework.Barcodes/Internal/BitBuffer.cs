namespace Meziantou.Framework.Barcodes.Internal;

internal sealed class BitBuffer
{
    private byte[]? _bytes;

    public int BitCount { get; private set; }

    public void Append(int value, int bitCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bitCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bitCount, sizeof(int) * 8);

        if (bitCount == 0)
            return;

        EnsureCapacity(BitCount + bitCount);

        // The bits after BitCount are 0: the low bitCount bits of the value, most significant first, are put in a window
        // of 40 bits that starts at the byte of BitCount, and the 1 to 5 bytes it covers are combined with the buffer
        var offset = BitCount & 7;
        var index = BitCount >> 3;
        var bits = (uint)value & ((1UL << bitCount) - 1);
        var window = bits << (40 - offset - bitCount);
        var bytes = _bytes.AsSpan(index, (offset + bitCount + 7) >> 3);
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] |= (byte)(window >> (32 - (8 * i)));
        }

        BitCount += bitCount;
    }

    [MemberNotNull(nameof(_bytes))]
    private void EnsureCapacity(int bitCount)
    {
        var requiredByteCount = (bitCount + 7) >> 3;
        if (_bytes is null)
        {
            _bytes = new byte[Math.Max(requiredByteCount, 8)];
            return;
        }

        if (requiredByteCount <= _bytes.Length)
            return;

        var newLength = _bytes.Length;
        while (newLength < requiredByteCount)
        {
            newLength *= 2;
        }

        Array.Resize(ref _bytes, newLength);
    }

    public byte[] ToByteArray()
    {
        var byteCount = (BitCount + 7) >> 3;
        if (byteCount is 0 || _bytes is null)
            return [];

        return [.. _bytes[..byteCount]];
    }
}
