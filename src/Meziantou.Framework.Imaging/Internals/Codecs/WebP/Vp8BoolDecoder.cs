using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The boolean entropy decoder of VP8 (RFC 6386 section 7): a binary arithmetic decoder with 8-bit probabilities over one
/// partition of a fully buffered payload. Bytes past the end of the partition read as zeros and are counted in
/// <see cref="OverrunBytes"/>. The caller rejects the partitions that are too short with <see cref="IsComplete"/>.
/// </summary>
/// <remarks>
/// <para>
/// The decoder is a mutable value: hot loops copy its state into locals (<see cref="Load"/>), call the static methods on
/// them, so that the state stays in registers, and store it back (<see cref="Store"/>).
/// </para>
/// <para>
/// The range <c>R</c> is held as <c>R &lt;&lt; 24</c>. The split of a decision, <c>1 + (((R - 1) * p) &gt;&gt; 8)</c>, is then the high
/// half of <c>(R &lt;&lt; 24) * p + ((256 - p) &lt;&lt; 24)</c>, and the range left by the other outcome, <c>R - split</c>, the high half of
/// <c>(R &lt;&lt; 24) * (256 - p) + ((p - 1) &lt;&lt; 24)</c>. The number of leading zeros of such a product is the shift that normalizes its
/// high half back into <c>R &lt;&lt; 24</c> (see <see cref="Normalize"/>): a decision, which waits for the range left by the previous
/// one, costs a multiply-add, a shift in parallel with the count, and a shift.
/// </para>
/// <para>
/// The 64-bit value holds the 8-bit window compared with the split in bits 40-47, 16 bits of headroom above it, and up to 40
/// lookahead bits below it, refilled by whole bytes. This reproduces a decoder that holds the window in bits 8-15 of a
/// 32-bit register and reads one byte after every 8 bits consumed: both keep the same 16 bits above the window, which
/// matters for invalid partitions that start with 0xFF (the window is then not below the range, and the excess bits are
/// truncated after 16 shifts). <see cref="OverrunBytes"/> is derived from the number of bits consumed, as if the bytes were
/// read one at a time (two bytes when decoding starts, then one byte after every 8 bits consumed).
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal struct Vp8BoolDecoder
{
    private readonly byte[] _data;
    private readonly int _start;
    private readonly int _end;

    // The next byte to load; it may run past _end (those bytes read as zeros)
    private int _position;

    private ulong _value;
    private ulong _range;

    // The number of meaningful bits below the window (negative: the low bits of the window are not loaded yet and read as zeros)
    private int _bits;

    /// <summary>The bit position of the window in the value.</summary>
    internal const int WindowShift = 40;

    /// <summary>The bit position of the range in its 64-bit form.</summary>
    private const int RangeShift = 24;

    /// <summary>Starts decoding <paramref name="data"/>[<paramref name="offset"/>..<paramref name="offset"/> + <paramref name="length"/>].</summary>
    public Vp8BoolDecoder(byte[] data, int offset, int length)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, data.Length - length);
        if (offset + length < 8)
        {
            // The refill reads the 8 bytes that end the partition when it reaches the end: give them room
            var padded = new byte[8 + length];
            data.AsSpan(offset, length).CopyTo(padded.AsSpan(8));
            data = padded;
            offset = 8;
        }

        _data = data;
        _start = offset;
        _position = offset;
        _end = offset + length;
        _range = 255ul << RangeShift;
        _bits = -8;
        Refill(ref unsafe(MemoryMarshal.GetArrayDataReference(_data)), ref _value, ref _bits, ref _position, _end);
    }

    /// <summary>Gets the number of bytes read past the end of the partition (as zeros).</summary>
    public readonly int OverrunBytes
    {
        get
        {
            // Bits consumed by the normalization shifts; a byte-at-a-time reader holds two bytes, then reads one per 8 bits
            var consumed = ((long)(_position - _start) * 8) - 8 - _bits;
            var read = 2 + (consumed >> 3);
            return (int)Math.Max(0, read - (_end - _start));
        }
    }

    /// <summary>
    /// Gets whether the decoded booleans only depend on the bytes of the partition: any byte after its end gives the same ones.
    /// </summary>
    /// <remarks>
    /// The booleans decoded so far are the same for all the numbers of an interval: the value is the distance to its start, and the
    /// range is its length. The bits past the end were read as zeros: the booleans depend on them when the same bits set to one
    /// leave the interval.
    /// </remarks>
    public readonly bool IsComplete
    {
        get
        {
            // The bits of the partition from the first one of the window
            var consumed = ((long)(_position - _start) * 8) - 8 - _bits;
            var remaining = ((long)(_end - _start) * 8) - consumed;
            if (remaining >= 8)
                return true;

            return remaining > 0 && _value + (1ul << (WindowShift + 8 - (int)remaining)) <= _range << (WindowShift - RangeShift);
        }
    }

    /// <summary>Decodes one boolean whose probability of being <see langword="false"/> is <paramref name="probability"/>/256.</summary>
    public bool ReadBool(int probability)
    {
        if (_bits < 0)
        {
            Refill(ref unsafe(MemoryMarshal.GetArrayDataReference(_data)), ref _value, ref _bits, ref _position, _end);
        }

        return ReadBool(ref _value, ref _range, ref _bits, probability);
    }

    /// <summary>Copies the state of the decoder, for a hot loop that calls the static methods on locals.</summary>
    public readonly State Load() => new(ref unsafe(MemoryMarshal.GetArrayDataReference(_data))) { Value = _value, Range = _range, Bits = _bits, Position = _position, End = _end };

    /// <summary>Stores the state copied by <see cref="Load"/> back.</summary>
    public void Store(in State state)
    {
        _value = state.Value;
        _range = state.Range;
        _bits = state.Bits;
        _position = state.Position;
    }

    /// <summary>Loads whole bytes below the window, so that 33 to 40 bits can be consumed before the next call.</summary>
    /// <param name="data">The first byte of the buffer.</param>
    /// <param name="value">The value.</param>
    /// <param name="bits">The number of meaningful bits below the window (-8 to 40).</param>
    /// <param name="position">The next byte to load (it may be past <paramref name="end"/>).</param>
    /// <param name="end">The end of the partition (at least 8: the constructor pads the shorter buffers).</param>
    /// <remarks>
    /// A decision consumes at most 7 bits and needs <paramref name="bits"/> not to be negative: 5 decisions may follow a
    /// refill, or more when their probabilities bound their shifts. The 8 bytes at <paramref name="position"/> are loaded at
    /// once and the ones that do not fit whole are loaded again by the next call: setting their bits twice is harmless, they
    /// hold the same values. There is no branch on the number of bits, which is unpredictable.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Refill(ref byte data, ref ulong value, ref int bits, ref int position, int end)
    {
        // Near the end of the partition, its last 8 bytes are read and shifted so that zeros replace the bytes past the end. Both
        // reads are inside the buffer: position and end - 8 are not negative
        ulong bytes;
        if (position <= end - 8)
        {
            bytes = ReadBigEndian(ref data, position);
        }
        else
        {
            var skipped = position - (end - 8);
            bytes = skipped < 8 ? ReadBigEndian(ref data, end - 8) << (8 * skipped) : 0;
        }

        // The first byte goes to the 8 bits below the meaningful ones: the bit 63 to the bit WindowShift - 1 - bits
        value |= (bytes >> 1) >> (63 - WindowShift + bits);
        var count = (WindowShift - bits) >> 3;
        position += count;
        bits += count << 3;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ulong ReadBigEndian(ref byte data, int offset)
        {
            var bytes = unsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref data, offset)));
            return BitConverter.IsLittleEndian ? BinaryPrimitives.ReverseEndianness(bytes) : bytes;
        }
    }

    /// <summary>Decodes one boolean whose probability of being <see langword="false"/> is <paramref name="probability"/>/256. The caller refilled the state (see <see cref="Refill"/>).</summary>
    /// <remarks>
    /// The state is updated in a branch on the decoded bit, which is usually predicted (faster than selects). The hot loops
    /// call the parts (<see cref="Split"/>, <see cref="IsFalse"/>, <see cref="Normalize"/> and <see cref="TakeTrue"/>) where
    /// the two outcomes lead to different code, so that they take one branch per decision.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool ReadBool(ref ulong value, ref ulong range, ref int bits, int probability)
    {
        var split = Split(range, probability);
        if (IsFalse(value >> WindowShift, split))
        {
            Normalize(ref value, ref range, ref bits, split);
            return false;
        }

        TakeTrue(ref value, ref range, ref bits, split, probability);
        return true;
    }

    /// <summary>The product whose high half is the split of a decision.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Split(ulong range, int probability) => (range * (uint)probability) + ((ulong)(256 - (uint)probability) << RangeShift);

    /// <summary>Whether the decision is <see langword="false"/>: <paramref name="window"/> is the value shifted by <see cref="WindowShift"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsFalse(ulong window, ulong split) => window < (split >> 32);

    /// <summary>Updates the state after a <see langword="true"/> decision (<see cref="Normalize"/> with the split does it after a <see langword="false"/> one).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void TakeTrue(ref ulong value, ref ulong range, ref int bits, ulong split, int probability)
    {
        value -= (split >> 32) << WindowShift;
        Normalize(ref value, ref range, ref bits, (range * (256 - (uint)probability)) + ((ulong)((long)probability - 1) << RangeShift));
    }

    /// <summary>Sets the range to the high half of <paramref name="product"/> (1 to 254), shifted with the value until it is at least 128.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Normalize(ref ulong value, ref ulong range, ref int bits, ulong product)
    {
        // The high half has 24 + shift leading zeros in its 32 bits, shift being the one of the normalization
        var leadingZeros = BitOperations.LeadingZeroCount(product);
        range = (product >> 32) << leadingZeros;
        var shift = leadingZeros - RangeShift;
        value <<= shift;
        bits -= shift;
    }

    /// <summary>
    /// Decodes a sign (a boolean with probability 1/2) and returns <paramref name="magnitude"/> negated when it is set: the
    /// same result as <see cref="ReadBool(ref ulong, ref ulong, ref int, int)"/>, with selects instead of a branch, a sign being
    /// unpredictable. It must not be the first decision of the partition.
    /// </summary>
    /// <remarks>
    /// After a decision the range is 128 to 254: the split is <c>(R + 1) &gt;&gt; 1</c>, 64 to 127, and <c>R - split</c> is 64 to 127 too.
    /// The shift is therefore always 1, and the new range is <c>(R + 1) &amp; ~1</c> or <c>R &amp; ~1</c>.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int ReadSigned(ref ulong value, ref ulong range, ref int bits, int magnitude)
    {
        const ulong One = 1ul << RangeShift;
        const int DoubleSplitShift = WindowShift - RangeShift - 1; // from 2 * split << RangeShift to split << WindowShift
        var doubleSplit = (range + One) & ~One;

        // All ones when the boolean is false: the window is below the split (the halves keep the difference in 63 bits, for the
        // invalid partitions that fill the headroom)
        var isFalse = (ulong)((long)((value >> 1) - (doubleSplit << (DoubleSplitShift - 1))) >> 63);
        value = (value - ((doubleSplit << DoubleSplitShift) & ~isFalse)) << 1;
        var otherRange = range & ~One;
        range = otherRange ^ ((otherRange ^ doubleSplit) & isFalse);
        bits--;
        var sign = (int)~isFalse;
        return (magnitude ^ sign) - sign;
    }

    /// <summary>Decodes a boolean with probability 1/2 (<c>B(128)</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadBit() => ReadBool(128) ? 1 : 0;

    /// <summary>Decodes an unsigned literal of <paramref name="bits"/> bits, most significant first (<c>L(n)</c>).</summary>
    public int ReadLiteral(int bits)
    {
        var value = 0;
        while (bits-- > 0)
        {
            value = (value << 1) | ReadBit();
        }

        return value;
    }

    /// <summary>Decodes an optional signed value: a presence flag, then a <paramref name="bits"/>-bit magnitude and a sign bit; absent values are zero.</summary>
    public int ReadOptionalSigned(int bits)
    {
        if (ReadBit() == 0)
            return 0;

        var magnitude = ReadLiteral(bits);
        return ReadBit() != 0 ? -magnitude : magnitude;
    }

    /// <summary>Decodes a tree-coded value (RFC 6386 section 8.1): positive entries are node indexes, others are negated leaves.</summary>
    public int ReadTree(ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probabilities)
    {
        var index = 0;
        while ((index = tree[index + (ReadBool(probabilities[index >> 1]) ? 1 : 0)]) > 0)
        {
        }

        return -index;
    }

    /// <summary>A copy of the state of a decoder (<see cref="Load"/>).</summary>
    [StructLayout(LayoutKind.Auto)]
    internal ref struct State(ref byte data)
    {
        /// <summary>The first byte of the buffer.</summary>
        public ref byte Data = ref data;
        public ulong Value;
        public ulong Range;
        public int Bits;
        public int Position;
        public int End;
    }
}
