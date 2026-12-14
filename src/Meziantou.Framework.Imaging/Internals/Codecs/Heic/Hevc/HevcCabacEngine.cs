using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The registers of the arithmetic decoding engine of <see cref="HevcCabacDecoder"/> (clause 9.3.4.3), aligned to the most
/// significant bits of 64-bit values: <c>ivlCurrRange</c> and <c>ivlOffset</c> start at the bit <see cref="Scale"/>, and
/// the bits that the specification has not read yet follow <c>ivlOffset</c>. A comparison needs no shift, and a
/// renormalization moves both values by the same number of bits.
/// </summary>
/// <remarks>
/// The decoder keeps them in a field, which every bin reads and writes. A loop that decodes many bins works on a local copy
/// of <see cref="HevcCabacDecoder.Engine"/> instead, and stores it back (<see cref="HevcCabacDecoder.EndReadAhead"/>) before
/// anything else decodes through the decoder or reads its position. The JIT keeps the copy in registers in a method that
/// calls nothing while it decodes: such a method reads the data with <see cref="RefillUnchecked"/>.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal struct HevcCabacEngine
{
    /// <summary>The position of the least significant bit of <c>ivlCurrRange</c> and <c>ivlOffset</c>.</summary>
    public const int Scale = 54;

    /// <summary><c>ivlCurrRange</c>, shifted by <see cref="Scale"/>.</summary>
    public ulong Range;

    /// <summary><c>ivlOffset</c>, shifted by <see cref="Scale"/>, followed by the bits that the specification has not read yet.</summary>
    public ulong Offset;

    /// <summary>The number of bits that follow <c>ivlOffset</c> in <see cref="Offset"/>: negative when <c>ivlOffset</c> itself needs bits.</summary>
    public int ExtraBits;

    /// <summary>The position in the data of the byte that follows the bits of <see cref="Offset"/>.</summary>
    public int Position;

    /// <summary>
    /// Decodes a bin with a context variable (clause 9.3.4.3.2 "Arithmetic decoding process for a binary decision"), with
    /// masks instead of branches: the value of many bins, such as <c>sig_coeff_flag</c>, is hard to predict, and a
    /// mispredicted branch costs more than the work of both paths. The caller refills the registers when
    /// <see cref="ExtraBits"/> is negative after it, before the next bin.
    /// </summary>
    /// <param name="context">The context variable: a byte less than 128.</param>
    /// <param name="transitions">The first item of <see cref="HevcCabacTables.Transitions"/>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int DecodeDecision(ref byte context, ref ulong transitions)
    {
        Debug.Assert(context < 128);
        uint state = context;

        // rangeTabLps[ pStateIdx ][ qRangeIdx ], in place for this shift: qRangeIdx is in the bits 6 and 7 of ivlCurrRange
        var transition = unsafe(Unsafe.Add(ref transitions, state));
        var lpsRange = (transition << ((int)(Range >> (Scale + 3)) & 24)) & (0xFFUL << Scale);
        var mpsRange = Range - lpsRange;

        // All the bits are set when the bin is the most probable symbol: ivlOffset < ivlCurrRange. Both values are less
        // than 2^63, so that the sign of the difference is the one of the comparison
        var difference = Offset - mpsRange;
        var mps = (ulong)((long)difference >> 63);

        // Clause 9.3.4.3.3 "Renormalization process in the arithmetic decoding engine", of both ranges before the selection:
        // the range of the most probable symbol needs one bit at most
        var mpsShift = (int)(mpsRange >> 62) ^ 1;
        var lpsShift = BitOperations.LeadingZeroCount(lpsRange) - 1;
        var shift = lpsShift ^ ((lpsShift ^ mpsShift) & (int)mps);
        Range = ((mpsRange << mpsShift) & mps) | ((lpsRange << lpsShift) & ~mps);
        Offset = (difference + (mpsRange & mps)) << shift;
        ExtraBits -= shift;

        // Clause 9.3.4.3.2.2 "State transition process"
        context = (byte)(transition >> ((int)~mps & 8));
        return (int)(state ^ ~(uint)mps) & 1;
    }

    /// <summary>
    /// <see cref="DecodeDecision(ref byte, ref ulong)"/> for a run of bins that have the same context variable, whose item of
    /// <see cref="HevcCabacTables.Transitions"/> stays in <paramref name="transition"/>: a bin does not wait for the store of
    /// the context variable by the bin before it, then for two loads. The items of both outcomes are loaded while the bin is
    /// decoded. The caller stores the context variable after the run (<see cref="GetContext"/>).
    /// </summary>
    /// <param name="transition">The item of the context variable, replaced by the one of its next value.</param>
    /// <param name="transitions">The first item of <see cref="HevcCabacTables.Transitions"/>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int DecodeDecision(ref ulong transition, ref ulong transitions)
    {
        var current = transition;
        var lpsRange = (current << ((int)(Range >> (Scale + 3)) & 24)) & (0xFFUL << Scale);
        var mpsRange = Range - lpsRange;
        var difference = Offset - mpsRange;
        var mps = (ulong)((long)difference >> 63);
        var mpsShift = (int)(mpsRange >> 62) ^ 1;
        var lpsShift = BitOperations.LeadingZeroCount(lpsRange) - 1;
        var shift = lpsShift ^ ((lpsShift ^ mpsShift) & (int)mps);
        Range = ((mpsRange << mpsShift) & mps) | ((lpsRange << lpsShift) & ~mps);
        Offset = (difference + (mpsRange & mps)) << shift;
        ExtraBits -= shift;
        var mpsTransition = unsafe(Unsafe.Add(ref transitions, (uint)(byte)current));
        var lpsTransition = unsafe(Unsafe.Add(ref transitions, (uint)(byte)(current >> 8)));
        transition = lpsTransition ^ ((lpsTransition ^ mpsTransition) & mps);
        return (int)((uint)(current >> 16) ^ ~(uint)mps) & 1;
    }

    /// <summary>Gets the context variable of an item of <see cref="HevcCabacTables.Transitions"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte GetContext(ulong transition) => (byte)(transition >> 16);

    /// <summary>
    /// Reads the 6 bytes that follow the bits of <see cref="Offset"/> when <see cref="ExtraBits"/> is negative, without
    /// checking the end of the data: between <see cref="HevcCabacDecoder.BeginReadAhead"/> and
    /// <see cref="HevcCabacDecoder.EndReadAhead"/> only.
    /// </summary>
    /// <param name="data">The first byte of the data.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RefillUnchecked(ref byte data)
    {
        if (ExtraBits < 0)
        {
            // A renormalization moves the registers by 7 bits at most: the first bit that is missing is below the bit 62
            var bytes = ReadBigEndian(ref unsafe(Unsafe.Add(ref data, Position))) >> 16;
            Offset |= bytes << (Scale - 48 - ExtraBits);
            ExtraBits += 48;
            Position += 6;
        }
    }

    /// <summary>
    /// Reads the bytes that follow the bits of <see cref="Offset"/> until it has at least <see cref="BypassBits"/> of them,
    /// like <see cref="RefillUnchecked"/>: <see cref="ExtraBits"/> must not be negative.
    /// </summary>
    /// <param name="data">The first byte of the data.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void FillUnchecked(ref byte data)
    {
        Debug.Assert(ExtraBits is >= 0 and <= Scale);

        // The bits of the last byte, which does not fit, are read again by the next refill: they do not change
        Offset |= (ReadBigEndian(ref unsafe(Unsafe.Add(ref data, Position))) >> (64 - Scale)) >> ExtraBits;
        var count = (Scale - ExtraBits) >> 3;
        Position += count;
        ExtraBits += count << 3;
    }

    /// <summary>The number of bits that follow <c>ivlOffset</c> after <see cref="FillUnchecked"/>, at least.</summary>
    public const int BypassBits = Scale - 7;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ReadBigEndian(ref byte source)
    {
        var value = unsafe(Unsafe.ReadUnaligned<ulong>(ref source));
        return BitConverter.IsLittleEndian ? BinaryPrimitives.ReverseEndianness(value) : value;
    }
}
