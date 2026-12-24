using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Chooses the samples of a picture with subsampled chroma so that a decoder gives back the colors of its source. The
/// conversion of the session stores the mean of the chroma of the pixels that a sample covers, which is not what a decoder
/// needs: it interpolates the samples with a triangle filter (3/4 of the nearest sample and 1/4 of the next one in each
/// direction), which smooths them a second time, then limits the colors to their range.
/// </summary>
/// <remarks>
/// <para>
/// The samples start from the means, through the inverse of the smoothing (<see cref="InvertSmoothing"/>). Each step then
/// does what a decoder does, and adds the difference between the source and the decoded colors to the samples, through the
/// same inverse. A color out of range has no difference when the source is at the limit too, so that the saturated colors,
/// whose chroma the limit hides, take the chroma that fits their neighbors.
/// </para>
/// <para>
/// The colors of a JPEG file with subsampled chroma went through the same interpolation and the same limits when the file
/// was decoded: the steps find the planes of the file again. Measured on a comic page in JPEG, the colors that a decoder
/// gives from the samples, before any coding, have a PSNR of 38 dB with the means, 45 dB with the inverse alone, and 54 dB
/// after 4 steps. The steps are integer operations: the output is the same on every platform.
/// </para>
/// <para>
/// Other colors have no subsampled chroma that gives them back: saturated text or shapes with sharp edges. The steps would
/// give them samples that cost up to twice the bytes of the means, for colors that are closer with the filter above and
/// further with another one (ImageIO). The blocks whose colors the samples do not give back keep the means.
/// </para>
/// </remarks>
internal sealed class AvifColorRefiner : IDisposable
{
    private const int StepCount = 4;

    // The pixels per side of the blocks that keep the means when the samples cannot give their colors back: the mean of the
    // squared errors is above 1/4096 of the square of the range (a PSNR of 36 dB)
    private const int BlockSize = 8;
    private const int LargestErrorDivisor = 4096;

    // The inverse of the smoothing of a direction has 4 coefficients on each side of its center
    private const int Radius = 4;
    private const int RowCount = (2 * Radius) + 1;

    // The fractional bits of the coefficients of the inverse, of the ones of the matrices, and of the samples
    private const int FilterBits = 12;
    private const int MatrixBits = 14;
    private const int SampleBits = 4;

    private readonly AllocationScope _scope;
    private readonly int _width;
    private readonly int _height;
    private readonly int _subY;
    private readonly int _max;
    private readonly int _lumaOffset;
    private readonly int _chromaOffset;
    private readonly bool _premultiplyAlpha;
    private readonly bool _clearTransparentColors;

    // The planes from the colors, then the colors from the planes: 3 rows of 3 coefficients
    private readonly int[] _toPlanes;
    private readonly int[] _toColors;
    private Av1PooledArray<ushort>? _colors;

    /// <summary>Creates the refiner of the pictures of a stream, whose chroma planes have half the columns.</summary>
    /// <param name="scope">The scope that the buffers are charged to: they are rented for each picture.</param>
    /// <param name="settings">The settings of the stream, whose matrix coefficients are the ones of a matrix other than the identity.</param>
    public AvifColorRefiner(AllocationScope scope, in HeifPictureSettings settings)
    {
        _scope = scope;
        _width = settings.Width;
        _height = settings.Height;
        _subY = settings.SubsamplingY;
        _max = (1 << settings.BitDepth) - 1;
        _lumaOffset = settings.FullRange ? 0 : 16 << (settings.BitDepth - 8 + SampleBits);
        _chromaOffset = 1 << (settings.BitDepth - 1 + SampleBits);
        _premultiplyAlpha = settings.PremultiplyAlpha;
        _clearTransparentColors = settings.ClearTransparentColors;
        (_toPlanes, _toColors) = CreateMatrices(settings.MatrixCoefficients, settings.FullRange ? 1 : (219 << (settings.BitDepth - 8)) / (double)_max, settings.FullRange ? 1 : (224 << (settings.BitDepth - 8)) / (double)_max);
    }

    // sqrt(2) * (-(3 - 2 * sqrt(2)))^|n|
    private static ReadOnlySpan<int> InverseFilter => [5790, -994, 171, -29, 5];

    /// <summary>Gets whether each buffer of the refiner of a picture fits in an array: the colors, the luma samples and the chroma samples.</summary>
    public static bool IsSupported(int width, int height, int subsamplingY)
    {
        var pixels = (long)width * height;
        var largest = Math.Max(3 * sizeof(ushort) * pixels, sizeof(int) * GetChromaBufferLength(width, (width + 1) >> 1, (height + subsamplingY) >> subsamplingY));
        return largest <= CheckedSizes.MaxBufferLength;
    }

    /// <summary>Keeps the colors of a row of the picture, until <see cref="Apply"/>.</summary>
    /// <param name="y">The row.</param>
    /// <param name="pixels">The pixels of the row, in the layout of the converter of the session.</param>
    /// <param name="layout"><see cref="PixelFormat.Rgba32"/> or <see cref="PixelFormat.Rgba64"/>.</param>
    /// <exception cref="ImageResourceLimitException">The colors exceed the live-allocation limit.</exception>
    public void SetSourceRow(int y, ReadOnlySpan<byte> pixels, PixelFormat layout)
    {
        _colors ??= Av1PooledArray<ushort>.Rent(_scope, 3L * _width * _height, clear: false, AllocationKind.Temporary);
        var row = _colors.Span.Slice(3 * _width * y, 3 * _width);
        var isDeep = layout is PixelFormat.Rgba64;
        long inputMax = isDeep ? ushort.MaxValue : byte.MaxValue;
        var range = (long)_max << SampleBits;
        var samples = unsafe(MemoryMarshal.Cast<byte, ushort>(isDeep ? pixels : default));
        for (var x = 0; x < _width; x++)
        {
            long alpha = isDeep ? samples[(4 * x) + 3] : pixels[(4 * x) + 3];
            for (var i = 0; i < 3; i++)
            {
                long value = isDeep ? samples[(4 * x) + i] : pixels[(4 * x) + i];
                if (_premultiplyAlpha)
                {
                    value = ((value * alpha) + (inputMax / 2)) / inputMax;
                }
                else if (_clearTransparentColors && alpha is 0)
                {
                    value = 0;
                }

                row[(3 * x) + i] = (ushort)(((value * range) + (inputMax / 2)) / inputMax);
            }
        }
    }

    /// <summary>Replaces the samples of the planes of the picture whose rows were set.</summary>
    /// <exception cref="ImageResourceLimitException">The working buffers exceed the live-allocation limit.</exception>
    public void Apply(Av1Plane luma, Av1Plane u, Av1Plane v)
    {
        var chromaWidth = u.Width;
        var chromaLength = chromaWidth * u.Height;
        using var lumaBuffer = Av1PooledArray<int>.Rent(_scope, (long)_width * _height, clear: true, AllocationKind.Temporary);
        using var chromaBuffer = Av1PooledArray<int>.Rent(_scope, GetChromaBufferLength(_width, chromaWidth, u.Height), clear: true, AllocationKind.Temporary);
        var lumaSamples = lumaBuffer.Span;
        var chroma = chromaBuffer.Span;
        var uSamples = chroma[..chromaLength];
        var vSamples = chroma.Slice(chromaLength, chromaLength);
        var uErrors = chroma.Slice(2 * chromaLength, chromaLength);
        var vErrors = chroma.Slice(3 * chromaLength, chromaLength);
        var rows = chroma.Slice(4 * chromaLength, RowCount * chromaWidth);
        var interpolated = chroma.Slice((4 * chromaLength) + (RowCount * chromaWidth), 2 * _width);
        for (var step = 0; step <= StepCount; step++)
        {
            uErrors.Clear();
            vErrors.Clear();
            AccumulateErrors(isFirst: step is 0, lumaSamples, uSamples, vSamples, uErrors, vErrors, interpolated[.._width], interpolated[_width..], chromaWidth, u.Height);
            AddErrors(uSamples, uErrors, chromaWidth, u.Height, rows);
            AddErrors(vSamples, vErrors, chromaWidth, u.Height, rows);
        }

        Store(lumaSamples, uSamples, vSamples, luma, u, v, interpolated[.._width], interpolated[_width..]);
        _colors!.Dispose();
        _colors = null;
    }

    /// <summary>
    /// Filters a chroma plane in place with the inverse of the smoothing of a decoder. The mean of the two interpolated values
    /// that a sample covers is <c>(previous + 6 * sample + next) / 8</c> in each subsampled direction, whose inverse is
    /// <c>sqrt(2) * (-(3 - 2 * sqrt(2)))^|n|</c>: its terms are below the precision of the samples from the fifth one. The edges
    /// are mirrored, which is what the repetition of the last column and of the last row by the decoder amounts to.
    /// </summary>
    /// <param name="samples">The samples, whose magnitude is at most 17 bits.</param>
    /// <param name="width">The width of the plane.</param>
    /// <param name="height">The height of the plane.</param>
    /// <param name="filtersRows">Whether the plane has half the rows too.</param>
    /// <param name="rows">A working buffer of <see cref="GetRowBufferLength"/> values.</param>
    internal static void InvertSmoothing(Span<int> samples, int width, int height, bool filtersRows, Span<int> rows)
    {
        var filtered = 0;
        for (var y = 0; y < height; y++)
        {
            // The rows that the output depends on, filtered in the horizontal direction before any of them is overwritten
            var last = Math.Min(y + Radius, height - 1);
            for (; filtered <= last; filtered++)
            {
                FilterColumns(samples.Slice(filtered * width, width), rows.Slice(filtered % RowCount * width, width));
            }

            var output = samples.Slice(y * width, width);
            var center = rows.Slice(y % RowCount * width, width);
            if (!filtersRows)
            {
                center.CopyTo(output);
                continue;
            }

            for (var x = 0; x < output.Length; x++)
            {
                var sum = (long)InverseFilter[0] * center[x];
                for (var k = 1; k <= Radius; k++)
                {
                    sum += (long)InverseFilter[k] * (rows[(Mirror(y - k, height) % RowCount * width) + x] + rows[(Mirror(y + k, height) % RowCount * width) + x]);
                }

                output[x] = (int)((sum + (1 << (FilterBits - 1))) >> FilterBits);
            }
        }
    }

    /// <summary>Gets the length of the working buffer of <see cref="InvertSmoothing"/> for a plane.</summary>
    internal static int GetRowBufferLength(int width) => RowCount * width;

    public void Dispose()
    {
        _colors?.Dispose();
        _colors = null;
    }

    // Decodes the colors of every pixel from the samples, and gives the difference with the source to the samples: at once
    // for the luma samples, and as the mean of the pixels of each chroma sample. There is nothing to decode the first time
    private void AccumulateErrors(bool isFirst, Span<int> luma, ReadOnlySpan<int> u, ReadOnlySpan<int> v, Span<int> uErrors, Span<int> vErrors, Span<int> uRow, Span<int> vRow, int chromaWidth, int chromaHeight)
    {
        const int Rounding = 1 << (MatrixBits - 1);
        var colors = _colors!.Span;
        var n = _toPlanes;
        var limit = (1 << SampleBits) * (_max + 1);
        for (var y = 0; y < _height; y++)
        {
            var source = colors.Slice(3 * _width * y, 3 * _width);
            var lumaRow = luma.Slice(y * _width, _width);
            var chromaY = y >> _subY;
            if (!isFirst)
                InterpolateChromaRow(u, v, y, chromaWidth, chromaHeight, uRow, vRow);

            // The last row is repeated when the height is odd, and so is the last column
            var rowWeight = _subY is 0 || (y == _height - 1 && (y & 1) is 0) ? 2 : 1;
            var uErrorRow = uErrors.Slice(chromaY * chromaWidth, chromaWidth);
            var vErrorRow = vErrors.Slice(chromaY * chromaWidth, chromaWidth);
            for (var x = 0; x < lumaRow.Length; x++)
            {
                long r = source[3 * x];
                long g = source[(3 * x) + 1];
                long b = source[(3 * x) + 2];
                if (!isFirst)
                {
                    var decoded = Decode(lumaRow[x], uRow[x], vRow[x]);
                    r -= decoded.R;
                    g -= decoded.G;
                    b -= decoded.B;
                }

                lumaRow[x] = (int)Math.Clamp(lumaRow[x] + (((n[0] * r) + (n[1] * g) + (n[2] * b) + Rounding) >> MatrixBits), -_lumaOffset, limit);
                var weight = x == _width - 1 && (x & 1) is 0 ? 2 * rowWeight : rowWeight;
                uErrorRow[x >> 1] += weight * (int)(((n[3] * r) + (n[4] * g) + (n[5] * b) + Rounding) >> MatrixBits);
                vErrorRow[x >> 1] += weight * (int)(((n[6] * r) + (n[7] * g) + (n[8] * b) + Rounding) >> MatrixBits);
            }
        }
    }

    // The samples and the errors of the two chroma planes, the filtered rows, and a row of interpolated samples of each plane
    private static long GetChromaBufferLength(int width, int chromaWidth, int chromaHeight) => (4L * chromaWidth * chromaHeight) + (RowCount * (long)chromaWidth) + (2L * width);

    private void AddErrors(Span<int> samples, Span<int> errors, int width, int height, Span<int> rows)
    {
        foreach (ref var error in errors)
        {
            error = (error + 2) >> 2;
        }

        InvertSmoothing(errors, width, height, _subY is 1, rows);
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = Math.Clamp(samples[i] + errors[i], -_chromaOffset, _chromaOffset);
        }
    }

    // The chroma of the pixels of a row: the triangle filter of the decoders for centered samples
    private static void Interpolate(ReadOnlySpan<int> near, ReadOnlySpan<int> far, Span<int> destination)
    {
        for (var x = 0; x < destination.Length; x++)
        {
            var i = x >> 1;
            var next = Math.Clamp((x & 1) is 0 ? i - 1 : i + 1, 0, near.Length - 1);
            destination[x] = ((9 * near[i]) + (3 * near[next]) + (3 * far[i]) + far[next] + 8) >> 4;
        }
    }

    // Stores the samples of the blocks whose colors they give back: the other blocks keep the means
    private void Store(ReadOnlySpan<int> luma, ReadOnlySpan<int> u, ReadOnlySpan<int> v, Av1Plane lumaPlane, Av1Plane uPlane, Av1Plane vPlane, Span<int> uRow, Span<int> vRow)
    {
        using var errorBuffer = Av1PooledArray<long>.Rent(_scope, (_width + BlockSize - 1) / BlockSize, clear: false, AllocationKind.Temporary);
        var errors = errorBuffer.Span;
        for (var top = 0; top < _height; top += BlockSize)
        {
            var bottom = Math.Min(top + BlockSize, _height);
            errors.Clear();
            for (var y = top; y < bottom; y++)
            {
                InterpolateChromaRow(u, v, y, uPlane.Width, uPlane.Height, uRow, vRow);
                AddSquaredErrors(luma.Slice(y * _width, _width), y, uRow, vRow, errors);
            }

            for (var block = 0; block < errors.Length; block++)
            {
                var left = block * BlockSize;
                var right = Math.Min(left + BlockSize, _width);
                if (errors[block] * LargestErrorDivisor > 3L * (right - left) * (bottom - top) * (_max << SampleBits) * (_max << SampleBits))
                    continue;

                StoreBlock(luma, lumaPlane, left, right, top, bottom, _lumaOffset);
                StoreBlock(u, uPlane, left >> 1, (right + 1) >> 1, top >> _subY, (bottom + _subY) >> _subY, _chromaOffset);
                StoreBlock(v, vPlane, left >> 1, (right + 1) >> 1, top >> _subY, (bottom + _subY) >> _subY, _chromaOffset);
            }
        }
    }

    // Adds the squared differences between the colors of a row and the ones that a decoder gives to the errors of its blocks
    private void AddSquaredErrors(ReadOnlySpan<int> luma, int y, ReadOnlySpan<int> u, ReadOnlySpan<int> v, Span<long> errors)
    {
        var source = _colors!.Span.Slice(3 * _width * y, 3 * _width);
        for (var x = 0; x < luma.Length; x++)
        {
            var (r, g, b) = Decode(luma[x], u[x], v[x]);
            r -= source[3 * x];
            g -= source[(3 * x) + 1];
            b -= source[(3 * x) + 2];
            errors[x / BlockSize] += (r * r) + (g * g) + (b * b);
        }
    }

    // The color that a decoder gives to a pixel
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private (long R, long G, long B) Decode(long luma, long u, long v)
    {
        const int Rounding = 1 << (MatrixBits - 1);
        var max = _max << SampleBits;
        var m = _toColors;
        return (
            Math.Clamp(((m[0] * luma) + (m[1] * u) + (m[2] * v) + Rounding) >> MatrixBits, 0, max),
            Math.Clamp(((m[3] * luma) + (m[4] * u) + (m[5] * v) + Rounding) >> MatrixBits, 0, max),
            Math.Clamp(((m[6] * luma) + (m[7] * u) + (m[8] * v) + Rounding) >> MatrixBits, 0, max));
    }

    private void InterpolateChromaRow(ReadOnlySpan<int> u, ReadOnlySpan<int> v, int y, int chromaWidth, int chromaHeight, Span<int> uRow, Span<int> vRow)
    {
        var near = y >> _subY;
        var far = _subY is 0 ? near : Math.Clamp((y & 1) is 0 ? near - 1 : near + 1, 0, chromaHeight - 1);
        Interpolate(u.Slice(near * chromaWidth, chromaWidth), u.Slice(far * chromaWidth, chromaWidth), uRow);
        Interpolate(v.Slice(near * chromaWidth, chromaWidth), v.Slice(far * chromaWidth, chromaWidth), vRow);
    }

    private void StoreBlock(ReadOnlySpan<int> samples, Av1Plane plane, int left, int right, int top, int bottom, int offset)
    {
        for (var y = top; y < bottom; y++)
        {
            var row = plane.GetRow(y)[left..right];
            var source = samples.Slice((y * plane.Width) + left, row.Length);
            for (var x = 0; x < row.Length; x++)
            {
                row[x] = (ushort)Math.Clamp((source[x] + offset + (1 << (SampleBits - 1))) >> SampleBits, 0, _max);
            }
        }
    }

    private static void FilterColumns(ReadOnlySpan<int> source, Span<int> destination)
    {
        var width = source.Length;
        for (var x = 0; x < destination.Length; x++)
        {
            var sum = (long)InverseFilter[0] * source[x];
            var isInside = x >= Radius && x < width - Radius;
            for (var k = 1; k <= Radius; k++)
            {
                sum += (long)InverseFilter[k] * (isInside ? source[x - k] + source[x + k] : source[Mirror(x - k, width)] + source[Mirror(x + k, width)]);
            }

            destination[x] = (int)((sum + (1 << (FilterBits - 1))) >> FilterBits);
        }
    }

    // The position that the sample of a position outside 0 to length - 1 repeats
    private static int Mirror(int position, int length)
    {
        while (position < 0 || position >= length)
        {
            position = position < 0 ? -1 - position : (2 * length) - 1 - position;
        }

        return position;
    }

    // The equations of ITU-T H.273 (section 8.3) and their inverse, for planes whose ranges are fractions of the one of the
    // colors. Each coefficient is rounded once from a few additions, multiplications and divisions, which every platform
    // computes the same
    private static (int[] ToPlanes, int[] ToColors) CreateMatrices(int matrixCoefficients, double lumaRange, double chromaRange)
    {
        double[] toPlanes;
        double[] toColors;
        if (matrixCoefficients is Av1Constants.McSmpteYcgco)
        {
            toPlanes = [0.25, 0.5, 0.25, -0.25, 0.5, -0.25, 0.5, 0, -0.5];
            toColors = [1, -1, 1, 1, 1, 0, 1, -1, -1];
        }
        else
        {
            var (kr, kb) = HeifRgbConverter.GetLumaWeights(matrixCoefficients);
            var kg = 1 - kr - kb;
            var u = 2 * (1 - kb);
            var v = 2 * (1 - kr);
            toPlanes = [kr, kg, kb, -kr / u, -kg / u, (1 - kb) / u, (1 - kr) / v, -kg / v, -kb / v];
            toColors = [1, 0, v, 1, -u * kb / kg, -v * kr / kg, 1, u, 0];
        }

        var planes = new int[9];
        var colors = new int[9];
        for (var i = 0; i < 9; i++)
        {
            planes[i] = (int)Math.Round(toPlanes[i] * (i < 3 ? lumaRange : chromaRange) * (1 << MatrixBits), MidpointRounding.AwayFromZero);
            colors[i] = (int)Math.Round(toColors[i] / (i % 3 is 0 ? lumaRange : chromaRange) * (1 << MatrixBits), MidpointRounding.AwayFromZero);
        }

        return (planes, colors);
    }
}
