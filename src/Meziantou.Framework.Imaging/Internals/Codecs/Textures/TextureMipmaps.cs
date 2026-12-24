using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Generates the mipmap levels of a texture: each level halves the dimensions of the previous one (rounded down, at least
/// 1), and each of its texels is the average of the texels of the previous level it covers.
/// </summary>
/// <remarks>
/// <para>
/// The filter is a box over the exact area a texel covers: a level of an odd size takes a third of the texel in the middle
/// of each group of three, so no texel of the previous level is skipped or counted twice. The colors are weighted by their
/// alpha, so that transparent texels do not bleed their hidden colors; a texel whose texels are all transparent keeps the
/// unweighted average of their colors and an alpha of 0.
/// </para>
/// <para>
/// sRGB-encoded integer samples are averaged in linear light, then encoded again to the nearest code: the sRGB transfer
/// function is evaluated with the rational approximation of <see cref="LinearRgbLoader.ToLinear(float)"/>, which uses fused
/// multiply-adds only (no <c>Math.Pow</c>), and its inverse by a search over the codes, so the levels are the same on every
/// platform. Floating-point samples, and integer samples labeled linear, are averaged as they are.
/// </para>
/// </remarks>
internal static class TextureMipmaps
{
    /// <summary>The number of equal intervals of [0, 1] whose codes <see cref="FirstByteCodes"/> and <see cref="WordCodes"/> give.</summary>
    private const int CodeIntervals = 4096;

    private static readonly float[] ByteToFraction = CreateByteTable(linear: false);

    private static readonly float[] ByteToLinear = CreateByteTable(linear: true);

    /// <summary>The 8-bit code of the start of each interval of linear values, then the one of 1.</summary>
    private static readonly byte[] FirstByteCodes = [.. Enumerable.Range(0, CodeIntervals + 1).Select(i => (byte)SearchByte(i / (double)CodeIntervals, 0, 255))];

    /// <summary>Gets the number of levels of a full chain, down to 1×1.</summary>
    public static int GetLevelCount(int width, int height)
    {
        var size = Math.Max(width, height);
        var count = 1;
        while (size > 1)
        {
            size >>= 1;
            count++;
        }

        return count;
    }

    /// <summary>Gets the size of a level of a surface.</summary>
    public static int GetLevelSize(int size, int level) => Math.Max(1, size >> level);

    /// <summary>Creates the next level of a surface.</summary>
    /// <param name="source">The level.</param>
    /// <param name="srgb">Whether the integer samples are sRGB-encoded, and averaged in linear light.</param>
    /// <param name="scope">The scope charged for the new level and the rows of the filter.</param>
    /// <param name="cancellationToken">Checked between rows.</param>
    /// <returns>The next level, owned by the caller.</returns>
    public static TexturePixels Downsample(TexturePixels source, bool srgb, AllocationScope scope, CancellationToken cancellationToken)
    {
        if ((source.Width & 1) == 0 && (source.Height & 1) == 0)
            return DownsampleEvenSize(source, srgb, scope, cancellationToken);

        return DownsampleAreas(source, srgb, scope, cancellationToken);
    }

    /// <summary>Creates the next level of a surface of any size: the reference of <see cref="DownsampleEvenSize"/>.</summary>
    internal static TexturePixels DownsampleAreas(TexturePixels source, bool srgb, AllocationScope scope, CancellationToken cancellationToken)
    {
        var linear = IsLinearized(source, srgb);
        var destination = CreateNextLevel(source, scope);
        var (width, height) = (destination.Width, destination.Height);
        try
        {
            using var lease = source.AcquireLease();
            // The accumulated premultiplied colors and alpha of a destination row, and the unweighted colors
            var accumulatorLength = (long)width * 8 * sizeof(double);
            if (accumulatorLength > CheckedSizes.MaxBufferLength)
                throw CheckedSizes.CreateOverflowException(scope.Limits);

            using var accumulatorBuffer = scope.Rent((int)accumulatorLength, AllocationKind.Temporary, clear: false);
            var accumulator = unsafe(MemoryMarshal.Cast<byte, double>(accumulatorBuffer.Span));
            Span<float> pixel = stackalloc float[4];
            for (var y = 0; y < height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                accumulator.Clear();

                // The rows of the source the destination row covers: [y × H, (y + 1) × H) in units of 1 / height
                var top = (long)y * source.Height;
                var bottom = top + source.Height;
                for (var sy = (int)(top / height); sy < source.Height && (long)sy * height < bottom; sy++)
                {
                    var rowWeight = Overlap((long)sy * height, ((long)sy + 1) * height, top, bottom);
                    for (var x = 0; x < width; x++)
                    {
                        var left = (long)x * source.Width;
                        var right = left + source.Width;
                        for (var sx = (int)(left / width); sx < source.Width && (long)sx * width < right; sx++)
                        {
                            var weight = rowWeight * Overlap((long)sx * width, ((long)sx + 1) * width, left, right);
                            source.GetPixel(sx, sy, pixel);
                            var alpha = (double)pixel[3];
                            var slot = x * 8;
                            for (var c = 0; c < 3; c++)
                            {
                                var value = linear ? ToLinear(source, sx, sy, c, pixel[c]) : pixel[c];
                                accumulator[slot + c] += weight * alpha * value;
                                accumulator[slot + 4 + c] += weight * value;
                            }

                            accumulator[slot + 3] += weight * alpha;
                        }
                    }
                }

                // Every weight is a product of two overlaps: their total is width × height of the source per texel
                var total = (double)source.Width * source.Height;
                for (var x = 0; x < width; x++)
                {
                    var slot = x * 8;
                    var alpha = accumulator[slot + 3] / total;
                    for (var c = 0; c < 3; c++)
                    {
                        var value = accumulator[slot + 3] > 0 ? accumulator[slot + c] / accumulator[slot + 3] : accumulator[slot + 4 + c] / total;
                        Store(destination, x, y, c, value, linear);
                    }

                    Store(destination, x, y, 3, alpha, linear: false);
                }
            }

            return destination;
        }
        catch
        {
            destination.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates the next level of a surface of even dimensions, each of whose texels is the average of 2x2 texels: the same
    /// sums, in the same order and precision, as those of the exact areas, whose weights are equal here.
    /// </summary>
    private static TexturePixels DownsampleEvenSize(TexturePixels source, bool srgb, AllocationScope scope, CancellationToken cancellationToken)
    {
#pragma warning disable CA2000 // The caller disposes the result, which is disposed here when an exception is thrown
        var destination = CreateNextLevel(source, scope);
#pragma warning restore CA2000
        try
        {
            using var lease = source.AcquireLease();
            AverageTexels(source, destination, IsLinearized(source, srgb), scope, cancellationToken);
            return destination;
        }
        catch
        {
            destination.Dispose();
            throw;
        }
    }

    /// <summary>Creates the uninitialized surface of the next level: the averages of halves are floats, from which the level after it is generated.</summary>
    private static TexturePixels CreateNextLevel(TexturePixels source, AllocationScope scope)
        => TexturePixels.Create(Math.Max(1, source.Width / 2), Math.Max(1, source.Height / 2), source.Precision == TexturePrecision.Half ? TexturePrecision.Float : source.Precision, scope);

    /// <summary>Gets a value indicating whether the colors of a surface are averaged in linear light.</summary>
    private static bool IsLinearized(TexturePixels source, bool srgb) => srgb && source.Precision is TexturePrecision.Byte or TexturePrecision.UInt16;

    private static void AverageTexels(TexturePixels source, TexturePixels destination, bool linear, AllocationScope scope, CancellationToken cancellationToken)
    {
        var rowLength = (long)source.Width * 4 * sizeof(float);
        if (2 * rowLength > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(scope.Limits);

        using var rows = scope.Rent((int)(2 * rowLength), AllocationKind.Temporary, clear: false);
        var top = unsafe(MemoryMarshal.Cast<byte, float>(rows.Span[..(int)rowLength]));
        var bottom = unsafe(MemoryMarshal.Cast<byte, float>(rows.Span[(int)rowLength..]));
        var weight = Vector256.Create((double)destination.Width * destination.Height);
        var total = Vector256.Create((double)source.Width * source.Height);
        for (var y = 0; y < destination.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LoadRow(source, 2 * y, linear, top);
            LoadRow(source, (2 * y) + 1, linear, bottom);
            switch (destination.Precision)
            {
                case TexturePrecision.Byte:
                {
                    var texels = destination.GetBytes(y);
                    for (var i = 0; i < texels.Length; i += 4)
                    {
                        var average = Average(top.Slice(i * 2, 8), bottom.Slice(i * 2, 8), weight, total);
                        texels[i + 3] = (byte)Quantize(average[3], 255);
                        for (var c = 0; c < 3; c++)
                        {
                            texels[i + c] = (byte)(linear ? EncodeByte(average[c]) : Quantize(average[c], 255));
                        }
                    }

                    break;
                }

                case TexturePrecision.UInt16:
                {
                    var texels = destination.GetWords(y);
                    for (var i = 0; i < texels.Length; i += 4)
                    {
                        var average = Average(top.Slice(i * 2, 8), bottom.Slice(i * 2, 8), weight, total);
                        texels[i + 3] = (ushort)Quantize(average[3], 65535);
                        for (var c = 0; c < 3; c++)
                        {
                            texels[i + c] = (ushort)(linear ? EncodeWord(average[c]) : Quantize(average[c], 65535));
                        }
                    }

                    break;
                }

                default:
                {
                    var texels = destination.GetFloats(y);
                    for (var i = 0; i < texels.Length; i += 4)
                    {
                        var average = Average(top.Slice(i * 2, 8), bottom.Slice(i * 2, 8), weight, total);
                        Vector128.Narrow(average.GetLower(), average.GetUpper()).CopyTo(texels[i..]);
                    }

                    break;
                }
            }
        }
    }

    /// <summary>Averages two texels of a row and the two texels below, in double precision, the colors weighted by alpha.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> Average(ReadOnlySpan<float> top, ReadOnlySpan<float> bottom, Vector256<double> weight, Vector256<double> total)
    {
        var p0 = Widen(top);
        var p1 = Widen(top[4..]);
        var p2 = Widen(bottom);
        var p3 = Widen(bottom[4..]);
        var plain = Vector256<double>.Zero + (weight * p0) + (weight * p1) + (weight * p2) + (weight * p3);
        if (top[3] == 1f && top[7] == 1f && bottom[3] == 1f && bottom[7] == 1f)
        {
            // Opaque texels: the weighted sums are the unweighted ones, and the sum of the alphas is the total
            return plain / total;
        }

        var alpha = plain[3];
        var averages = plain / total;
        if (!(alpha > 0))
            return averages;

        var weighted = Vector256<double>.Zero
            + (weight * Vector256.Create(p0[3]) * p0)
            + (weight * Vector256.Create(p1[3]) * p1)
            + (weight * Vector256.Create(p2[3]) * p2)
            + (weight * Vector256.Create(p3[3]) * p3);
        return (weighted / Vector256.Create(alpha)).WithElement(3, averages[3]);

        static Vector256<double> Widen(ReadOnlySpan<float> texel)
        {
            var (lower, upper) = Vector128.Widen(Vector128.Create(texel[..4]));
            return Vector256.Create(lower, upper);
        }
    }

    /// <summary>Reads a row as four floats per texel: integer samples as fractions of their maximum, the colors in linear light when <paramref name="linear"/>.</summary>
    private static void LoadRow(TexturePixels source, int y, bool linear, Span<float> samples)
    {
        switch (source.Precision)
        {
            case TexturePrecision.Byte:
            {
                var bytes = source.GetBytes(y)[..samples.Length];
                var colors = linear ? ByteToLinear : ByteToFraction;
                var fractions = ByteToFraction;
                for (var i = 0; i + 3 < samples.Length; i += 4)
                {
                    samples[i] = colors[bytes[i]];
                    samples[i + 1] = colors[bytes[i + 1]];
                    samples[i + 2] = colors[bytes[i + 2]];
                    samples[i + 3] = fractions[bytes[i + 3]];
                }

                break;
            }

            case TexturePrecision.UInt16:
            {
                var words = source.GetWords(y)[..samples.Length];
                for (var i = 0; i < samples.Length; i++)
                {
                    var value = words[i] / 65535f;
                    samples[i] = linear && (i & 3) != 3 ? LinearRgbLoader.ToLinear(value) : value;
                }

                break;
            }

            case TexturePrecision.Half:
            {
                var halves = source.GetWords(y)[..samples.Length];
                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = TexturePixels.ToSingle(halves[i]);
                }

                break;
            }

            default:
                source.GetFloats(y).CopyTo(samples);
                break;
        }
    }

    private static long Overlap(long start, long end, long otherStart, long otherEnd) => Math.Max(0, Math.Min(end, otherEnd) - Math.Max(start, otherStart));

    private static double ToLinear(TexturePixels source, int x, int y, int channel, float value) => source.Precision == TexturePrecision.Byte
        ? ByteToLinear[source.GetBytes(y)[(x * 4) + channel]]
        : LinearRgbLoader.ToLinear(value);

    private static void Store(TexturePixels destination, int x, int y, int channel, double value, bool linear)
    {
        switch (destination.Precision)
        {
            case TexturePrecision.Byte:
                destination.GetBytes(y)[(x * 4) + channel] = (byte)(linear ? EncodeByte(value) : Quantize(value, 255));
                break;

            case TexturePrecision.UInt16:
                destination.GetWords(y)[(x * 4) + channel] = (ushort)(linear ? EncodeWord(value) : Quantize(value, 65535));
                break;

            default:
                destination.GetFloats(y)[(x * 4) + channel] = (float)value;
                break;
        }
    }

    private static int Quantize(double value, int max) => value >= 1 ? max : value <= 0 ? 0 : (int)((value * max) + 0.5);

    /// <summary>Gets the 8-bit code whose linear value is nearest: it is between those of the ends of the interval of the value.</summary>
    internal static int EncodeByte(double value)
    {
        if (!(value is >= 0 and < 1))
            return SearchByte(value, 0, 255);

        var interval = (int)(value * CodeIntervals);
        return SearchByte(value, FirstByteCodes[interval], FirstByteCodes[interval + 1]);
    }

    /// <summary>Gets the 16-bit code whose linear value is nearest: it is between those of the ends of the interval of the value.</summary>
    internal static int EncodeWord(double value)
    {
        if (!(value is >= 0 and < 1))
            return SearchWord(value, 0, 65535);

        var interval = (int)(value * CodeIntervals);
        return SearchWord(value, WordCodes.First[interval], WordCodes.First[interval + 1]);
    }

    /// <summary>Gets the 8-bit code whose linear value is nearest: the codes are increasing, so a binary search over the midpoints.</summary>
    internal static int SearchByte(double value, int low, int high)
    {
        while (low < high)
        {
            var middle = (low + high) >> 1;
            if (value > (ByteToLinear[middle] + (double)ByteToLinear[middle + 1]) / 2)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>Gets the 16-bit code whose linear value is nearest, by a binary search over the codes.</summary>
    internal static int SearchWord(double value, int low, int high)
    {
        while (low < high)
        {
            var middle = (low + high) >> 1;
            var midpoint = (LinearRgbLoader.ToLinear(middle / 65535f) + (double)LinearRgbLoader.ToLinear((middle + 1) / 65535f)) / 2;
            if (value > midpoint)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static float[] CreateByteTable(bool linear)
    {
        var table = new float[256];
        for (var i = 0; i < table.Length; i++)
        {
            var value = i / 255f;
            table[i] = linear ? LinearRgbLoader.ToLinear(value) : value;
        }

        return table;
    }

    /// <summary>The table of the 16-bit codes, created when a surface of 16-bit sRGB samples needs it.</summary>
    private static class WordCodes
    {
        /// <summary>The 16-bit code of the start of each interval of linear values, then the one of 1.</summary>
        public static readonly ushort[] First = [.. Enumerable.Range(0, CodeIntervals + 1).Select(i => (ushort)SearchWord(i / (double)CodeIntervals, 0, 65535))];
    }
}
