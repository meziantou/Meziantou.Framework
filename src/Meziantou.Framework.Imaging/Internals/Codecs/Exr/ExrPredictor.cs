using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The byte reordering and the delta predictor that RLE, ZIPS and ZIP apply to the uncompressed data of a chunk
/// (compression notes, section 2): the bytes at even offsets, then the bytes at odd offsets, each byte stored as its
/// difference with the previous one plus 128, modulo 256.
/// </summary>
/// <remarks>
/// <see cref="EncodeScalar"/> and <see cref="DecodeScalar"/> are the reference; the vector paths (16 or 32 bytes at a time) give
/// the same bytes: the arithmetic is modulo 256 and the reordering moves bytes.
/// </remarks>
internal static class ExrPredictor
{
    private static bool UseVectors => BitConverter.IsLittleEndian && (AdvSimd.Arm64.IsSupported || Ssse3.IsSupported);

    /// <summary>Reorders and predicts the bytes of a chunk.</summary>
    /// <param name="source">The uncompressed data.</param>
    /// <param name="destination">Receives the transformed bytes (as many as <paramref name="source"/>).</param>
    public static void Encode(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (!UseVectors || source.Length < 2 * Vector128<byte>.Count)
        {
            EncodeScalar(source, destination);
            return;
        }

        var length = source.Length;
        destination = destination[..length];
        var half = (length + 1) / 2;
        var pairs = length / 2;
        ref var src = ref unsafe(MemoryMarshal.GetReference(source));
        ref var dst = ref unsafe(MemoryMarshal.GetReference(destination));
        ref var odd = ref unsafe(Unsafe.Add(ref dst, half));
        nuint k = 0;
        for (; k + (nuint)Vector128<byte>.Count <= (nuint)pairs; k += (nuint)Vector128<byte>.Count)
        {
            var low = unsafe(Vector128.LoadUnsafe(ref src, 2 * k));
            var high = unsafe(Vector128.LoadUnsafe(ref src, (2 * k) + (nuint)Vector128<byte>.Count));
            Deinterleave(low, high, out var even, out var odds);
            unsafe { even.StoreUnsafe(ref dst, k); }
            unsafe { odds.StoreUnsafe(ref odd, k); }
        }

        for (; k < (nuint)pairs; k++)
        {
            unsafe { Unsafe.Add(ref dst, k) = Unsafe.Add(ref src, 2 * k); }
            unsafe { Unsafe.Add(ref odd, k) = Unsafe.Add(ref src, (2 * k) + 1); }
        }

        if ((length & 1) != 0)
        {
            destination[half - 1] = source[length - 1];
        }

        // Backward, so that each difference reads the bytes before it unchanged
        var bias = Vector128.Create((byte)128);
        var i = length - Vector128<byte>.Count;
        for (; i >= 1; i -= Vector128<byte>.Count)
        {
            var current = unsafe(Vector128.LoadUnsafe(ref dst, (nuint)i));
            var previous = unsafe(Vector128.LoadUnsafe(ref dst, (nuint)(i - 1)));
            unsafe { (current - previous + bias).StoreUnsafe(ref dst, (nuint)i); }
        }

        for (i += Vector128<byte>.Count - 1; i > 0; i--)
        {
            destination[i] = (byte)(destination[i] - destination[i - 1] + 128);
        }
    }

    /// <summary>The scalar reference of <see cref="Encode"/>.</summary>
    /// <param name="source">The uncompressed data.</param>
    /// <param name="destination">Receives the transformed bytes (as many as <paramref name="source"/>).</param>
    internal static void EncodeScalar(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var length = source.Length;
        var half = (length + 1) / 2;
        for (var k = 0; k < half; k++)
        {
            destination[k] = source[2 * k];
        }

        for (var k = 0; k < length / 2; k++)
        {
            destination[half + k] = source[(2 * k) + 1];
        }

        // Backward, so that each difference reads the byte before it unchanged
        for (var i = length - 1; i > 0; i--)
        {
            destination[i] = (byte)(destination[i] - destination[i - 1] + 128);
        }
    }

    /// <summary>Undoes <see cref="Encode"/>.</summary>
    /// <param name="source">The transformed bytes; they hold unspecified data after.</param>
    /// <param name="destination">Receives the uncompressed data (as many bytes as <paramref name="source"/>).</param>
    /// <remarks>
    /// Each byte is the sum modulo 256 of the first byte and of the differences up to it. The last sum of the bytes at even
    /// offsets, which the sums of the bytes at odd offsets start from, is computed first: the two halves are then summed and
    /// interleaved in one pass.
    /// </remarks>
    public static void Decode(Span<byte> source, Span<byte> destination)
    {
        if (!UseVectors || source.Length < 2 * Vector128<byte>.Count)
        {
            DecodeScalar(source, destination);
            return;
        }

        var length = source.Length;
        destination = destination[..length];
        var half = (length + 1) / 2;
        var pairs = (nuint)(length / 2);
        ref var src = ref unsafe(MemoryMarshal.GetReference(source));
        ref var odd = ref unsafe(Unsafe.Add(ref src, half));
        ref var dst = ref unsafe(MemoryMarshal.GetReference(destination));

        // The bytes before the first one of each half: 128, which leaves the first byte as it is, and the last even byte
        var previousEven = (byte)128;
        var previousOdd = (byte)(128 + SumDifferences(source[..half]));
        nuint k = 0;
        if (Avx2.IsSupported && pairs >= (nuint)Vector256<byte>.Count)
        {
            var even = Vector256.Create(previousEven);
            var odds = Vector256.Create(previousOdd);
            for (; k + (nuint)Vector256<byte>.Count <= pairs; k += (nuint)Vector256<byte>.Count)
            {
                var evenSums = SumPrefixes(unsafe(Vector256.LoadUnsafe(ref src, k)));
                var oddSums = SumPrefixes(unsafe(Vector256.LoadUnsafe(ref odd, k)));
                var a = evenSums + even;
                var b = oddSums + odds;
                even += BroadcastLast(evenSums);
                odds += BroadcastLast(oddSums);
                var low = Avx2.UnpackLow(a, b);
                var high = Avx2.UnpackHigh(a, b);
                unsafe { Avx2.Permute2x128(low, high, 0x20).StoreUnsafe(ref dst, 2 * k); }
                unsafe { Avx2.Permute2x128(low, high, 0x31).StoreUnsafe(ref dst, (2 * k) + (nuint)Vector256<byte>.Count); }
            }

            previousEven = even.ToScalar();
            previousOdd = odds.ToScalar();
        }

        if (k + (nuint)Vector128<byte>.Count <= pairs)
        {
            var even = Vector128.Create(previousEven);
            var odds = Vector128.Create(previousOdd);
            for (; k + (nuint)Vector128<byte>.Count <= pairs; k += (nuint)Vector128<byte>.Count)
            {
                var evenSums = SumPrefixes(unsafe(Vector128.LoadUnsafe(ref src, k)));
                var oddSums = SumPrefixes(unsafe(Vector128.LoadUnsafe(ref odd, k)));
                Interleave(evenSums + even, oddSums + odds, out var low, out var high);
                even += Vector128.Shuffle(evenSums, Vector128.Create((byte)15));
                odds += Vector128.Shuffle(oddSums, Vector128.Create((byte)15));
                unsafe { low.StoreUnsafe(ref dst, 2 * k); }
                unsafe { high.StoreUnsafe(ref dst, (2 * k) + (nuint)Vector128<byte>.Count); }
            }

            previousEven = even.ToScalar();
            previousOdd = odds.ToScalar();
        }

        for (var i = (int)k; i < length / 2; i++)
        {
            previousEven = (byte)(previousEven + source[i] - 128);
            previousOdd = (byte)(previousOdd + source[half + i] - 128);
            destination[2 * i] = previousEven;
            destination[(2 * i) + 1] = previousOdd;
        }

        if ((length & 1) != 0)
        {
            destination[length - 1] = (byte)(previousEven + source[half - 1] - 128);
        }
    }

    /// <summary>The scalar reference of <see cref="Decode"/>.</summary>
    /// <param name="source">The transformed bytes; overwritten with the reordered bytes.</param>
    /// <param name="destination">Receives the uncompressed data (as many bytes as <paramref name="source"/>).</param>
    internal static void DecodeScalar(Span<byte> source, Span<byte> destination)
    {
        var length = source.Length;
        for (var i = 1; i < length; i++)
        {
            source[i] = (byte)(source[i - 1] + source[i] - 128);
        }

        var half = (length + 1) / 2;
        for (var k = 0; k < half; k++)
        {
            destination[2 * k] = source[k];
        }

        for (var k = 0; k < length / 2; k++)
        {
            destination[(2 * k) + 1] = source[half + k];
        }
    }

    /// <summary>Gets the sum modulo 256 of the bytes, each minus 128.</summary>
    private static byte SumDifferences(ReadOnlySpan<byte> values)
    {
        // The bytes are added modulo 256 in each lane, and an even number of 128 is 0
        ref var value = ref unsafe(MemoryMarshal.GetReference(values));
        var length = (nuint)values.Length;
        var sum = (byte)((values.Length & 1) * 128);
        nuint i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            var (sum0, sum1) = (Vector256<byte>.Zero, Vector256<byte>.Zero);
            for (; i + (2 * (nuint)Vector256<byte>.Count) <= length; i += 2 * (nuint)Vector256<byte>.Count)
            {
                sum0 += unsafe(Vector256.LoadUnsafe(ref value, i));
                sum1 += unsafe(Vector256.LoadUnsafe(ref value, i + (nuint)Vector256<byte>.Count));
            }

            sum += Vector256.Sum(sum0 + sum1);
        }
        else
        {
            var (sum0, sum1) = (Vector128<byte>.Zero, Vector128<byte>.Zero);
            for (; i + (2 * (nuint)Vector128<byte>.Count) <= length; i += 2 * (nuint)Vector128<byte>.Count)
            {
                sum0 += unsafe(Vector128.LoadUnsafe(ref value, i));
                sum1 += unsafe(Vector128.LoadUnsafe(ref value, i + (nuint)Vector128<byte>.Count));
            }

            sum += Vector128.Sum(sum0 + sum1);
        }

        foreach (var last in values[(int)i..])
        {
            sum += last;
        }

        return sum;
    }

    /// <summary>Gets, for each byte of a vector, the sum of the bytes up to it, each minus 128: the shifted copies of the vector are added for distances 1, 2, 4 and 8.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> SumPrefixes(Vector128<byte> value)
    {
        value -= Vector128.Create((byte)128);
        value += ShiftBytesUp(value, 1);
        value += ShiftBytesUp(value, 2);
        value += ShiftBytesUp(value, 4);
        value += ShiftBytesUp(value, 8);
        return value;
    }

    /// <inheritdoc cref="SumPrefixes(Vector128{byte})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<byte> SumPrefixes(Vector256<byte> value)
    {
        value -= Vector256.Create((byte)128);
        value += Avx2.ShiftLeftLogical128BitLane(value, 1);
        value += Avx2.ShiftLeftLogical128BitLane(value, 2);
        value += Avx2.ShiftLeftLogical128BitLane(value, 4);
        value += Avx2.ShiftLeftLogical128BitLane(value, 8);

        // The last sum of the low lane is added to the high lane
        var last = Avx2.Shuffle(value, Vector256.Create((byte)15));
        return value + Avx2.Permute2x128(last, last, 0x08);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<byte> BroadcastLast(Vector256<byte> value)
    {
        var last = Avx2.Shuffle(value, Vector256.Create((byte)15));
        return Avx2.Permute2x128(last, last, 0x11);
    }

    /// <summary>Moves the bytes of a vector <paramref name="count"/> lanes up (to higher indices), shifting in zeros.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [SuppressMessage("Performance", "CA1857:A constant is expected for the parameter", Justification = "The callers pass constants, which stay constants once this method is inlined.")]
    private static Vector128<byte> ShiftBytesUp(Vector128<byte> value, [ConstantExpected(Min = 1, Max = 15)] byte count)
    {
        if (Sse2.IsSupported)
            return Sse2.ShiftLeftLogical128BitLane(value, count);

        return AdvSimd.ExtractVector128(Vector128<byte>.Zero, value, (byte)(Vector128<byte>.Count - count));
    }

    /// <summary>Interleaves the bytes of two vectors: <c>a0 b0 a1 b1 ...</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Interleave(Vector128<byte> a, Vector128<byte> b, out Vector128<byte> low, out Vector128<byte> high)
    {
        if (Sse2.IsSupported)
        {
            low = Sse2.UnpackLow(a, b);
            high = Sse2.UnpackHigh(a, b);
            return;
        }

        low = AdvSimd.Arm64.ZipLow(a, b);
        high = AdvSimd.Arm64.ZipHigh(a, b);
    }

    /// <summary>Separates the bytes at even and odd offsets of 32 consecutive bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Deinterleave(Vector128<byte> low, Vector128<byte> high, out Vector128<byte> even, out Vector128<byte> odd)
    {
        if (Sse2.IsSupported)
        {
            var mask = Vector128.Create((ushort)0x00FF);
            even = Sse2.PackUnsignedSaturate((low.AsUInt16() & mask).AsInt16(), (high.AsUInt16() & mask).AsInt16());
            odd = Sse2.PackUnsignedSaturate(Sse2.ShiftRightLogical(low.AsUInt16(), 8).AsInt16(), Sse2.ShiftRightLogical(high.AsUInt16(), 8).AsInt16());
            return;
        }

        even = AdvSimd.Arm64.UnzipEven(low, high);
        odd = AdvSimd.Arm64.UnzipOdd(low, high);
    }
}
