using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The pixels of a transformed frame (<see cref="WarpPlan"/>): every output pixel center is mapped back to the source,
/// and the source is filtered there with the kernels of the resize, widened where the transformation shrinks it.
/// </summary>
/// <remarks>
/// <para>
/// A filtered pixel is <c>sum(w(i) w(j) s(i, j)) / sum(w(i) w(j))</c> over every integer <c>(i, j)</c> within the reach
/// of the kernels around the point it comes from, with <c>w(i) = K((i - c) / f)</c>. The pixels beyond the edges of the
/// source are the background: their part of the sum is the background times their weight, so that the edges of the
/// image blend into it. A pixel that reads nothing of the source, or whose center comes from no point of the source, is
/// the background. Samples are the working samples of the resize (<see cref="WorkingSamples"/>): premultiplied by alpha,
/// in double precision, rounded once to the storage precision. Weights that are zero are not read, so a pixel whose
/// center comes from a source pixel center is that pixel, and a sample that is not a number spreads only to the pixels
/// that read it.
/// </para>
/// <para>
/// Nearest neighbor copies the source pixel that contains the point, exactly, or the background beyond the edges.
/// </para>
/// </remarks>
internal static class Warper
{
    /// <summary>The number of pixels outside the source, on each side of a kernel, whose weights are computed one by one.</summary>
    private const int MaxOutsideWeights = 4096;

    public static void Warp<TPixel>(scoped in PixelLease source, scoped in PixelLease destination, WarpPlan plan, CancellationToken cancellationToken)
        where TPixel : unmanaged
    {
        var sourceStorage = source.Storage;
        var destinationStorage = destination.Storage;
        if (Unsafe.SizeOf<TPixel>() != sourceStorage.BytesPerPixel || Unsafe.SizeOf<TPixel>() != destinationStorage.BytesPerPixel)
            throw new InvalidOperationException($"The pixel type '{typeof(TPixel).Name}' does not match the storage pixel size.");

        if (typeof(TPixel) == typeof(Rgba64) || typeof(TPixel) == typeof(Gray16) || typeof(TPixel) == typeof(Rgb48))
        {
            Warp<TPixel, ushort>(sourceStorage, destinationStorage, plan, cancellationToken);
        }
        else if (typeof(TPixel) == typeof(Rgba32) || typeof(TPixel) == typeof(Bgra32) || typeof(TPixel) == typeof(Rgb24) || typeof(TPixel) == typeof(Gray8))
        {
            Warp<TPixel, byte>(sourceStorage, destinationStorage, plan, cancellationToken);
        }
        else if (typeof(TPixel) == typeof(RgbaFloat))
        {
            Warp<TPixel, float>(sourceStorage, destinationStorage, plan, cancellationToken);
        }
        else if (typeof(TPixel) == typeof(RgbaHalf))
        {
            Warp<TPixel, Half>(sourceStorage, destinationStorage, plan, cancellationToken);
        }
        else
        {
            throw new NotSupportedException($"The pixel type '{typeof(TPixel).Name}' is not supported.");
        }
    }

    private static void Warp<TPixel, TSample>(PixelStorage source, PixelStorage destination, WarpPlan plan, CancellationToken cancellationToken)
        where TPixel : unmanaged
        where TSample : unmanaged
    {
        // The background as a pixel of the format, as working samples, and as the pixel those samples store (the pixel of
        // the canvas where nothing of the source is read)
        TPixel background = default;
        var color = plan.Background;

        // A format without alpha only reads a translucent background when the result does not show it (the operation
        // rejects it otherwise): the conversion must not reject it
        if (plan.Alpha == WorkingAlpha.None)
        {
            color = new Rgba64(color.R, color.G, color.B, ushort.MaxValue);
        }

        PixelConverter.ConvertRow(new ReadOnlySpan<Rgba64>(in color), new Span<TPixel>(ref background));
        var backgroundWorking = new double[plan.Channels];
        WorkingSamples.Load(unsafe(MemoryMarshal.Cast<TPixel, TSample>(new ReadOnlySpan<TPixel>(in background))), backgroundWorking, plan.Alpha, plan.Transfer);
        TPixel stored = default;
        WorkingSamples.Store(backgroundWorking, unsafe(MemoryMarshal.Cast<TPixel, TSample>(new Span<TPixel>(ref stored))), plan.Alpha, plan.Transfer, plan.MaxValue);
        var context = new WarpContext<TPixel>(backgroundWorking, stored);

        if (plan.Workers == 1)
        {
            WarpBand<TPixel, TSample>(source, destination, plan, context, 0, cancellationToken);
            return;
        }

        RowBands.RunParallel(plan.Workers, band => WarpBand<TPixel, TSample>(source, destination, plan, context, band, cancellationToken));
    }

    private static void WarpBand<TPixel, TSample>(PixelStorage source, PixelStorage destination, WarpPlan plan, WarpContext<TPixel> context, int band, CancellationToken cancellationToken)
        where TPixel : unmanaged
        where TSample : unmanaged
    {
        var start = plan.GetBandStart(band);
        var end = plan.GetBandStart(band + 1);
        if (plan.Filter == ResamplingFilter.NearestNeighbor)
        {
            Nearest(source, destination, plan, context.StoredBackground, start, end, cancellationToken);
        }
        else if (CanFilterInside<TPixel, TSample>(plan))
        {
            Filter<TPixel, TSample, InsideFirst>(source, destination, plan, context.Background, plan.GetScratch(band), start, end, cancellationToken);
        }
        else
        {
            Filter<TPixel, TSample, EveryPixel>(source, destination, plan, context.Background, plan.GetScratch(band), start, end, cancellationToken);
        }
    }

    private static Span<TPixel> GetRow<TPixel>(PixelStorage storage, int y)
        where TPixel : unmanaged
        => unsafe(MemoryMarshal.Cast<byte, TPixel>(storage.GetRowSpanCore(y)));

    private static void Nearest<TPixel>(PixelStorage source, PixelStorage destination, WarpPlan plan, TPixel background, int start, int end, CancellationToken cancellationToken)
        where TPixel : unmanaged
    {
        var geometry = plan.Geometry;
        var width = geometry.OutputSize.Width;
        var sourceWidth = geometry.SourceSize.Width;
        var sourceHeight = geometry.SourceSize.Height;
        for (var y = start; y < end; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = GetRow<TPixel>(destination, y);
            for (var x = 0; x < width; x++)
            {
                // The source pixel that contains the point (written so that a point too far to be computed is outside)
                if (geometry.TryMapToSource(x, y, out var u, out var v))
                {
                    var sx = Math.Floor(u);
                    var sy = Math.Floor(v);
                    if (sx >= 0 && sx < sourceWidth && sy >= 0 && sy < sourceHeight)
                    {
                        row[x] = GetRow<TPixel>(source, (int)sy)[(int)sx];
                        continue;
                    }
                }

                row[x] = background;
            }
        }
    }

    /// <summary>Gets a value indicating whether <see cref="FilterInside"/> filters the pixels whose kernels are inside the source.</summary>
    private static bool CanFilterInside<TPixel, TSample>(WarpPlan plan)
        where TPixel : unmanaged
        where TSample : unmanaged
        => typeof(TSample) == typeof(byte)
            && plan.Channels == Unsafe.SizeOf<TPixel>()
            && plan.Transfer is 0
            && plan.Filter is ResamplingFilter.Bilinear or ResamplingFilter.Bicubic
            && plan.Geometry is { IsAffine: true, ScaleX: 1, ScaleY: 1 }
            && Vector128.IsHardwareAccelerated
            && !Resampler.TestForceScalar;

    // TMode is a type so that each mode is compiled on its own: with InsideFirst, only the pixels at the edges go through the
    // loop, and the JIT would then optimize it as rarely executed for the transformations whose pixels all go through it
    private static void Filter<TPixel, TSample, TMode>(PixelStorage source, PixelStorage destination, WarpPlan plan, double[] background, Span<double> scratch, int start, int end, CancellationToken cancellationToken)
        where TPixel : unmanaged
        where TSample : unmanaged
        where TMode : struct
    {
        var geometry = plan.Geometry;
        var width = geometry.OutputSize.Width;
        var channels = plan.Channels;
        var radius = ResamplingKernels.GetRadius(plan.Filter);

        var outputRow = scratch[..(width * channels)];
        var taps = scratch.Slice(width * channels, plan.TapsX * channels);
        var xWeights = scratch.Slice((width + plan.TapsX) * channels, plan.TapsX);
        var yWeights = scratch.Slice(((width + plan.TapsX) * channels) + plan.TapsX, plan.TapsY);
        var sums = scratch.Slice(((width + plan.TapsX) * channels) + plan.TapsX + plan.TapsY, channels);
        var rowSums = scratch.Slice(((width + plan.TapsX) * channels) + plan.TapsX + plan.TapsY + channels, channels);
        var integerEncoded = plan.Transfer is 0 && !WorkingSamples.IsFloatingPoint<TSample>();
        var vectorized = channels == 4 && Vector128.IsHardwareAccelerated && !Resampler.TestForceScalar;
        for (var y = start; y < end; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isInside = typeof(TMode) == typeof(InsideFirst);
            for (var x = 0; x < width; x++)
            {
                if (isInside)
                {
                    x = plan.Filter == ResamplingFilter.Bicubic
                        ? FilterInside<TPixel, CatmullRomKernel>(source, plan, x, y, outputRow)
                        : FilterInside<TPixel, TriangleKernel>(source, plan, x, y, outputRow);
                    if (x == width)
                        break;
                }

                var output = outputRow.Slice(x * channels, channels);
                if (!geometry.TryMapToSource(x, y, out var u, out var v))
                {
                    background.CopyTo(output);
                    continue;
                }

                geometry.GetFilterScales(x, y, u, v, out var scaleX, out var scaleY);
                if (!GetWeights(plan.Filter, u - 0.5, radius, scaleX, geometry.SourceSize.Width, xWeights, out var firstX, out var countX, out var totalX, out var insideX)
                    || !GetWeights(plan.Filter, v - 0.5, radius, scaleY, geometry.SourceSize.Height, yWeights, out var firstY, out var countY, out var totalY, out var insideY))
                {
                    background.CopyTo(output);
                    continue;
                }

                // Every pixel read is inside: so are most of those of the next output pixels
                isInside = typeof(TMode) == typeof(InsideFirst) && insideX == totalX && insideY == totalY;
                if (vectorized)
                {
                    FilterPixel<TPixel, TSample>(source, plan, background, taps, xWeights[..countX], yWeights[..countY], firstX, firstY, integerEncoded, totalX * totalY, insideX * insideY, output);
                    continue;
                }

                sums.Clear();
                for (var j = 0; j < countY; j++)
                {
                    var weightY = yWeights[j];
                    if (weightY == 0)
                        continue;

                    var samples = unsafe(MemoryMarshal.Cast<TPixel, TSample>(GetRow<TPixel>(source, firstY + j))).Slice(firstX * channels, countX * channels);
                    rowSums.Clear();
                    if (integerEncoded)
                    {
                        // The working samples of WorkingSamples.Load, computed in place: a call per row of a few pixels
                        // costs more than the sums
                        AddEncodedRow(samples, xWeights[..countX], rowSums, channels, plan.Alpha == WorkingAlpha.Premultiplied);
                        for (var c = 0; c < channels; c++)
                        {
                            sums[c] += weightY * rowSums[c];
                        }

                        continue;
                    }

                    var working = taps[..(countX * channels)];
                    WorkingSamples.Load(samples, working, plan.Alpha, plan.Transfer);
                    for (var i = 0; i < countX; i++)
                    {
                        var weightX = xWeights[i];
                        if (weightX == 0)
                            continue;

                        for (var c = 0; c < channels; c++)
                        {
                            rowSums[c] += weightX * working[(i * channels) + c];
                        }
                    }

                    for (var c = 0; c < channels; c++)
                    {
                        sums[c] += weightY * rowSums[c];
                    }
                }

                // The weights of the pixels beyond the edges read the background; normalized by the sum of all the weights
                var total = totalX * totalY;
                var outside = total - (insideX * insideY);
                for (var c = 0; c < channels; c++)
                {
                    output[c] = (sums[c] + (background[c] * outside)) / total;
                }
            }

            var row = unsafe(MemoryMarshal.Cast<TPixel, TSample>(GetRow<TPixel>(destination, y)));
            WorkingSamples.Store(outputRow, row, plan.Alpha, plan.Transfer, plan.MaxValue);
        }
    }

    /// <summary>
    /// Filters the pixels of a row from <paramref name="x"/> on, as long as every pixel their kernels read is inside the
    /// source: 1, 3 or 4 encoded bytes per pixel, moved by an affine transformation that shrinks nothing, with a kernel of 2 or 4
    /// pixels. The weights and the sums are those of <see cref="GetWeights"/> and of the scalar loop of <see cref="Filter"/>,
    /// computed in the same order, the weights of both axes together.
    /// </summary>
    /// <returns>The first pixel that is not filtered, which may read beyond the source, or the width of the canvas.</returns>
    private static int FilterInside<TPixel, TKernel>(PixelStorage source, WarpPlan plan, int x, int y, Span<double> outputRow)
        where TPixel : unmanaged
        where TKernel : struct
    {
        var geometry = plan.Geometry;
        var inverse = geometry.AffineInverse;
        var taps = typeof(TKernel) == typeof(CatmullRomKernel) ? 4 : 2;
        var channels = Unsafe.SizeOf<TPixel>();
        var reach = Vector128.Create(taps / 2.0);
        var span = Vector128.Create(taps - 1.0);
        var one = Vector128<double>.One;
        var half = Vector128.Create(0.5);
        var last = Vector128.Create((double)(geometry.SourceSize.Width - taps), geometry.SourceSize.Height - taps);

        // The position in the source: AffineTransform.TransformX and TransformY
        var xFactors = Vector128.Create(inverse.M11, inverse.M12);
        var yTerms = Vector128.Create(inverse.M21, inverse.M22) * Vector128.Create(y + 0.5);
        var offsets = Vector128.Create(inverse.OffsetX, inverse.OffsetY);

        // The factors of the samples: the alpha of the pixel for the colors of premultiplied pixels, or 1
        var premultiplied = plan.Alpha == WorkingAlpha.Premultiplied;
        var alphaMask = premultiplied ? Vector128.Create(0xFFFF_FFFF_FFFFul, 0xFFFF_FFFF_FFFFul).AsUInt16() : Vector128<ushort>.Zero;
        var unitMask = premultiplied ? Vector128.Create(0x0001_0000_0000_0000ul, 0x0001_0000_0000_0000ul).AsUInt16() : Vector128<ushort>.One;
        for (; x < geometry.OutputSize.Width; x++)
        {
            var center = (xFactors * Vector128.Create(x + 0.5)) + yTerms + offsets - half;

            // WarpGeometry.GetWindow. A coordinate that is not a number, or too large, fails the comparisons. The window of a
            // center on a pixel center has a pixel less: the weight of this pixel is exactly 0, as those of its neighbors
            var first = Vector128.Floor(center - reach) + one;
            if (!Vector128.GreaterThanOrEqualAll(first, Vector128<double>.Zero)
                || !Vector128.LessThanOrEqualAll(first, last)
                || !Vector128.EqualsAll((Vector128.Equals(Vector128.Ceiling(center + reach) - one - first, span) | Vector128.Equals(Vector128.Floor(center), center)).AsUInt64(), Vector128<ulong>.AllBitsSet))
            {
                break;
            }

            var firstX = (int)first.GetElement(0);
            var firstY = (int)first.GetElement(1);
            var distance0 = Vector128.Abs(first - center);
            var distance1 = Vector128.Abs(first + one - center);
            Vector128<double> weights0;
            Vector128<double> weights1;
            Vector128<double> weights2 = default;
            Vector128<double> weights3 = default;
            Vector128<double> totals;
            if (typeof(TKernel) == typeof(CatmullRomKernel))
            {
                // The center is between the second pixel and the third one: the kernel is that of a distance over 1 for the
                // two others (ResamplingKernels.CatmullRom)
                weights0 = CatmullRomFar(distance0);
                weights1 = CatmullRomNear(distance1);
                weights2 = CatmullRomNear(Vector128.Abs(first + Vector128.Create(2.0) - center));
                weights3 = CatmullRomFar(Vector128.Abs(first + Vector128.Create(3.0) - center));
                totals = weights0 + weights1 + weights2 + weights3;
            }
            else
            {
                weights0 = one - distance0;
                weights1 = one - distance1;
                totals = weights0 + weights1;
            }

            var total = totals.ToScalar() * totals.GetElement(1);
            if (channels is 1)
            {
                // The rows are in the lanes: a vector per column of the kernel
                var columns = taps is 4
                    ? Vector128.Create(
                        BinaryPrimitives.ReadUInt32LittleEndian(GetSamples(source, firstY, firstX, taps)),
                        BinaryPrimitives.ReadUInt32LittleEndian(GetSamples(source, firstY + 1, firstX, taps)),
                        BinaryPrimitives.ReadUInt32LittleEndian(GetSamples(source, firstY + 2, firstX, taps)),
                        BinaryPrimitives.ReadUInt32LittleEndian(GetSamples(source, firstY + 3, firstX, taps))).AsByte()
                    : Vector128.Create(
                        BinaryPrimitives.ReadUInt16LittleEndian(GetSamples(source, firstY, firstX, taps)),
                        (uint)BinaryPrimitives.ReadUInt16LittleEndian(GetSamples(source, firstY + 1, firstX, taps)),
                        0,
                        0).AsByte();
                columns = Vector128.Shuffle(columns, Vector128.Create((byte)0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15));
                Load(columns, alphaMask, unitMask, out var column0, out var column1, out var column2, out var column3);
                var weight = Vector128.Create(weights0.ToScalar());
                var rowsLow = weight * ToDoubleLower(column0);
                var rowsHigh = weight * ToDoubleUpper(column0);
                weight = Vector128.Create(weights1.ToScalar());
                rowsLow += weight * ToDoubleLower(column1);
                rowsHigh += weight * ToDoubleUpper(column1);
                if (taps is 4)
                {
                    weight = Vector128.Create(weights2.ToScalar());
                    rowsLow += weight * ToDoubleLower(column2);
                    rowsHigh += weight * ToDoubleUpper(column2);
                    weight = Vector128.Create(weights3.ToScalar());
                    rowsLow += weight * ToDoubleLower(column3);
                    rowsHigh += weight * ToDoubleUpper(column3);
                }

                var gray = (weights0.GetElement(1) * rowsLow.ToScalar()) + (weights1.GetElement(1) * rowsLow.GetElement(1));
                if (taps is 4)
                {
                    gray += weights2.GetElement(1) * rowsHigh.ToScalar();
                    gray += weights3.GetElement(1) * rowsHigh.GetElement(1);
                }

                outputRow[x] = gray / total;
                continue;
            }

            var low = Vector128<double>.Zero;
            var high = Vector128<double>.Zero;
            for (var j = 0; j < taps; j++)
            {
                var weightY = j switch
                {
                    0 => weights0.GetElement(1),
                    1 => weights1.GetElement(1),
                    2 => weights2.GetElement(1),
                    _ => weights3.GetElement(1),
                };
                if (weightY == 0)
                    continue;

                var samples = GetSamples(source, firstY + j, firstX, taps);
                Vector128<byte> bytes;
                if (channels is 4)
                {
                    bytes = taps is 4
                        ? Vector128.Create(samples)
                        : Vector128.CreateScalar(BinaryPrimitives.ReadUInt64LittleEndian(samples)).AsByte();
                }
                else
                {
                    // 3 bytes per pixel: the fourth lane is 0
                    bytes = taps is 4
                        ? Vector128.Create(BinaryPrimitives.ReadUInt64LittleEndian(samples), BinaryPrimitives.ReadUInt32LittleEndian(samples[8..])).AsByte()
                        : Vector128.CreateScalar(BinaryPrimitives.ReadUInt32LittleEndian(samples) | ((ulong)BinaryPrimitives.ReadUInt16LittleEndian(samples[4..]) << 32)).AsByte();
                    bytes = Vector128.Shuffle(bytes, Vector128.Create((byte)0, 1, 2, 255, 3, 4, 5, 255, 6, 7, 8, 255, 9, 10, 11, 255));
                }

                Load(bytes, alphaMask, unitMask, out var pixel0, out var pixel1, out var pixel2, out var pixel3);
                if (Vector256.IsHardwareAccelerated && Avx.IsSupported)
                {
                    var row = (Vector256.Create(weights0.ToScalar()) * Avx.ConvertToVector256Double(pixel0))
                        + (Vector256.Create(weights1.ToScalar()) * Avx.ConvertToVector256Double(pixel1));
                    if (taps is 4)
                    {
                        row += Vector256.Create(weights2.ToScalar()) * Avx.ConvertToVector256Double(pixel2);
                        row += Vector256.Create(weights3.ToScalar()) * Avx.ConvertToVector256Double(pixel3);
                    }

                    var sum = Vector256.Create(low, high) + (Vector256.Create(weightY) * row);
                    low = sum.GetLower();
                    high = sum.GetUpper();
                }
                else
                {
                    var weight = Vector128.Create(weights0.ToScalar());
                    var rowLow = weight * ToDoubleLower(pixel0);
                    var rowHigh = weight * ToDoubleUpper(pixel0);
                    weight = Vector128.Create(weights1.ToScalar());
                    rowLow += weight * ToDoubleLower(pixel1);
                    rowHigh += weight * ToDoubleUpper(pixel1);
                    if (taps is 4)
                    {
                        weight = Vector128.Create(weights2.ToScalar());
                        rowLow += weight * ToDoubleLower(pixel2);
                        rowHigh += weight * ToDoubleUpper(pixel2);
                        weight = Vector128.Create(weights3.ToScalar());
                        rowLow += weight * ToDoubleLower(pixel3);
                        rowHigh += weight * ToDoubleUpper(pixel3);
                    }

                    var rowWeight = Vector128.Create(weightY);
                    low += rowWeight * rowLow;
                    high += rowWeight * rowHigh;
                }
            }

            // Nothing is read from the background
            var divisor = Vector128.Create(total);
            var output = outputRow.Slice(x * channels, channels);
            (low / divisor).CopyTo(output);
            high /= divisor;
            if (channels is 4)
            {
                high.CopyTo(output[2..]);
            }
            else
            {
                output[2] = high.ToScalar();
            }
        }

        return x;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ReadOnlySpan<byte> GetSamples(PixelStorage source, int row, int column, int count)
            => unsafe(MemoryMarshal.Cast<TPixel, byte>(GetRow<TPixel>(source, row))).Slice(column * Unsafe.SizeOf<TPixel>(), count * Unsafe.SizeOf<TPixel>());

        static Vector128<double> CatmullRomNear(Vector128<double> x)
            => (((Vector128.Create(1.5) * x) - Vector128.Create(2.5)) * x * x) + Vector128<double>.One;

        static Vector128<double> CatmullRomFar(Vector128<double> x)
            => (((((Vector128.Create(-0.5) * x) + Vector128.Create(2.5)) * x) - Vector128.Create(4.0)) * x) + Vector128.Create(2.0);

        static Vector128<double> ToDoubleLower(Vector128<int> value) => Vector128.ConvertToDouble(Vector128.WidenLower(value));

        static Vector128<double> ToDoubleUpper(Vector128<int> value) => Vector128.ConvertToDouble(Vector128.WidenUpper(value));

        // The working samples of WorkingSamples.Load: the products of two bytes fit in 16 bits
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Load(Vector128<byte> bytes, Vector128<ushort> alphaMask, Vector128<ushort> unitMask, out Vector128<int> pixel0, out Vector128<int> pixel1, out Vector128<int> pixel2, out Vector128<int> pixel3)
        {
            var alphas = Vector128.Shuffle(bytes, Vector128.Create((byte)3, 3, 3, 3, 7, 7, 7, 7, 11, 11, 11, 11, 15, 15, 15, 15));
            var lower = Vector128.WidenLower(bytes) * ((Vector128.WidenLower(alphas) & alphaMask) | unitMask);
            var upper = Vector128.WidenUpper(bytes) * ((Vector128.WidenUpper(alphas) & alphaMask) | unitMask);
            pixel0 = Vector128.WidenLower(lower).AsInt32();
            pixel1 = Vector128.WidenUpper(lower).AsInt32();
            pixel2 = Vector128.WidenLower(upper).AsInt32();
            pixel3 = Vector128.WidenUpper(upper).AsInt32();
        }
    }

    /// <summary>
    /// Filters a pixel of 4 working samples as the scalar loop of <see cref="Filter"/> does, the sums of samples 0 and 1 in
    /// the lanes of one vector and those of samples 2 and 3 in another, each lane in the order of the scalar sums.
    /// </summary>
    private static void FilterPixel<TPixel, TSample>(PixelStorage source, WarpPlan plan, double[] background, Span<double> taps, ReadOnlySpan<double> xWeights, ReadOnlySpan<double> yWeights, int firstX, int firstY, bool integerEncoded, double total, double inside, Span<double> output)
        where TPixel : unmanaged
        where TSample : unmanaged
    {
        var premultiplied = plan.Alpha == WorkingAlpha.Premultiplied;
        var sumLow = Vector128<double>.Zero;
        var sumHigh = Vector128<double>.Zero;
        for (var j = 0; j < yWeights.Length; j++)
        {
            var weightY = yWeights[j];
            if (weightY == 0)
                continue;

            var samples = unsafe(MemoryMarshal.Cast<TPixel, TSample>(GetRow<TPixel>(source, firstY + j))).Slice(firstX * 4, xWeights.Length * 4);
            var rowLow = Vector128<double>.Zero;
            var rowHigh = Vector128<double>.Zero;
            if (integerEncoded)
            {
                for (var i = 0; i < xWeights.Length; i++)
                {
                    var weight = xWeights[i];
                    if (weight == 0)
                        continue;

                    var pixel = samples.Slice(i * 4, 4);
                    double alpha = WorkingSamples.ToInt(pixel[3]);
                    var low = Vector128.Create((double)WorkingSamples.ToInt(pixel[0]), WorkingSamples.ToInt(pixel[1]));
                    var high = Vector128.Create(WorkingSamples.ToInt(pixel[2]), premultiplied ? 1 : alpha);
                    if (premultiplied)
                    {
                        var factor = Vector128.Create(alpha);
                        low *= factor;
                        high *= factor;
                    }

                    var weights = Vector128.Create(weight);
                    rowLow += weights * low;
                    rowHigh += weights * high;
                }
            }
            else
            {
                var working = taps[..(xWeights.Length * 4)];
                WorkingSamples.Load(samples, working, plan.Alpha, plan.Transfer);
                ref var workingStart = ref unsafe(MemoryMarshal.GetReference(working));
                for (var i = 0; i < xWeights.Length; i++)
                {
                    var weight = xWeights[i];
                    if (weight == 0)
                        continue;

                    var weights = Vector128.Create(weight);
                    unsafe
                    {
                        rowLow += weights * Vector128.LoadUnsafe(ref workingStart, (nuint)(i * 4));
                        rowHigh += weights * Vector128.LoadUnsafe(ref workingStart, (nuint)((i * 4) + 2));
                    }
                }
            }

            var rowWeight = Vector128.Create(weightY);
            sumLow += rowWeight * rowLow;
            sumHigh += rowWeight * rowHigh;
        }

        // The weights of the pixels beyond the edges read the background; normalized by the sum of all the weights
        var outside = Vector128.Create(total - inside);
        var divisor = Vector128.Create(total);
        unsafe
        {
            ref var backgroundStart = ref MemoryMarshal.GetArrayDataReference(background);
            ref var outputStart = ref MemoryMarshal.GetReference(output);
            ((sumLow + (Vector128.LoadUnsafe(ref backgroundStart) * outside)) / divisor).StoreUnsafe(ref outputStart);
            ((sumHigh + (Vector128.LoadUnsafe(ref backgroundStart, 2) * outside)) / divisor).StoreUnsafe(ref outputStart, 2);
        }
    }

    /// <summary>
    /// Adds the weighted working samples of the integer samples of one row, as stored (<c>v</c>, or <c>v a</c> for the colors
    /// of premultiplied pixels): the products of <see cref="WorkingSamples.Load"/>, in the same order.
    /// </summary>
    private static void AddEncodedRow<TSample>(ReadOnlySpan<TSample> samples, ReadOnlySpan<double> weights, Span<double> sums, int channels, bool premultiplied)
        where TSample : unmanaged
    {
        for (var i = 0; i < weights.Length; i++)
        {
            var weight = weights[i];
            if (weight == 0)
                continue;

            var pixel = samples.Slice(i * channels, channels);
            if (premultiplied)
            {
                double alpha = WorkingSamples.ToInt(pixel[3]);
                sums[0] += weight * (WorkingSamples.ToInt(pixel[0]) * alpha);
                sums[1] += weight * (WorkingSamples.ToInt(pixel[1]) * alpha);
                sums[2] += weight * (WorkingSamples.ToInt(pixel[2]) * alpha);
                sums[3] += weight * alpha;
                continue;
            }

            for (var c = 0; c < channels; c++)
            {
                sums[c] += weight * WorkingSamples.ToInt(pixel[c]);
            }
        }
    }

    /// <summary>
    /// Computes the weights of the source pixels around <paramref name="center"/> (in pixel indices) on one axis: the sum of
    /// all of them, and those of the pixels inside the source with their sum.
    /// </summary>
    /// <returns><see langword="false"/> when no pixel of the source is read.</returns>
    private static bool GetWeights(ResamplingFilter filter, double center, double radius, double scale, int length, Span<double> weights, out int first, out int count, out double total, out double inside)
    {
        first = 0;
        count = 0;
        total = 0;
        inside = 0;
        if (!WarpGeometry.GetWindow(filter, center, radius * scale, out var low, out var high) || high < 0 || low >= length)
            return false;

        var start = Math.Max(low, 0);
        var stop = Math.Min(high, length - 1);
        first = (int)start;
        count = (int)(stop - start + 1);

        // The kernels of the default filters are inlined in their own loop; the weights are the same
        switch (filter)
        {
            case ResamplingFilter.Bicubic:
                AddWeights<CatmullRomKernel>(filter, center, scale, low, high, start, stop, weights, ref total, ref inside);
                break;
            case ResamplingFilter.Bilinear:
                AddWeights<TriangleKernel>(filter, center, scale, low, high, start, stop, weights, ref total, ref inside);
                break;
            default:
                AddWeights<AnyKernel>(filter, center, scale, low, high, start, stop, weights, ref total, ref inside);
                break;
        }

        return true;
    }

    // Every weight is added in increasing order, those inside the source to their own sum too: when every pixel read is
    // inside, both sums are the same number and nothing is read from the background
    private static void AddWeights<TKernel>(ResamplingFilter filter, double center, double scale, long low, long high, long start, long stop, Span<double> weights, ref double total, ref double inside)
        where TKernel : struct
    {
        if (low < start)
        {
            AddOutsideWeights<TKernel>(filter, center, scale, low, start - 1, ref total);
        }

        for (var i = start; i <= stop; i++)
        {
            var weight = GetWeight<TKernel>(filter, center, scale, i);
            total += weight;
            weights[(int)(i - start)] = weight;
            inside += weight;
        }

        if (high > stop)
        {
            AddOutsideWeights<TKernel>(filter, center, scale, stop + 1, high, ref total);
        }
    }

    // The weights of the pixels outside the source only count in the total. Past MaxOutsideWeights pixels on a side (a
    // kernel widened far beyond the source), each run of pixels counts as many times the weight of its middle: the sum of
    // the weights of a box is exact, the others are close, and the work does not grow with the widening
    private static void AddOutsideWeights<TKernel>(ResamplingFilter filter, double center, double scale, long first, long last, ref double total)
        where TKernel : struct
    {
        var count = last - first + 1;
        if (count <= MaxOutsideWeights)
        {
            for (var i = first; i <= last; i++)
            {
                total += GetWeight<TKernel>(filter, center, scale, i);
            }

            return;
        }

        var step = (count + MaxOutsideWeights - 1) / MaxOutsideWeights;
        for (var i = first; i <= last; i += step)
        {
            var length = Math.Min(step, last - i + 1);
            var x = (i + ((length - 1) / 2.0) - center) / scale;
            total += length * GetKernel<TKernel>(filter, x);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double GetWeight<TKernel>(ResamplingFilter filter, double center, double scale, long i)
        where TKernel : struct
    {
        // A division by 1 is exact: the common unscaled kernels skip it. Every pixel of the footprint of a box counts the
        // same: rounding must not move its boundaries
        var x = scale == 1 ? i - center : (i - center) / scale;
        return GetKernel<TKernel>(filter, x);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double GetKernel<TKernel>(ResamplingFilter filter, double x)
        where TKernel : struct
        => typeof(TKernel) == typeof(CatmullRomKernel) ? ResamplingKernels.CatmullRom(x)
            : typeof(TKernel) == typeof(TriangleKernel) ? ResamplingKernels.Triangle(x)
            : filter is ResamplingFilter.Box ? 1 : ResamplingKernels.Evaluate(filter, x);

    /// <summary>The mode of <see cref="Filter"/> that filters the pixels it can with <see cref="FilterInside"/>.</summary>
    private struct InsideFirst;

    /// <summary>The mode of <see cref="Filter"/> that filters every pixel in its loop.</summary>
    private struct EveryPixel;

    private struct CatmullRomKernel;

    private struct TriangleKernel;

    private struct AnyKernel;

    /// <summary>The background of one frame, shared by the workers (read-only).</summary>
    private sealed class WarpContext<TPixel>(double[] background, TPixel storedBackground)
        where TPixel : unmanaged
    {
        /// <summary>Gets the working samples of the background.</summary>
        public double[] Background { get; } = background;

        /// <summary>Gets the pixel the working samples of the background store.</summary>
        public TPixel StoredBackground { get; } = storedBackground;
    }
}
