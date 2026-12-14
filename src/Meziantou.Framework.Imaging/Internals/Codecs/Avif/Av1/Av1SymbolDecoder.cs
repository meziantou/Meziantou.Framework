using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The symbol decoder of AV1 (AV1 specification, section 8.2): a range decoder that reads symbols coded with adaptive
/// cumulative distributions, and equiprobable literal bits. Each tile has its own coded data and is decoded from an initialized
/// decoder (<see cref="Initialize"/>) to its exit (<see cref="Exit"/>).
/// </summary>
/// <remarks>
/// <para>
/// A cumulative distribution of N symbols is an array of N + 1 values in the form of the specification: N increasing values
/// ending with 32768, then the counter that controls the adaptation rate.
/// </para>
/// <para>
/// The specification keeps a 15-bit <c>SymbolValue</c> and reads the stream one bit at a time. This implementation keeps the same
/// value in the upper bits of a wider window refilled several bytes at a time, which is an exact equivalent: the bits of the window
/// are the inverted bits of the stream, and the bytes after the end of the tile data are zero bits.
/// </para>
/// </remarks>
internal sealed class Av1SymbolDecoder
{
    // The window holds SymbolValue in its 16 upper bits and the next _count bits of the stream below it. The bits under them
    // are either zero or the bits of the stream that follow, which the next refill sets again to the same values
    private const int WindowValueShift = 48;

    // Log2( EC_MIN_PROB )
    private const int MinProbShift = 2;

    // A renormalization shifts by at most 15 bits
    private const int WindowRefillThreshold = 16;

    private byte[] _data = [];
    private int _position;
    private int _end;
    private ulong _window;
    private int _count;
    private uint _range;
    private bool _disableCdfUpdate;

    /// <summary>
    /// Starts decoding the <paramref name="length"/> bytes of tile data at <paramref name="data"/>[<paramref name="offset"/>]
    /// (<c>init_symbol( sz )</c>, section 8.2.2).
    /// </summary>
    public void Initialize(byte[] data, int offset, int length, bool disableCdfUpdate)
    {
        _data = data;
        _position = offset;
        _end = offset + length;
        _disableCdfUpdate = disableCdfUpdate;
        _window = 0;
        _count = -15;
        Refill();
        _range = 1 << 15;
    }

    /// <summary>
    /// Ends the decoding of a tile (<c>exit_symbol()</c>, section 8.2.4).
    /// </summary>
    /// <exception cref="InvalidImageContentException">The decoder consumed more padding bits than a conforming tile needs.</exception>
    public void Exit()
    {
        EnsureNotOverrun();
    }

    /// <summary>
    /// Verifies that the decoder did not read past the padding that a conforming tile allows: <c>SymbolMaxBits</c> only
    /// decreases, so a tile that is past this limit can never become valid again.
    /// </summary>
    /// <exception cref="InvalidImageContentException">The tile data ends before the symbols it codes.</exception>
    public void EnsureNotOverrun()
    {
        // SymbolMaxBits starts at 8 * sz - 15 and loses the bits of every renormalization: the window holds count bits after
        // the 15 bits of SymbolValue, and position - offset bytes were read into it, so SymbolMaxBits is the bits after the
        // position plus the count
        var maxBits = (8L * (_end - _position)) + _count;
        if (maxBits < -14)
            throw Av1Errors.Invalid("the data of a tile ends before the symbols it codes.");
    }

    /// <summary>
    /// Decodes a symbol and adapts its distribution (<c>read_symbol( cdf )</c>, section 8.2.6). <paramref name="cdf"/> holds the
    /// cumulative values of the N symbols followed by the adaptation counter.
    /// </summary>
    public int ReadSymbol(Span<ushort> cdf)
    {
        var n = cdf.Length - 1;
        var value = (uint)(_window >> WindowValueShift);
        var range = _range;
        var cur = range;
        uint prev;
        var symbol = -1;
        do
        {
            symbol++;
            prev = cur;
            var f = (uint)((1 << 15) - cdf[symbol]);
            cur = ((range >> 8) * (f >> Av1Constants.EcProbShift)) >> (7 - Av1Constants.EcProbShift);
            cur += (uint)(Av1Constants.EcMinProb * (n - symbol - 1));
        }
        while (value < cur);

        Renormalize(prev - cur, cur);
        if (!_disableCdfUpdate)
            Av1Cdf.Update(cdf, symbol);

        return symbol;
    }

    /// <summary>
    /// Copies the state of the range decoder, for a loop that decodes many symbols with <see cref="ReadSymbol4Branchless"/> and keeps
    /// the state in locals; <see cref="Restore"/> gives it back to the decoder before its other methods are called.
    /// </summary>
    public State Save() => new() { Window = _window, Count = _count, Range = (ulong)_range << WindowValueShift };

    /// <summary>Sets the state of the range decoder that <see cref="Save"/> copied and <see cref="ReadSymbol4Branchless"/> advanced.</summary>
    public void Restore(State state)
    {
        _window = state.Window;
        _count = state.Count;
        _range = (uint)(state.Range >> WindowValueShift);
    }

    /// <summary>
    /// <see cref="ReadSymbol"/> for a distribution of 4 symbols (5 values with the counter), on a state copied by
    /// <see cref="Save"/>, without branches on the decoded symbol: the coefficient levels, most of the symbols of a tile, which
    /// a branch predictor cannot guess.
    /// </summary>
    // The values cur( 0 ) > cur( 1 ) > cur( 2 ) > cur( 3 ) = 0 decrease: the symbol is the number of them above the value,
    // and symbol i is coded when value < cur( j ) for every j < i. prev and cur are read at the index of the symbol in the
    // sequence range, cur( 0 ) to cur( 3 ), and value i of the distribution decreases when i < symbol
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadSymbol4Branchless(ref State state, Span<ushort> cdf) => ReadSymbol4(ref state, ref cdf[..5][0], !_disableCdfUpdate);

    /// <summary>
    /// <see cref="ReadSymbol4Branchless"/> for a loop that keeps its values in registers.
    /// <paramref name="cdf"/> is the first of the 5 values of the distribution, which the caller proves to be in its array, and
    /// <paramref name="adapts"/> is <see cref="AdaptsDistributions"/>.
    /// </summary>
    // The 4 values are handled as the 16-bit lanes of a 64-bit integer. Each one is at most 32768, so no operation below
    // carries or borrows from a lane to the next one
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadSymbol4(ref State state, ref ushort cdf, bool adapts)
    {
        const ulong One = 0x0001_0001_0001_0001;
        const ulong UpperLane = (ulong)ushort.MaxValue << WindowValueShift;
        var values = ReadLanes(ref cdf);
        var inverse = (One << 15) - values;
        var value = (long)(state.Window >> WindowValueShift);
        var scale = state.Range >> (WindowValueShift + 8);

        // cur( i ) without EC_MIN_PROB * (3 - i). (32768 - value i) >> EC_PROB_SHIFT is at most 512
        var cur0 = (scale * ((inverse >> Av1Constants.EcProbShift) & 0x3FF)) >> (7 - Av1Constants.EcProbShift);
        var cur1 = (scale * ((inverse >> (16 + Av1Constants.EcProbShift)) & 0x3FF)) >> (7 - Av1Constants.EcProbShift);
        var cur2 = (scale * ((inverse >> (32 + Av1Constants.EcProbShift)) & 0x3FF)) >> (7 - Av1Constants.EcProbShift);

        // The number of symbols after the decoded one, and the shift that moves the lane of the symbol to the upper bits
        var remaining = (value - (3 * Av1Constants.EcMinProb) >= (long)cur0 ? 1 : 0) + (value - (2 * Av1Constants.EcMinProb) >= (long)cur1 ? 1 : 0) + (value - Av1Constants.EcMinProb >= (long)cur2 ? 1 : 0);
        var shift = remaining << 4;

        // The width of each symbol: the range, cur( 0 ), cur( 1 ) and cur( 2 ) minus cur( 0 ) to cur( 3 ), which is the same
        // difference of the products plus EC_MIN_PROB, or minus 3 * EC_MIN_PROB for the first one. The widths are 1 to 65535, so
        // every lane of the result is the width of its symbol, whatever the borrows between the lanes of the intermediate
        // values. The range decoder is a chain of dependent operations that bounds the speed of the loops: the terms are
        // grouped so that the products go through as few of them as possible
        var products = cur0 | (cur1 << 16) | (cur2 << 32);
        var widths = (((state.Range >> WindowValueShift) + (One * Av1Constants.EcMinProb) - (4 * Av1Constants.EcMinProb)) - products) + (products << 16);

        // The adaptation of Av1Cdf.Update with the rate of 4 symbols: the lanes below the symbol lose value >> rate, the
        // others gain (32768 - value) >> rate, which is 0 for the last one
        if (adapts)
        {
            uint counter = unsafe(Unsafe.Add(ref cdf, 4));

            // The counter is at most 32: the rate is 5, 6 from 16 and 7 at 32. The mask has the bits of the lanes that a shift
            // by the rate leaves, which the next lane does not write: 11, 10 or 9 bits. A context is often the one of the
            // previous symbol, so this is also a chain: both results are computed before the symbol is known
            const ulong ShiftedBits = One * 0x07FF;
            var step = (int)(counter >> 4);
            var mask = (ShiftedBits >> step) & ShiftedBits;
            var increased = values + ((inverse >> (5 + step)) & mask);
            var decreased = values - ((values >> (5 + step)) & mask);
            WriteLanes(ref cdf, increased ^ ((increased ^ decreased) & ((ulong.MaxValue >> 16) >> shift)));
            unsafe
            {
                Unsafe.Add(ref cdf, 4) = (ushort)(counter + 1 - (counter >> 5));
            }
        }

        // Renormalize: cur of the symbol, its product plus EC_MIN_PROB for each symbol after it, is subtracted. The C#
        // compiler masks the shift counts: 64 + count, the same shift, keeps the JIT from computing the mask of a count once
        // for its two uses, one more operation on the chain, where the instruction needs none
        var width = widths << shift;
        var bits = BitOperations.LeadingZeroCount(width);
        state.Range = (width & UpperLane) << bits;
        state.Window = (state.Window - ((products << (64 + shift)) & UpperLane) - ((ulong)(uint)shift << (WindowValueShift - 4 + MinProbShift))) << (64 + bits);
        state.Count -= bits;
        if (state.Count < WindowRefillThreshold)
            Refill(ref state);

        return 3 - remaining;
    }

    /// <summary>Gets a value indicating whether the symbols adapt their distributions.</summary>
    public bool AdaptsDistributions => !_disableCdfUpdate;

    // 4 values, the first one in the low 16 bits
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ReadLanes(ref ushort values)
    {
        var lanes = unsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<ushort, byte>(ref values)));
        return BitConverter.IsLittleEndian ? lanes : ReverseLanes(lanes);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteLanes(ref ushort values, ulong lanes)
    {
        unsafe
        {
            Unsafe.WriteUnaligned(ref Unsafe.As<ushort, byte>(ref values), BitConverter.IsLittleEndian ? lanes : ReverseLanes(lanes));
        }
    }

    private static ulong ReverseLanes(ulong lanes) => (lanes << 48) | ((lanes & 0xFFFF_0000) << 16) | ((lanes >> 16) & 0xFFFF_0000) | (lanes >> 48);

    /// <summary>
    /// <see cref="ReadSymbol"/> for a distribution of 2 to 8 symbols, on a state copied by <see cref="Save"/>, with a branch on
    /// whether the symbol is the first one: for the syntax elements whose first symbol is by far the most frequent one.
    /// <paramref name="cdf"/> is the first of the <paramref name="symbolCount"/> + 1 values of the distribution, which the caller
    /// proves to be in its array, and <paramref name="adapts"/> is <see cref="AdaptsDistributions"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadFrequentFirstSymbol(ref State state, ref ushort cdf, int symbolCount, bool adapts)
    {
        var value = (uint)(state.Window >> WindowValueShift);
        var range = (uint)(state.Range >> WindowValueShift);
        var scale = range >> 8;
        var minimum = Av1Constants.EcMinProb * (uint)(symbolCount - 1);
        var cur = ((scale * (((1u << 15) - cdf) >> Av1Constants.EcProbShift)) >> (7 - Av1Constants.EcProbShift)) + minimum;
        var prev = range;
        var symbol = 0;

        // The value of the last symbol is 32768, whose cur is 0: the loop ends at it at the latest
        while (value < cur)
        {
            symbol++;
            minimum -= Av1Constants.EcMinProb;
            prev = cur;
            cur = symbol == symbolCount - 1 ? 0 : ((scale * (((1u << 15) - unsafe(Unsafe.Add(ref cdf, symbol))) >> Av1Constants.EcProbShift)) >> (7 - Av1Constants.EcProbShift)) + minimum;
        }

        if (adapts)
            Av1Cdf.UpdateSmall(ref cdf, symbolCount, symbol);

        // prev - cur is 1 to 65535: 15 - Log2( prev - cur )
        var bits = BitOperations.LeadingZeroCount(prev - cur) - 16;
        state.Range = (ulong)(prev - cur) << (WindowValueShift + bits);
        state.Window = (state.Window - ((ulong)cur << WindowValueShift)) << bits;
        state.Count -= bits;
        if (state.Count < WindowRefillThreshold)
            Refill(ref state);

        return symbol;
    }

    /// <summary><see cref="ReadBool"/> on a state copied by <see cref="Save"/>, without a branch on the decoded bit.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadBoolBranchless(ref State state)
    {
        var value = (uint)(state.Window >> WindowValueShift);
        var range = (uint)(state.Range >> WindowValueShift);
        var cur = (((range >> 8) * ((1 << 14) >> Av1Constants.EcProbShift)) >> (7 - Av1Constants.EcProbShift)) + Av1Constants.EcMinProb;
        var bit = value < cur ? 1 : 0;
        var mask = (uint)-bit;

        // 1: the range becomes cur and nothing is subtracted; 0: range - cur, and cur is subtracted
        var newRange = (range - cur) + (mask & ((2 * cur) - range));

        // newRange is 1 to 65535: 15 - Log2( newRange )
        var bits = BitOperations.LeadingZeroCount(newRange) - 16;
        state.Range = (ulong)newRange << (WindowValueShift + bits);
        state.Window = (state.Window - ((ulong)(cur & ~mask) << WindowValueShift)) << bits;
        state.Count -= bits;
        if (state.Count < WindowRefillThreshold)
            Refill(ref state);

        return bit;
    }

    /// <summary>Decodes a bit with equal probabilities (<c>read_bool()</c>, section 8.2.3).</summary>
    public int ReadBool()
    {
        // read_symbol with the distribution { 1 << 14, 1 << 15, 0 }, which is not adapted
        var value = (uint)(_window >> WindowValueShift);
        var range = _range;
        var cur = (((range >> 8) * ((1 << 14) >> Av1Constants.EcProbShift)) >> (7 - Av1Constants.EcProbShift)) + Av1Constants.EcMinProb;
        if (value < cur)
        {
            Renormalize(cur, 0);
            return 1;
        }

        Renormalize(range - cur, cur);
        return 0;
    }

    /// <summary>Decodes an unsigned number of <paramref name="count"/> equiprobable bits, most significant first (<c>L(n)</c>, section 8.2.5).</summary>
    public int ReadLiteral(int count)
    {
        var x = 0;
        var state = Save();
        for (var i = 0; i < count; i++)
        {
            x = (2 * x) + ReadBoolBranchless(ref state);
        }

        Restore(state);
        return x;
    }

    /// <summary>Decodes a number in the range 0 to <paramref name="valueCount"/> - 1 with the non-symmetric encoding (<c>NS(n)</c>, section 4.10.10).</summary>
    public int ReadNonSymmetric(int valueCount)
    {
        var w = BitOperations.Log2((uint)valueCount) + 1;
        var m = (1 << w) - valueCount;
        var v = ReadLiteral(w - 1);
        if (v < m)
            return v;

        var extraBit = ReadLiteral(1);
        return (v << 1) - m + extraBit;
    }

    // SymbolRange = newRange and SymbolValue -= subtracted, then both are scaled until the range has 16 bits again
    private void Renormalize(uint newRange, uint subtracted)
    {
        var bits = 15 - BitOperations.Log2(newRange);
        _window = (_window - ((ulong)subtracted << WindowValueShift)) << bits;
        _range = newRange << bits;
        _count -= bits;
        if (_count < WindowRefillThreshold)
            Refill();
    }

    private void Refill()
    {
        _window = RefillWindow(_window, _count);
        _count += (WindowValueShift - _count) & ~7;
    }

    // The window and the count of a state stay in registers when they are not given by reference to a method that is not inlined
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Refill(ref State state)
    {
        state.Window = RefillWindow(state.Window, state.Count);
        state.Count += (WindowValueShift - state.Count) & ~7;
    }

    // The window with the whole bytes that fit under its count bits. A byte after the end of the data is a byte of zero bits,
    // which are one bits in the inverted window. Inlined: a call would spill the values of the loops that keep a state in
    // registers
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ulong RefillWindow(ulong window, int count)
    {
        var position = _position;
        _position = position + ((WindowValueShift - count) >> 3);
        if (position <= _end - sizeof(ulong))
        {
            // The bits under the last whole byte are set again by the next refill
            return window | (~BinaryPrimitives.ReadUInt64BigEndian(_data.AsSpan(position)) >> (64 - WindowValueShift + count));
        }

        for (; count <= WindowValueShift - 8; count += 8)
        {
            var next = position < _end ? _data[position] : 0;
            position++;
            window |= (ulong)(byte)~next << (WindowValueShift - 8 - count);
        }

        return window;
    }

    /// <summary>The state of the range decoder: the window of bits, its count, and the range in the 16 upper bits (the others are zero).</summary>
    [StructLayout(LayoutKind.Auto)]
    internal struct State
    {
        public ulong Window;
        public int Count;
        public ulong Range;
    }
}
