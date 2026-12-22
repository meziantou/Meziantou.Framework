using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Compression.Internals.Ppmd;

/// <summary>
/// The memory of a PPMd model: one byte array that holds the text area and the 12-byte units of the sub-allocator, addressed
/// by 32-bit offsets (0 is the null reference). Every access checks that the structure lies inside the array, so an
/// inconsistent model reports an <see cref="InvalidDataException"/> instead of reading out of bounds.
/// </summary>
internal static class PpmdMemory
{
    public const int UnitSize = 12;
    public const int NumIndexes = 38;

    /// <summary>The number of units of each block size index (Indx2Units).</summary>
    public static readonly byte[] IndexToUnits = CreateIndexToUnits();

    /// <summary>The block size index of each number of units minus one, from 1 to 128 units (Units2Indx).</summary>
    public static readonly byte[] UnitsToIndex = CreateUnitsToIndex();

    /// <summary>Gets the offset of the memory of a model in its array.</summary>
    public static uint GetAlignOffset(uint size) => 4 - (size & 3);

    /// <summary>Gets the length of the array of a model: its align offset + <paramref name="size"/> + one spare unit.</summary>
    public static ulong GetLength(uint size) => (ulong)GetAlignOffset(size) + size + UnitSize;

    /// <summary>Allocates the memory of a model: <paramref name="alignOffset"/> + <paramref name="size"/> + one spare unit.</summary>
    /// <remarks>The array can be longer when it comes from <paramref name="pool"/>, and its content is then not zero.</remarks>
    public static byte[] Allocate(uint size, PpmdMemoryPool? pool, out uint alignOffset)
    {
        alignOffset = GetAlignOffset(size);
        var length = GetLength(size);
        if (length > (ulong)Array.MaxLength)
            throw new InvalidDataException($"The PPMd memory size ({size} bytes) is not supported.");

        return pool is null ? new byte[length] : pool.Rent((int)length);
    }

    /// <summary>
    /// Returns a reference to the <typeparamref name="T"/> at <paramref name="offset"/>, after checking that all its bytes lie
    /// inside <paramref name="memory"/>: the reference never escapes the array.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref T At<T>(byte[] memory, uint offset)
        where T : unmanaged
    {
        if (offset > (uint)memory.Length - (uint)Unsafe.SizeOf<T>())
            ThrowCorrupted();

        unsafe
        {
            return ref Unsafe.As<byte, T>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(memory), (nint)offset));
        }
    }

    /// <summary>
    /// Returns the <paramref name="count"/> states at <paramref name="offset"/>, after checking that all their bytes lie inside
    /// <paramref name="memory"/>, so that the loops over the states of a context check the bounds once.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Span<PpmdState> States(byte[] memory, uint offset, int count)
    {
        if ((ulong)offset + ((ulong)(uint)count * (uint)Unsafe.SizeOf<PpmdState>()) > (uint)memory.Length)
            ThrowCorrupted();

        unsafe
        {
            return MemoryMarshal.CreateSpan(ref Unsafe.As<byte, PpmdState>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(memory), (nint)offset)), count);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SwapStates(ref PpmdState s1, ref PpmdState s2) => (s1, s2) = (s2, s1);

    /// <summary>Returns the offset of the state of <paramref name="symbol"/>, which is one of the <paramref name="count"/> states at <paramref name="offset"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint FindState(byte[] memory, uint offset, int count, byte symbol)
    {
        var states = States(memory, offset, count);
        unsafe
        {
            ref var state = ref MemoryMarshal.GetReference(states);
            for (var i = states.Length; i > 0; i--)
            {
                if (state.Symbol == symbol)
                    return offset;

                state = ref Unsafe.Add(ref state, 1);
                offset += (uint)Unsafe.SizeOf<PpmdState>();
            }
        }

        ThrowCorrupted();
        return 0;
    }

    /// <summary>Finds <paramref name="symbol"/> after the first state, and adds the frequencies of the states before it to <paramref name="sum"/>.</summary>
    /// <returns>The index of the state, or -1 when the symbol is not in the states.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FindAfterFirst(Span<PpmdState> states, int symbol, ref uint sum)
    {
        var total = sum;
        unsafe
        {
            ref var state = ref MemoryMarshal.GetReference(states);
            for (var i = 1; i < states.Length; i++)
            {
                state = ref Unsafe.Add(ref state, 1);
                if (state.Symbol == symbol)
                {
                    sum = total;
                    return i;
                }

                total += state.Freq;
            }
        }

        sum = total;
        return -1;
    }

    /// <summary>
    /// Finds <paramref name="symbol"/>, which is not masked, and adds the frequencies of the states before it that are not masked
    /// to <paramref name="sum"/>. The states before it are then masked.
    /// </summary>
    /// <param name="states">The states of a context.</param>
    /// <param name="charMask">The 256 masks: 0xFF for the symbols that are not masked, and 0 for the masked ones.</param>
    /// <param name="symbol">The symbol, or -1 for the end marker.</param>
    /// <param name="sum">The sum of the frequencies.</param>
    /// <returns>The index of the state, or -1 when the symbol is not in the states.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FindAndMask(Span<PpmdState> states, byte[] charMask, int symbol, out uint sum)
    {
        ref var masks = ref charMask.AsSpan(0, 256)[0];
        uint total = 0;
        unsafe
        {
            ref var state = ref MemoryMarshal.GetReference(states);
            for (var i = 0; i < states.Length; i++)
            {
                uint current = state.Symbol;
                if (current == (uint)symbol)
                {
                    sum = total;
                    return i;
                }

                // The mask of a masked symbol is 0: its frequency is not added
                ref var mask = ref Unsafe.Add(ref masks, (nint)current);
                total += state.Freq & (uint)mask;
                mask = 0;
                state = ref Unsafe.Add(ref state, 1);
            }
        }

        sum = total;
        return -1;
    }

    /// <summary>Returns the sum of the frequencies of the states that are not masked.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint SumNotMasked(Span<PpmdState> states, byte[] charMask)
    {
        ref var masks = ref charMask.AsSpan(0, 256)[0];
        uint sum = 0;
        uint sum2 = 0;
        unsafe
        {
            ref var state = ref MemoryMarshal.GetReference(states);
            var count = states.Length;
            for (; count >= 2; count -= 2)
            {
                ref var next = ref Unsafe.Add(ref state, 1);
                sum += state.Freq & (uint)Unsafe.Add(ref masks, (nint)state.Symbol);
                sum2 += next.Freq & (uint)Unsafe.Add(ref masks, (nint)next.Symbol);
                state = ref Unsafe.Add(ref state, 2);
            }

            if (count > 0)
            {
                sum += state.Freq & (uint)Unsafe.Add(ref masks, (nint)state.Symbol);
            }
        }

        return sum + sum2;
    }

    /// <summary>Sets the 256 masks: no symbol is masked.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ResetMask(byte[] charMask)
    {
        ref var masks = ref charMask.AsSpan(0, 256)[0];
        unsafe
        {
            for (nuint i = 0; i < 256; i += 64)
            {
                Vector512<byte>.AllBitsSet.StoreUnsafe(ref masks, i);
            }
        }
    }

    /// <summary>Masks the symbols of the states.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Mask(Span<PpmdState> states, byte[] charMask)
    {
        ref var masks = ref charMask.AsSpan(0, 256)[0];
        foreach (ref readonly var state in states)
        {
            unsafe
            {
                Unsafe.Add(ref masks, (nint)state.Symbol) = 0;
            }
        }
    }

    /// <summary>Copies <paramref name="units"/> units (MyMem12Cpy).</summary>
    public static void CopyUnits(byte[] memory, uint destination, uint source, uint units)
    {
        var length = units * UnitSize;
        if ((ulong)destination + length > (uint)memory.Length || (ulong)source + length > (uint)memory.Length)
            ThrowCorrupted();

        memory.AsSpan((int)source, (int)length).CopyTo(memory.AsSpan((int)destination, (int)length));
    }

    [DoesNotReturn]
    public static void ThrowCorrupted() => throw new InvalidDataException("The PPMd data is corrupted.");

    private static byte[] CreateIndexToUnits()
    {
        var result = new byte[NumIndexes];
        for (int i = 0, k = 0; i < NumIndexes; i++)
        {
            var step = i >= 12 ? 4 : (i >> 2) + 1;
            k += step;
            result[i] = (byte)k;
        }

        return result;
    }

    private static byte[] CreateUnitsToIndex()
    {
        var result = new byte[128];
        for (int i = 0, k = 0; i < NumIndexes; i++)
        {
            var step = i >= 12 ? 4 : (i >> 2) + 1;
            do
            {
                result[k++] = (byte)i;
            }
            while (--step != 0);
        }

        return result;
    }
}
