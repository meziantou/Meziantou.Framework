// A port of the range encoder of the LZMA SDK (LzmaEnc.c) by Igor Pavlov, which is in the public domain.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>The range encoder of the LZMA SDK. It writes to a growable buffer that the caller empties.</summary>
internal sealed class LzmaRangeEncoder
{
    private const uint TopValue = 1u << 24;
    private const int NumBitModelTotalBits = 11;
    private const uint BitModelTotal = 1u << NumBitModelTotalBits;
    private const int NumMoveBits = 5;

    private uint _range;
    private ulong _low;
    private byte _cache;
    private long _cacheSize;
    private byte[] _buffer = new byte[1 << 16];
    private int _length;

    public LzmaRangeEncoder()
    {
        Init();
    }

    /// <summary>Gets the buffer that contains the encoded bytes.</summary>
    public byte[] Buffer => _buffer;

    /// <summary>Gets the number of encoded bytes in <see cref="Buffer"/>.</summary>
    public int Length => _length;

    /// <summary>Gets the number of bytes the encoder will have produced once flushed, since the last <see cref="Init"/>.</summary>
    public long Processed => _written + _length + _cacheSize + 4;

    private long _written;

    /// <summary>Resets the encoder for a new range-coded stream.</summary>
    public void Init()
    {
        _low = 0;
        _range = uint.MaxValue;
        _cacheSize = 1;
        _cache = 0;
        _length = 0;
        _written = 0;
    }

    /// <summary>Removes the encoded bytes from the buffer, once the caller has written them.</summary>
    public void Clear()
    {
        _written += _length;
        _length = 0;
    }

    /// <summary>Writes the last bytes of the stream.</summary>
    public void Flush()
    {
        for (var i = 0; i < 5; i++)
        {
            _low = ShiftLow(_low);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EncodeBit(ushort[] probs, int index, uint bit)
    {
        var range = _range;
        var low = _low;
        EncodeBit(ref probs[index], bit, ref range, ref low);
        _range = range;
        _low = low;
    }

    // The callers keep the range and the low value in local variables, so they stay in registers between the bits of a symbol
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EncodeBit(ref ushort probability, uint bit, ref uint range, ref ulong low)
    {
        // Without branches, as the LZMA SDK does: the bits of the literals are hard to predict
        uint prob = probability;
        var bound = (range >> NumBitModelTotalBits) * prob;
        var mask = 0 - bit; // All ones for a 1, zero for a 0
        low += bound & mask;
        range = (bound & ~mask) | ((range - bound) & mask);

        // A 0 moves the probability towards BitModelTotal, and a 1 towards 0: prob - (prob >> NumMoveBits) is
        // prob + ((31 - prob) >> NumMoveBits) with an arithmetic shift
        var target = BitModelTotal - (mask & (BitModelTotal - ((1u << NumMoveBits) - 1)));
        probability = (ushort)(prob + (uint)((int)(target - prob) >> NumMoveBits));

        if (range < TopValue)
        {
            range <<= 8;
            low = ShiftLow(low);
        }
    }

    /// <summary>Encodes a literal with the 0x100 probabilities that start at <paramref name="baseIndex"/>.</summary>
    public void EncodeLiteral(ushort[] probs, int baseIndex, uint symbol)
    {
        unsafe
        {
            ref var coder = ref MemoryMarshal.GetReference(probs.AsSpan(baseIndex, 0x100));
            var range = _range;
            var low = _low;
            symbol |= 0x100;
            do
            {
                EncodeBit(ref Unsafe.Add(ref coder, (nint)(symbol >> 8)), (symbol >> 7) & 1, ref range, ref low);
                symbol <<= 1;
            }
            while (symbol < 0x10000);

            _range = range;
            _low = low;
        }
    }

    /// <summary>Encodes a literal that follows a match with the 0x300 probabilities that start at <paramref name="baseIndex"/>.</summary>
    public void EncodeMatchedLiteral(ushort[] probs, int baseIndex, uint symbol, uint matchByte)
    {
        unsafe
        {
            ref var coder = ref MemoryMarshal.GetReference(probs.AsSpan(baseIndex, 0x300));
            var range = _range;
            var low = _low;
            uint offs = 0x100;
            symbol |= 0x100;
            do
            {
                matchByte <<= 1;
                EncodeBit(ref Unsafe.Add(ref coder, (nint)(offs + (matchByte & offs) + (symbol >> 8))), (symbol >> 7) & 1, ref range, ref low);
                symbol <<= 1;
                offs &= ~(matchByte ^ symbol);
            }
            while (symbol < 0x10000);

            _range = range;
            _low = low;
        }
    }

    public void EncodeDirectBits(uint value, int numBits)
    {
        var range = _range;
        var low = _low;
        do
        {
            range >>= 1;
            low += range & (0 - ((value >> --numBits) & 1));
            if (range < TopValue)
            {
                range <<= 8;
                low = ShiftLow(low);
            }
        }
        while (numBits != 0);

        _range = range;
        _low = low;
    }

    public void EncodeTree(ushort[] probs, int baseIndex, int numBits, uint symbol)
    {
        unsafe
        {
            ref var coder = ref MemoryMarshal.GetReference(probs.AsSpan(baseIndex, 1 << numBits));
            var range = _range;
            var low = _low;
            uint m = 1;
            for (var i = numBits; i != 0;)
            {
                i--;
                var bit = (symbol >> i) & 1;
                EncodeBit(ref Unsafe.Add(ref coder, (nint)m), bit, ref range, ref low);
                m = (m << 1) | bit;
            }

            _range = range;
            _low = low;
        }
    }

    public void EncodeReverseTree(ushort[] probs, int baseIndex, int numBits, uint symbol)
    {
        // The trees of the distances overlap: the base index can be one less than the first probability of the tree
        var range = _range;
        var low = _low;
        uint m = 1;
        for (var i = 0; i < numBits; i++)
        {
            var bit = symbol & 1;
            EncodeBit(ref probs[baseIndex + (int)m], bit, ref range, ref low);
            m = (m << 1) | bit;
            symbol >>= 1;
        }

        _range = range;
        _low = low;
    }

    /// <summary>Writes the byte above the 24 low bits of <paramref name="low"/>, once no carry can change it.</summary>
    /// <returns>The new low value.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private ulong ShiftLow(ulong low)
    {
        if ((uint)low < 0xFF000000u || (low >> 32) != 0)
        {
            var temp = _cache;
            do
            {
                WriteByte((byte)(temp + (byte)(low >> 32)));
                temp = 0xFF;
            }
            while (--_cacheSize != 0);

            _cache = (byte)((uint)low >> 24);
        }

        _cacheSize++;
        return (uint)low << 8;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteByte(byte value)
    {
        if (_length == _buffer.Length)
        {
            Array.Resize(ref _buffer, _buffer.Length * 2);
        }

        _buffer[_length++] = value;
    }
}
