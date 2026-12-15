using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The adaptation of a cumulative distribution after one of its symbols is coded (AV1 specification, section 8.2.6
/// "Symbol decoding process"). The symbol decoder and the symbol encoder adapt their distributions with the same method, so
/// that both sides keep the same probabilities.
/// </summary>
internal static class Av1Cdf
{
    /// <summary>
    /// Adapts <paramref name="cdf"/>, the cumulative values of N symbols followed by the adaptation counter, to the coding of
    /// <paramref name="symbol"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Update(Span<ushort> cdf, int symbol)
    {
        if (Vector128.IsHardwareAccelerated && cdf.Length > 4)
        {
            UpdateVector(cdf, symbol);
        }
        else
        {
            UpdateScalar(cdf, symbol);
        }
    }

    /// <summary>The scalar reference of <see cref="Update"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void UpdateScalar(Span<ushort> cdf, int symbol)
    {
        var n = cdf.Length - 1;
        var counter = cdf[n];
        var rate = 3 + (counter > 15 ? 1 : 0) + (counter > 31 ? 1 : 0) + Math.Min(BitOperations.Log2((uint)n), 2);
        for (var i = 0; i < n - 1; i++)
        {
            // tmp is 0 before the coded symbol and 32768 from it
            if (i < symbol)
            {
                cdf[i] -= (ushort)(cdf[i] >> rate);
            }
            else
            {
                cdf[i] += (ushort)(((1 << 15) - cdf[i]) >> rate);
            }
        }

        if (counter < 32)
            cdf[n] = (ushort)(counter + 1);
    }

    // Update for at least 4 symbols: groups of 8 and 4 values, then the last ones. The last value of a distribution is 32768,
    // which the adaptation of the symbols from the coded one does not change: a group may include it
    private static void UpdateVector(Span<ushort> cdf, int symbol)
    {
        var n = cdf.Length - 1;
        int counter = cdf[n];

        // The counter is at most 32: the rate is 5, 6 from 16 and 7 at 32
        var rate = 5 + (counter >> 4);
        var position = Vector128.Create((short)0, 1, 2, 3, 4, 5, 6, 7);
        var coded = Vector128.Create((short)symbol);
        var i = 0;
        for (; i <= n - Vector128<ushort>.Count; i += Vector128<ushort>.Count)
        {
            var values = Vector128.Create(cdf[i..]);
            Adapt(values, Vector128.LessThan(position, coded), rate).CopyTo(cdf[i..]);
            position += Vector128.Create((short)Vector128<ushort>.Count);
        }

        if (i <= n - 4)
        {
            var group = cdf.Slice(i, 4);
            var values = Vector128.CreateScalar(unsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<ushort, byte>(ref group[0])))).AsUInt16();
            var adapted = Adapt(values, Vector128.LessThan(position, coded), rate).AsUInt64().ToScalar();
            unsafe
            {
                Unsafe.WriteUnaligned(ref Unsafe.As<ushort, byte>(ref group[0]), adapted);
            }

            i += 4;
        }

        for (; i < n - 1; i++)
        {
            int value = cdf[i];
            cdf[i] = (ushort)(i < symbol ? value - (value >> rate) : value + (((1 << 15) - value) >> rate));
        }

        cdf[n] = (ushort)(counter + 1 - (counter >> 5));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> Adapt(Vector128<ushort> values, Vector128<short> isBeforeSymbol, int rate)
    {
        var increased = values + Vector128.ShiftRightLogical(Vector128.Create((ushort)(1 << 15)) - values, rate);
        var decreased = values - Vector128.ShiftRightLogical(values, rate);
        return Vector128.ConditionalSelect(isBeforeSymbol.AsUInt16(), decreased, increased);
    }

    /// <summary>
    /// <see cref="Update"/> for a distribution of 2 to 8 symbols whose first symbol is by far the most frequent one.
    /// <paramref name="cdf"/> is the first of the <paramref name="symbolCount"/> + 1 values of the distribution, which the caller
    /// proves to be in its array.
    /// </summary>
    // The values are read and written by groups that do not overlap, so that the next update of a distribution reads the
    // groups as they were stored: the processor forwards them from the pending stores. The values of a group are the 16-bit
    // lanes of an integer: each one is at most 32768, so no addition carries from a lane to the next one
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void UpdateSmall(ref ushort cdf, int symbolCount, int symbol)
    {
        unsafe
        {
            if (symbol != 0)
            {
                UpdateScalar(MemoryMarshal.CreateSpan(ref cdf, symbolCount + 1), symbol);
                return;
            }

            uint counter = Unsafe.Add(ref cdf, symbolCount);
            Unsafe.Add(ref cdf, symbolCount) = (ushort)(counter + 1 - (counter >> 5));
            var step = (int)(counter >> 4);
            if (symbolCount < 4)
            {
                // The rate is 4 and the 2 steps; the first value, then the second one, 32768 for 2 symbols
                cdf = (ushort)(cdf + (((1u << 15) - cdf) >> (4 + step)));
                if (symbolCount is 3)
                {
                    ref var second = ref Unsafe.Add(ref cdf, 1);
                    second = (ushort)(second + (((1u << 15) - second) >> (4 + step)));
                }

                return;
            }

            // The bits of the lanes that a shift by the rate (5 and the 2 steps) leaves, which the next lane does not write
            const ulong One = 0x0001_0001_0001_0001;
            const ulong ShiftedBits = One * 0x07FF;
            var mask = (ShiftedBits >> step) & ShiftedBits;
            ref var first4 = ref Unsafe.As<ushort, byte>(ref cdf);
            var values = Unsafe.ReadUnaligned<ulong>(ref first4);
            Unsafe.WriteUnaligned(ref first4, values + ((((One << 15) - values) >> (5 + step)) & mask));
            if (symbolCount > 5)
            {
                ref var next = ref Unsafe.Add(ref first4, 8);
                if (symbolCount is 8)
                {
                    values = Unsafe.ReadUnaligned<ulong>(ref next);
                    Unsafe.WriteUnaligned(ref next, values + ((((One << 15) - values) >> (5 + step)) & mask));
                }
                else
                {
                    // The last value is 32768: 2 lanes are enough for 6 and 7 symbols
                    var pair = Unsafe.ReadUnaligned<uint>(ref next);
                    Unsafe.WriteUnaligned(ref next, pair + (((0x8000_8000u - pair) >> (5 + step)) & (uint)mask));
                }
            }
        }
    }
}
