using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The single-precision resampler of 8-bit pixels with translucent alpha, filtered as stored (encoded samples), for the
/// weights whose sums are exact in <see cref="float"/>: it gives the samples of the double-precision path of
/// <see cref="Resampler"/>, with twice as many samples per vector.
/// </summary>
/// <remarks>
/// <para>
/// <b>Weights.</b> The weights of both axes are not negative and are multiples of <c>2^-x</c> and <c>2^-y</c>, with
/// <c>x + y</c> at most <see cref="MaxFractionBits"/> (<see cref="IsSupported"/>). This is the case of the box and bilinear
/// filters when both sizes are doubled or halved (weights in quarters or eighths), or changed by some other powers of two.
/// </para>
/// <para>
/// <b>Exact sums.</b> A color multiplied by its alpha is at most 255 * 255, and the weights of a window add up to 1, so every
/// partial sum is a multiple of <c>2^-7</c> no larger than 65,025: 23 bits, which a <see cref="float"/> holds exactly. The
/// order of the additions, and fusing them with the multiplications or not, change nothing.
/// </para>
/// <para>
/// <b>Rounding.</b> With <c>C</c> and <c>A</c> the sums of a color and of the alpha, the double-precision path computes
/// <c>floor(C / A + 0.5 + 2^-20)</c>. <c>A</c> is an integer <c>n</c>, at most 255 * 2^7, times <c>2^-7</c>, so
/// <c>C / A</c> is either a tie (<c>k + 0.5</c>) or at least <c>1 / 2n</c> = 1.53191e-5 away from every tie. This is more than
/// the bias of <c>2^-20</c>, which then only makes the ties round upward, and more than the distance between two floats below
/// 256 (<c>2^-16</c> = 1.52588e-5): the quotient, rounded to the nearest <see cref="float"/>, stays on its side of
/// the tie, and a tie is itself a <see cref="float"/>. For the same reason, adding 0.5 does not reach the next integer.
/// So <c>floor(C / A + 0.5)</c> in single precision is the same sample. The alpha is a multiple of <c>2^-7</c>: adding
/// 0.5 to it is exact.
/// </para>
/// </remarks>
internal static class DyadicResampler
{
    /// <summary>The largest number of fractional bits of a product of a horizontal and a vertical weight (see the remarks of the class).</summary>
    internal const int MaxFractionBits = 7;

    /// <summary>
    /// The most taps of a window. The horizontal weights of a worker are stored in its extra row, which has room for 8 floats
    /// per output pixel, and the vertical pass reads one ring row per tap at the same time.
    /// </summary>
    private const int MaxTaps = 8;

    /// <summary>Gets a value indicating whether the weights give exact sums. The horizontal ones are padded, and not interleaved.</summary>
    internal static bool IsSupported(ResampleWeights horizontal, ResampleWeights vertical)
    {
        if (!Vector128.IsHardwareAccelerated || horizontal.PaddedCount is 0 or > MaxTaps || horizontal.Group is not 1 || vertical.MaxCount > MaxTaps)
            return false;

        var x = GetFractionBits(horizontal);
        if (x < 0)
            return false;

        var y = GetFractionBits(vertical);
        return y >= 0 && x + y <= MaxFractionBits;
    }

    /// <summary>
    /// Gets the smallest <c>n</c>, up to <see cref="MaxFractionBits"/>, for which every weight is a multiple of <c>2^-n</c>, or
    /// -1 when there is none or when a weight is negative. Most weights are refused by their first window.
    /// </summary>
    internal static int GetFractionBits(ResampleWeights weights)
    {
        const int One = 1 << MaxFractionBits;
        var bits = One;
        for (var d = 0; d < weights.OutputLength; d++)
        {
            var sum = 0;
            foreach (var weight in weights.GetWeights(d))
            {
                var scaled = weight * One;
                if (scaled is not (>= 0 and <= One) || Math.Floor(scaled) != scaled)
                    return -1;

                sum += (int)scaled;
                bits |= (int)scaled;
            }

            if (sum is not One)
                return -1;
        }

        return MaxFractionBits - BitOperations.TrailingZeroCount(bits);
    }

    /// <summary>Output rows <paramref name="start"/> to <paramref name="end"/> - 1, gathering each from a ring of horizontally resampled source rows.</summary>
    public static void Gather(PixelStorage source, PixelStorage destination, ResizePlan plan, ResizeScratch scratch, int start, int end, CancellationToken cancellationToken)
    {
        var xWeights = plan.XWeights!;
        var yWeights = plan.YWeights!;
        var ringSize = scratch.RowCount;
        var rowLength = scratch.RowLength;
        var sourceOffset = xWeights.First * 4;
        var sourceLength = (xWeights.Last - xWeights.First + 1) * 4;

        // The double rows of the scratch hold the floats: the weights take the place of the extra row, then the ring rows
        // follow each other. The padded windows have the length of the largest one, so they only read the used columns.
        var working = unsafe(MemoryMarshal.Cast<double, float>(scratch.SourceRow))[..sourceLength];
        var weights = unsafe(MemoryMarshal.Cast<double, float>(scratch.ExtraRow))[..(xWeights.OutputLength * xWeights.PaddedCount)];
        var ring = unsafe(MemoryMarshal.Cast<double, float>(scratch.Rows[rowLength..]))[..(ringSize * rowLength)];
        var paddedWeights = xWeights.GetWindowTable().Weights;
        for (var i = 0; i < weights.Length; i++)
        {
            weights[i] = (float)paddedWeights[i];
        }

        var next = yWeights.GetStart(start);
        for (var dy = start; dy < end; dy++)
        {
            if (dy % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var first = yWeights.GetStart(dy);
            var rowWeights = yWeights.GetWeights(dy);
            for (var last = first + rowWeights.Length - 1; next <= last; next++)
            {
                LoadPremultiplied(source.GetRowSpanCore(next).Slice(sourceOffset, sourceLength), working);
                ResampleHorizontal(working, ring.Slice(next % ringSize * rowLength, rowLength), xWeights, weights);
            }

            ResampleVertical(ring, rowLength, first % ringSize, ringSize, rowWeights, destination.GetRowSpanCore(dy)[..rowLength]);
        }
    }

    /// <summary>Converts pixels to <c>(r a, g a, b a, a)</c>.</summary>
    internal static void LoadPremultiplied(ReadOnlySpan<byte> samples, Span<float> working)
    {
        working = working[..samples.Length];
        ref var output = ref unsafe(MemoryMarshal.GetReference(working));
        var i = 0;
        if (Vector512.IsHardwareAccelerated && Avx512F.IsSupported)
        {
            for (; i + 16 <= samples.Length; i += 16)
            {
                var values = Vector512.ConvertToSingle(Avx512F.ConvertToVector512Int32(Vector128.Create(samples.Slice(i, 16))));
                var alpha = Vector512.Shuffle(values, Vector512.Create(3, 3, 3, 3, 7, 7, 7, 7, 11, 11, 11, 11, 15, 15, 15, 15));
                var factor = Vector512.ConditionalSelect(Vector512.Create(Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1), Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1)).AsSingle(), Vector512<float>.One, alpha);
                unsafe { (values * factor).StoreUnsafe(ref output, (nuint)i); }
            }
        }
        else if (Vector256.IsHardwareAccelerated && Avx2.IsSupported)
        {
            for (; i + 8 <= samples.Length; i += 8)
            {
                var values = Vector256.ConvertToSingle(Avx2.ConvertToVector256Int32(Vector128.CreateScalar(BitConverter.ToUInt64(samples.Slice(i, 8))).AsByte()));
                var alpha = Vector256.Shuffle(values, Vector256.Create(3, 3, 3, 3, 7, 7, 7, 7));
                var factor = Vector256.ConditionalSelect(Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle(), Vector256<float>.One, alpha);
                unsafe { (values * factor).StoreUnsafe(ref output, (nuint)i); }
            }
        }

        for (; i + 16 <= samples.Length; i += 16)
        {
            var (low, high) = Vector128.Widen(Vector128.Create(samples.Slice(i, 16)));
            var (first, second) = Vector128.Widen(low);
            var (third, fourth) = Vector128.Widen(high);
            unsafe { Premultiply(first).StoreUnsafe(ref output, (nuint)i); }
            unsafe { Premultiply(second).StoreUnsafe(ref output, (nuint)(i + 4)); }
            unsafe { Premultiply(third).StoreUnsafe(ref output, (nuint)(i + 8)); }
            unsafe { Premultiply(fourth).StoreUnsafe(ref output, (nuint)(i + 12)); }
        }

        for (; i < samples.Length; i += 4)
        {
            Premultiply(Vector128.Create((uint)samples[i], samples[i + 1], samples[i + 2], samples[i + 3])).CopyTo(working.Slice(i, 4));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<float> Premultiply(Vector128<uint> pixel)
        {
            var values = Vector128.ConvertToSingle(pixel.AsInt32());
            return values * Vector128.ConditionalSelect(Vector128.Create(0, 0, 0, -1).AsSingle(), Vector128<float>.One, Vector128.Shuffle(values, Vector128.Create(3)));
        }
    }

    /// <summary>Resamples one working row horizontally, one pixel per vector.</summary>
    internal static void ResampleHorizontal(ReadOnlySpan<float> working, Span<float> output, ResampleWeights xWeights, ReadOnlySpan<float> weights)
    {
        var first = xWeights.First;
        var table = xWeights.GetWindowTable();
        var taps = xWeights.PaddedCount;
        var outputLength = xWeights.OutputLength;
        ref var outputStart = ref unsafe(MemoryMarshal.GetReference(output[..(outputLength * 4)]));
        ref var weight = ref unsafe(MemoryMarshal.GetReference(weights[..(outputLength * taps)]));
        if (taps is 2)
        {
            var dx = 0;
            if (Vector256.IsHardwareAccelerated)
            {
                // Two output pixels at a time: both taps of a pixel in one vector, then the sum of its halves
                var spread = Vector256.Create(0, 0, 0, 0, 1, 1, 1, 1);
                var spreadNext = Vector256.Create(2, 2, 2, 2, 3, 3, 3, 3);
                for (; dx + 2 <= outputLength; dx += 2)
                {
                    ref var input0 = ref unsafe(MemoryMarshal.GetReference(working.Slice((table.GetPaddedStart(dx) - first) * 4, 8)));
                    ref var input1 = ref unsafe(MemoryMarshal.GetReference(working.Slice((table.GetPaddedStart(dx + 1) - first) * 4, 8)));
                    var pair = Vector256.Create(unsafe(Vector128.LoadUnsafe(ref weight, (nuint)(2 * dx))), Vector128<float>.Zero);
                    var sum0 = Vector256.Shuffle(pair, spread) * unsafe(Vector256.LoadUnsafe(ref input0));
                    var sum1 = Vector256.Shuffle(pair, spreadNext) * unsafe(Vector256.LoadUnsafe(ref input1));
                    var sum = Vector256.Create(sum0.GetLower(), sum1.GetLower()) + Vector256.Create(sum0.GetUpper(), sum1.GetUpper());
                    unsafe { sum.StoreUnsafe(ref outputStart, (nuint)(4 * dx)); }
                }
            }

            for (; dx < outputLength; dx++)
            {
                ref var input = ref unsafe(MemoryMarshal.GetReference(working.Slice((table.GetPaddedStart(dx) - first) * 4, 8)));
                var sum = Vector128.Create(unsafe(Unsafe.Add(ref weight, 2 * dx))) * unsafe(Vector128.LoadUnsafe(ref input));
                sum = Vector128.MultiplyAddEstimate(Vector128.Create(unsafe(Unsafe.Add(ref weight, (2 * dx) + 1))), unsafe(Vector128.LoadUnsafe(ref input, 4)), sum);
                unsafe { sum.StoreUnsafe(ref outputStart, (nuint)(4 * dx)); }
            }

            return;
        }

        for (var dx = 0; dx < outputLength; dx++)
        {
            ref var input = ref unsafe(MemoryMarshal.GetReference(working.Slice((table.GetPaddedStart(dx) - first) * 4, 4 * taps)));
            ref var w = ref unsafe(Unsafe.Add(ref weight, dx * taps));
            var sum = Vector128<float>.Zero;
            for (var k = 0; k < taps; k++)
            {
                sum = Vector128.MultiplyAddEstimate(Vector128.Create(unsafe(Unsafe.Add(ref w, k))), unsafe(Vector128.LoadUnsafe(ref input, (nuint)(4 * k))), sum);
            }

            unsafe { sum.StoreUnsafe(ref outputStart, (nuint)(4 * dx)); }
        }
    }

    /// <summary>
    /// Sums the ring rows from slot <paramref name="firstSlot"/> times their weights, divides the colors by the alpha and
    /// rounds them to 8-bit samples. A pixel whose alpha is rounded to zero is transparent black.
    /// </summary>
    internal static void ResampleVertical(ReadOnlySpan<float> ring, int rowLength, int firstSlot, int ringSize, ReadOnlySpan<double> weights, Span<byte> output)
    {
        Debug.Assert(output.Length == rowLength && ring.Length >= ringSize * rowLength && firstSlot < ringSize && weights.Length <= ringSize);

        Span<float> rowWeights = stackalloc float[MaxTaps];
        rowWeights = rowWeights[..weights.Length];
        for (var t = 0; t < weights.Length; t++)
        {
            rowWeights[t] = (float)weights[t];
        }

        ref var start = ref unsafe(MemoryMarshal.GetReference(ring));
        ref var target = ref unsafe(MemoryMarshal.GetReference(output));
        var i = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i + 16 <= output.Length; i += 16)
            {
                var sum = Vector512<float>.Zero;
                var slot = firstSlot;
                foreach (var weight in rowWeights)
                {
                    sum = Vector512.MultiplyAddEstimate(Vector512.Create(weight), unsafe(Vector512.LoadUnsafe(ref start, (nuint)((slot * rowLength) + i))), sum);
                    slot = slot + 1 == ringSize ? 0 : slot + 1;
                }

                var alpha = Vector512.Shuffle(sum, Vector512.Create(3, 3, 3, 3, 7, 7, 7, 7, 11, 11, 11, 11, 15, 15, 15, 15));
                var divisor = Vector512.ConditionalSelect(Vector512.Create(Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1), Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1)).AsSingle(), Vector512<float>.One, alpha);
                var rounded = Vector512.ConvertToInt32Native((sum / divisor) + Vector512.Create(0.5f));
                rounded = Vector512.AndNot(rounded, Vector512.LessThan(alpha, Vector512.Create(0.5f)).AsInt32());
                var narrowed = Vector256.Narrow(rounded.GetLower(), rounded.GetUpper());
                unsafe { Vector128.Narrow(narrowed.GetLower(), narrowed.GetUpper()).AsByte().StoreUnsafe(ref target, (nuint)i); }
            }
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            for (; i + 16 <= output.Length; i += 16)
            {
                var low = Vector256<float>.Zero;
                var high = Vector256<float>.Zero;
                var slot = firstSlot;
                foreach (var weight in rowWeights)
                {
                    var w = Vector256.Create(weight);
                    ref var row = ref unsafe(Unsafe.Add(ref start, (slot * rowLength) + i));
                    low = Vector256.MultiplyAddEstimate(w, unsafe(Vector256.LoadUnsafe(ref row)), low);
                    high = Vector256.MultiplyAddEstimate(w, unsafe(Vector256.LoadUnsafe(ref row, 8)), high);
                    slot = slot + 1 == ringSize ? 0 : slot + 1;
                }

                var narrowed = Vector256.Narrow(Unpremultiply(low), Unpremultiply(high));
                unsafe { Vector128.Narrow(narrowed.GetLower(), narrowed.GetUpper()).AsByte().StoreUnsafe(ref target, (nuint)i); }
            }
        }
        else
        {
            for (; i + 16 <= output.Length; i += 16)
            {
                var sum0 = Vector128<float>.Zero;
                var sum1 = Vector128<float>.Zero;
                var sum2 = Vector128<float>.Zero;
                var sum3 = Vector128<float>.Zero;
                var slot = firstSlot;
                foreach (var weight in rowWeights)
                {
                    var w = Vector128.Create(weight);
                    ref var row = ref unsafe(Unsafe.Add(ref start, (slot * rowLength) + i));
                    sum0 = Vector128.MultiplyAddEstimate(w, unsafe(Vector128.LoadUnsafe(ref row)), sum0);
                    sum1 = Vector128.MultiplyAddEstimate(w, unsafe(Vector128.LoadUnsafe(ref row, 4)), sum1);
                    sum2 = Vector128.MultiplyAddEstimate(w, unsafe(Vector128.LoadUnsafe(ref row, 8)), sum2);
                    sum3 = Vector128.MultiplyAddEstimate(w, unsafe(Vector128.LoadUnsafe(ref row, 12)), sum3);
                    slot = slot + 1 == ringSize ? 0 : slot + 1;
                }

                var low = Vector128.Narrow(Unpremultiply(sum0), Unpremultiply(sum1));
                var high = Vector128.Narrow(Unpremultiply(sum2), Unpremultiply(sum3));
                unsafe { Vector128.Narrow(low, high).AsByte().StoreUnsafe(ref target, (nuint)i); }
            }
        }

        for (; i < output.Length; i += 4)
        {
            var sum = Vector128<float>.Zero;
            var slot = firstSlot;
            foreach (var weight in rowWeights)
            {
                sum = Vector128.MultiplyAddEstimate(Vector128.Create(weight), Vector128.Create(ring.Slice((slot * rowLength) + i, 4)), sum);
                slot = slot + 1 == ringSize ? 0 : slot + 1;
            }

            var narrowed = Vector128.Narrow(Unpremultiply(sum), Vector128<int>.Zero);
            unsafe { Unsafe.WriteUnaligned(ref Unsafe.Add(ref target, i), Vector128.Narrow(narrowed, narrowed).AsUInt32().ToScalar()); }
        }
    }

    /// <summary>Divides the colors of a pixel by its alpha, and rounds the four samples: transparent black when the alpha is rounded to zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<int> Unpremultiply(Vector128<float> pixel)
    {
        // The values are between 0 and 255.5, except the colors divided by a zero alpha, which are cleared: truncating is flooring
        var alpha = Vector128.Shuffle(pixel, Vector128.Create(3));
        var divisor = Vector128.ConditionalSelect(Vector128.Create(0, 0, 0, -1).AsSingle(), Vector128<float>.One, alpha);
        var rounded = Vector128.ConvertToInt32Native((pixel / divisor) + Vector128.Create(0.5f));
        return Vector128.AndNot(rounded, Vector128.LessThan(alpha, Vector128.Create(0.5f)).AsInt32());
    }

    /// <summary>The <see cref="Unpremultiply(Vector128{float})"/> of two pixels.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Unpremultiply(Vector256<float> pixels)
    {
        var alpha = Vector256.Shuffle(pixels, Vector256.Create(3, 3, 3, 3, 7, 7, 7, 7));
        var divisor = Vector256.ConditionalSelect(Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle(), Vector256<float>.One, alpha);
        var rounded = Vector256.ConvertToInt32Native((pixels / divisor) + Vector256.Create(0.5f));
        return Vector256.AndNot(rounded, Vector256.LessThan(alpha, Vector256.Create(0.5f)).AsInt32());
    }
}
