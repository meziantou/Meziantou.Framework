using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Binarizes frames of one pixel format and size (<see cref="ThresholdOptions"/>): every pixel becomes the upper or the
/// lower color depending on whether its luminance is greater than its threshold. The working memory is rented when the
/// instance is created, before any pixel changes.
/// </summary>
internal sealed class Thresholder : IDisposable
{
    /// <summary>2^52: the integers below it, and their sums and differences below it, are exact in <see cref="double"/>.</summary>
    private const ulong ExactDoubleLimit = 1UL << 52;

    private readonly ThresholdOptions _options;
    private readonly PixelFormat _format;
    private readonly int _width;
    private readonly int _height;
    private readonly int _bytesPerPixel;
    private readonly uint _max;
    private readonly byte[] _colors;
    private readonly ulong _upper;
    private readonly ulong _lower;
    private readonly PooledBuffer _row;
    private readonly PooledBuffer? _luma;
    private readonly PooledBuffer? _sums;

    /// <summary>Rents the working memory: one row, and for the adaptive methods the luminance of a frame and two sums per column.</summary>
    /// <exception cref="ImageResourceLimitException">The working memory exceeds the allocation limit.</exception>
    public Thresholder(AllocationScope scope, PixelFormat format, Size size, ThresholdOptions options)
    {
        _options = options;
        _format = format;
        _width = size.Width;
        _height = size.Height;
        _bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        _max = (uint)(ToneSamples.GetLevelCount(format) - 1);
        _colors = new byte[2 * _bytesPerPixel];
        Store(options.UpperColor, format, _colors.AsSpan(0, _bytesPerPixel));
        Store(options.LowerColor, format, _colors.AsSpan(_bytesPerPixel));
        Span<byte> bits = stackalloc byte[sizeof(ulong)];
        bits.Clear();
        _colors.AsSpan(0, _bytesPerPixel).CopyTo(bits);
        _upper = BitConverter.ToUInt64(bits);
        _colors.AsSpan(_bytesPerPixel).CopyTo(bits);
        _lower = BitConverter.ToUInt64(bits);

        _row = ToneSamples.RentRow(scope, _width);
        try
        {
            if (IsAdaptive(options.Method))
            {
                var lumaBytes = (long)_width * _height * sizeof(ushort);
                var sumBytes = (long)_width * 2 * sizeof(long);
                if (lumaBytes > CheckedSizes.MaxBufferLength || sumBytes > CheckedSizes.MaxBufferLength)
                    throw CheckedSizes.CreateOverflowException(scope.Limits);

                _luma = scope.Rent((int)lumaBytes, AllocationKind.Temporary, clear: false);
                _sums = scope.Rent((int)sumBytes, AllocationKind.Temporary, clear: false);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Checks that the pixels have discrete levels and that the pixel format stores both colors exactly, so that nothing is
    /// lost silently.
    /// </summary>
    /// <exception cref="UnsupportedImageFeatureException">The pixel format is a floating-point one.</exception>
    /// <exception cref="ArgumentException">A color cannot be stored exactly.</exception>
    public static void Validate(PixelFormat format, ThresholdOptions options)
    {
        if (PixelFormats.IsFloatingPoint(format))
            throw new UnsupportedImageFeatureException(
                $"A threshold compares the levels of integer samples, but {format} samples are floating-point values. Convert the image to Rgba64 with Image.CloneAs first to threshold it.",
                ImageFormat.Unknown,
                "Threshold of floating-point samples");

        if (!PixelConverter.IsExactlyRepresentable(options.UpperColor, format))
            throw new ArgumentException(CreateColorMessage("upper", options.UpperColor, format), nameof(options));

        if (!PixelConverter.IsExactlyRepresentable(options.LowerColor, format))
            throw new ArgumentException(CreateColorMessage("lower", options.LowerColor, format), nameof(options));
    }

    /// <summary>Gets a value indicating whether a method needs the neighborhood of each pixel.</summary>
    public static bool IsAdaptive(ThresholdMethod method) => method is ThresholdMethod.Mean or ThresholdMethod.Sauvola or ThresholdMethod.Bradley;

    /// <summary>Binarizes the pixels of a frame in place.</summary>
    /// <param name="lease">The lease of the frame.</param>
    /// <param name="level">The threshold of the global methods, on the scale of the samples; ignored by the adaptive ones.</param>
    /// <param name="cancellationToken">The token checked between row bands.</param>
    public void Apply(scoped in PixelLease lease, double level, CancellationToken cancellationToken)
    {
        if (_luma is null)
        {
            ApplyGlobal(lease, level, cancellationToken);
        }
        else
        {
            ApplyAdaptive(lease, cancellationToken);
        }
    }

    public void Dispose()
    {
        _row.Dispose();
        _luma?.Dispose();
        _sums?.Dispose();
    }

    private static string CreateColorMessage(string name, Rgba64 color, PixelFormat format)
    {
        return string.Create(CultureInfo.InvariantCulture, $"The {name} color ({color.R}, {color.G}, {color.B}, {color.A}) cannot be stored exactly in {format} pixels: a pixel format without alpha needs an opaque color, a gray one a gray color, and an 8-bit one samples that are multiples of 257.");
    }

    private static void Store(Rgba64 color, PixelFormat format, Span<byte> destination)
    {
        ReadOnlySpan<Rgba64> source = [color];
        PixelConverter.ConvertRow(PixelFormat.Rgba64, unsafe(MemoryMarshal.AsBytes(source)), format, destination);
    }

    /// <summary>
    /// Gets the lowest luma above a threshold: <c>luma &gt; level</c> is <c>luma &gt;= floor(level) + 1</c> for integer lumas. A
    /// threshold that is not a number has no luma above it.
    /// </summary>
    internal static int GetLowestLumaAbove(double level, uint max)
    {
        if (double.IsNaN(level) || level >= max)
            return (int)max + 1;

        return level < 0 ? 0 : (int)Math.Floor(level) + 1;
    }

    /// <summary>Replaces each luma of a row by a mask: <c>0xFFFF</c> when it is at least <paramref name="lowest"/>, 0 otherwise.</summary>
    internal static void CompareLuma(Span<ushort> luma, int lowest)
    {
        if (lowest <= 0)
        {
            luma.Fill(ushort.MaxValue);
            return;
        }

        if (lowest > ushort.MaxValue)
        {
            luma.Clear();
            return;
        }

        var i = 0;
        if (Vector128.IsHardwareAccelerated && !Resampler.TestForceScalar)
        {
            ref var start = ref unsafe(MemoryMarshal.GetReference(luma));
            var threshold = Vector128.Create((ushort)lowest);
            for (; i + Vector128<ushort>.Count <= luma.Length; i += Vector128<ushort>.Count)
            {
                unsafe { Vector128.GreaterThanOrEqual(Vector128.LoadUnsafe(ref start, (nuint)i), threshold).StoreUnsafe(ref start, (nuint)i); }
            }
        }

        for (; i < luma.Length; i++)
        {
            luma[i] = luma[i] >= lowest ? ushort.MaxValue : (ushort)0;
        }
    }

    /// <summary>Stores the upper color in the pixels whose mask is <c>0xFFFF</c>, and the lower color in the others (mask 0).</summary>
    internal void StoreColors(ReadOnlySpan<ushort> mask, Span<byte> row)
    {
        var x = Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian && !Resampler.TestForceScalar ? StoreColorsVector(mask, row) : 0;
        StoreColorsScalar(mask[x..], row[(x * _bytesPerPixel)..]);
    }

    /// <summary>The scalar reference of <see cref="StoreColors"/>.</summary>
    internal void StoreColorsScalar(ReadOnlySpan<ushort> mask, Span<byte> row)
    {
        switch (_bytesPerPixel)
        {
            case 1:
                for (var x = 0; x < mask.Length; x++)
                {
                    row[x] = (byte)(mask[x] != 0 ? _upper : _lower);
                }

                break;

            case 2:
                var pixels16 = unsafe(MemoryMarshal.Cast<byte, ushort>(row));
                for (var x = 0; x < mask.Length; x++)
                {
                    pixels16[x] = (ushort)(mask[x] != 0 ? _upper : _lower);
                }

                break;

            case 4:
                var pixels32 = unsafe(MemoryMarshal.Cast<byte, uint>(row));
                for (var x = 0; x < mask.Length; x++)
                {
                    pixels32[x] = (uint)(mask[x] != 0 ? _upper : _lower);
                }

                break;

            case 8:
                var pixels64 = unsafe(MemoryMarshal.Cast<byte, ulong>(row));
                for (var x = 0; x < mask.Length; x++)
                {
                    pixels64[x] = mask[x] != 0 ? _upper : _lower;
                }

                break;

            default:
                // 3 and 6 bytes: every pixel but the last is written with the bytes that follow it, which the next one overwrites
                var size = _bytesPerPixel;
                var last = mask.Length - 1;
                for (var x = 0; x < last; x++)
                {
                    var color = mask[x] != 0 ? _upper : _lower;
                    if (size == 3)
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(row[(3 * x)..], (uint)color);
                    }
                    else
                    {
                        BinaryPrimitives.WriteUInt64LittleEndian(row[(6 * x)..], color);
                    }
                }

                if (last >= 0)
                {
                    var color = mask[last] != 0 ? _upper : _lower;
                    for (var b = 0; b < size; b++)
                    {
                        row[(last * size) + b] = (byte)(color >> (8 * b));
                    }
                }

                break;
        }
    }

    /// <summary>Adds the lumas of a row to the sums and the sums of squares of each column.</summary>
    private static void AddRow(ReadOnlySpan<ushort> row, Span<long> columnSums, Span<long> columnSquares)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated && !Resampler.TestForceScalar)
        {
            ref var values = ref unsafe(MemoryMarshal.GetReference(row));
            ref var sums = ref unsafe(MemoryMarshal.GetReference(columnSums[..row.Length]));
            ref var squares = ref unsafe(MemoryMarshal.GetReference(columnSquares[..row.Length]));
            for (; x + 4 <= row.Length; x += 4)
            {
                // A square of a 16-bit value fits in 32 bits
                var value = Vector128.WidenLower(unsafe(Vector128.CreateScalarUnsafe(unsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref values, x)))))).AsUInt16());
                var (valueLow, valueHigh) = Vector128.Widen(value);
                var (squareLow, squareHigh) = Vector128.Widen(value * value);
                unsafe { (Vector128.LoadUnsafe(ref sums, (nuint)x) + valueLow.AsInt64()).StoreUnsafe(ref sums, (nuint)x); }
                unsafe { (Vector128.LoadUnsafe(ref sums, (nuint)(x + 2)) + valueHigh.AsInt64()).StoreUnsafe(ref sums, (nuint)(x + 2)); }
                unsafe { (Vector128.LoadUnsafe(ref squares, (nuint)x) + squareLow.AsInt64()).StoreUnsafe(ref squares, (nuint)x); }
                unsafe { (Vector128.LoadUnsafe(ref squares, (nuint)(x + 2)) + squareHigh.AsInt64()).StoreUnsafe(ref squares, (nuint)(x + 2)); }
            }
        }

        for (; x < row.Length; x++)
        {
            long value = row[x];
            columnSums[x] += value;
            columnSquares[x] += value * value;
        }
    }

    /// <summary>Adds the lumas of a row that the windows read <paramref name="count"/> times to the sums and the sums of squares of each column.</summary>
    private static void AddRepeatedRow(ReadOnlySpan<ushort> row, long count, Span<long> columnSums, Span<long> columnSquares)
    {
        for (var x = 0; x < row.Length; x++)
        {
            long value = row[x];
            columnSums[x] += count * value;
            columnSquares[x] += count * value * value;
        }
    }

    /// <summary>Removes the lumas of a row from the sums and the sums of squares of each column.</summary>
    private static void RemoveRow(ReadOnlySpan<ushort> row, Span<long> columnSums, Span<long> columnSquares)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated && !Resampler.TestForceScalar)
        {
            ref var values = ref unsafe(MemoryMarshal.GetReference(row));
            ref var sums = ref unsafe(MemoryMarshal.GetReference(columnSums[..row.Length]));
            ref var squares = ref unsafe(MemoryMarshal.GetReference(columnSquares[..row.Length]));
            for (; x + 4 <= row.Length; x += 4)
            {
                var value = Vector128.WidenLower(unsafe(Vector128.CreateScalarUnsafe(unsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref values, x)))))).AsUInt16());
                var (valueLow, valueHigh) = Vector128.Widen(value);
                var (squareLow, squareHigh) = Vector128.Widen(value * value);
                unsafe { (Vector128.LoadUnsafe(ref sums, (nuint)x) - valueLow.AsInt64()).StoreUnsafe(ref sums, (nuint)x); }
                unsafe { (Vector128.LoadUnsafe(ref sums, (nuint)(x + 2)) - valueHigh.AsInt64()).StoreUnsafe(ref sums, (nuint)(x + 2)); }
                unsafe { (Vector128.LoadUnsafe(ref squares, (nuint)x) - squareLow.AsInt64()).StoreUnsafe(ref squares, (nuint)x); }
                unsafe { (Vector128.LoadUnsafe(ref squares, (nuint)(x + 2)) - squareHigh.AsInt64()).StoreUnsafe(ref squares, (nuint)(x + 2)); }
            }
        }

        for (; x < row.Length; x++)
        {
            long value = row[x];
            columnSums[x] -= value;
            columnSquares[x] -= value * value;
        }
    }

    /// <summary>
    /// Replaces the lumas of a row by those of another one in the sums and the sums of squares of each column: the result of
    /// <see cref="RemoveRow"/> followed by <see cref="AddRow"/>, in one pass over the sums.
    /// </summary>
    private static void ReplaceRow(ReadOnlySpan<ushort> leaving, ReadOnlySpan<ushort> entering, Span<long> columnSums, Span<long> columnSquares)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated && !Resampler.TestForceScalar)
        {
            ref var leavingValues = ref unsafe(MemoryMarshal.GetReference(leaving[..entering.Length]));
            ref var enteringValues = ref unsafe(MemoryMarshal.GetReference(entering));
            ref var sums = ref unsafe(MemoryMarshal.GetReference(columnSums[..entering.Length]));
            ref var squares = ref unsafe(MemoryMarshal.GetReference(columnSquares[..entering.Length]));
            for (; x + 4 <= entering.Length; x += 4)
            {
                // The differences of the values fit in 32 bits, and each square in 32 unsigned bits
                var removed = Vector128.WidenLower(unsafe(Vector128.CreateScalarUnsafe(unsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref leavingValues, x)))))).AsUInt16());
                var added = Vector128.WidenLower(unsafe(Vector128.CreateScalarUnsafe(unsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref enteringValues, x)))))).AsUInt16());
                var (differenceLow, differenceHigh) = Vector128.Widen((added - removed).AsInt32());
                var (removedLow, removedHigh) = Vector128.Widen(removed * removed);
                var (addedLow, addedHigh) = Vector128.Widen(added * added);
                unsafe { (Vector128.LoadUnsafe(ref sums, (nuint)x) + differenceLow).StoreUnsafe(ref sums, (nuint)x); }
                unsafe { (Vector128.LoadUnsafe(ref sums, (nuint)(x + 2)) + differenceHigh).StoreUnsafe(ref sums, (nuint)(x + 2)); }
                unsafe { (Vector128.LoadUnsafe(ref squares, (nuint)x) + (addedLow - removedLow).AsInt64()).StoreUnsafe(ref squares, (nuint)x); }
                unsafe { (Vector128.LoadUnsafe(ref squares, (nuint)(x + 2)) + (addedHigh - removedHigh).AsInt64()).StoreUnsafe(ref squares, (nuint)(x + 2)); }
            }
        }

        for (; x < entering.Length; x++)
        {
            long removed = leaving[x];
            long added = entering[x];
            columnSums[x] += added - removed;
            columnSquares[x] += (added * added) - (removed * removed);
        }
    }

    /// <summary>Stores the colors of the first pixels of a row with vectors; returns the number of pixels stored.</summary>
    private int StoreColorsVector(ReadOnlySpan<ushort> mask, Span<byte> row)
    {
        // The stores go through a reference: the slice throws for a row shorter than the pixels of the mask
        row = row[..(mask.Length * _bytesPerPixel)];
        ref var input = ref unsafe(MemoryMarshal.GetReference(mask));
        ref var output = ref unsafe(MemoryMarshal.GetReference(row));
        var x = 0;
        switch (_bytesPerPixel)
        {
            case 1:
            {
                var upper = Vector128.Create((byte)_upper);
                var lower = Vector128.Create((byte)_lower);
                for (; x + 16 <= mask.Length; x += 16)
                {
                    var selected = Vector128.Narrow(unsafe(Vector128.LoadUnsafe(ref input, (nuint)x)), unsafe(Vector128.LoadUnsafe(ref input, (nuint)(x + 8))));
                    unsafe { Vector128.ConditionalSelect(selected, upper, lower).StoreUnsafe(ref output, (nuint)x); }
                }

                break;
            }

            case 2:
            {
                var upper = Vector128.Create((ushort)_upper).AsByte();
                var lower = Vector128.Create((ushort)_lower).AsByte();
                for (; x + 8 <= mask.Length; x += 8)
                {
                    var selected = unsafe(Vector128.LoadUnsafe(ref input, (nuint)x)).AsByte();
                    unsafe { Vector128.ConditionalSelect(selected, upper, lower).StoreUnsafe(ref output, (nuint)(2 * x)); }
                }

                break;
            }

            case 4:
            {
                var upper = Vector128.Create((uint)_upper).AsByte();
                var lower = Vector128.Create((uint)_lower).AsByte();
                for (; x + 8 <= mask.Length; x += 8)
                {
                    var (low, high) = Vector128.Widen(unsafe(Vector128.LoadUnsafe(ref input, (nuint)x)).AsInt16());
                    unsafe { Vector128.ConditionalSelect(low.AsByte(), upper, lower).StoreUnsafe(ref output, (nuint)(4 * x)); }
                    unsafe { Vector128.ConditionalSelect(high.AsByte(), upper, lower).StoreUnsafe(ref output, (nuint)((4 * x) + 16)); }
                }

                break;
            }

            case 3:
            {
                // 4 pixels of 3 bytes per 16 bytes written: the last 4 bytes are written again with the next pixels
                var upper = Vector128.Create((byte)_upper, (byte)(_upper >> 8), (byte)(_upper >> 16), (byte)_upper, (byte)(_upper >> 8), (byte)(_upper >> 16), (byte)_upper, (byte)(_upper >> 8), (byte)(_upper >> 16), (byte)_upper, (byte)(_upper >> 8), (byte)(_upper >> 16), (byte)_upper, (byte)(_upper >> 8), (byte)(_upper >> 16), (byte)_upper);
                var lower = Vector128.Create((byte)_lower, (byte)(_lower >> 8), (byte)(_lower >> 16), (byte)_lower, (byte)(_lower >> 8), (byte)(_lower >> 16), (byte)_lower, (byte)(_lower >> 8), (byte)(_lower >> 16), (byte)_lower, (byte)(_lower >> 8), (byte)(_lower >> 16), (byte)_lower, (byte)(_lower >> 8), (byte)(_lower >> 16), (byte)_lower);
                var expand = Vector128.Create((byte)0, 0, 0, 2, 2, 2, 4, 4, 4, 6, 6, 6, 6, 6, 6, 6);
                for (; x + 6 <= mask.Length; x += 4)
                {
                    var selected = Vector128.Shuffle(Vector128.CreateScalar(unsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref input, x))))).AsByte(), expand);
                    Vector128.ConditionalSelect(selected, upper, lower).CopyTo(row[(3 * x)..]);
                }

                break;
            }

            case 8:
            {
                var upper = Vector128.Create(_upper).AsByte();
                var lower = Vector128.Create(_lower).AsByte();
                for (; x + 4 <= mask.Length; x += 4)
                {
                    var (low, high) = Vector128.Widen(Vector128.WidenLower(unsafe(Vector128.CreateScalarUnsafe(unsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref input, x)))))).AsInt16()));
                    unsafe { Vector128.ConditionalSelect(low.AsByte(), upper, lower).StoreUnsafe(ref output, (nuint)(8 * x)); }
                    unsafe { Vector128.ConditionalSelect(high.AsByte(), upper, lower).StoreUnsafe(ref output, (nuint)((8 * x) + 16)); }
                }

                break;
            }
        }

        return x;
    }

    private void ApplyGlobal(scoped in PixelLease lease, double level, CancellationToken cancellationToken)
    {
        var samples = ToneSamples.GetSamples(_row, _width);
        var luma = ToneSamples.GetLuma(_row, _width);
        var lowest = GetLowestLumaAbove(level, _max);
        for (var y = 0; y < _height; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var row = lease.GetRowBytes(y)[..(_width * _bytesPerPixel)];
            ToneSamples.ReadLuma(_format, row, samples, luma);
            CompareLuma(luma, lowest);
            StoreColors(luma, row);
        }
    }

    private void ApplyAdaptive(scoped in PixelLease lease, CancellationToken cancellationToken)
    {
        // The luminance of the whole frame is kept, since the windows read rows that are already binarized
        var samples = ToneSamples.GetSamples(_row, _width);
        var luma = unsafe(MemoryMarshal.Cast<byte, ushort>(_luma!.Span))[..(_width * _height)];
        for (var y = 0; y < _height; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ToneSamples.ReadLuma(_format, lease.GetRowBytes(y)[..(_width * _bytesPerPixel)], samples, luma.Slice(y * _width, _width));
        }

        // The sums and the sums of squares of the window rows, per column
        var sums = unsafe(MemoryMarshal.Cast<byte, long>(_sums!.Span))[..(2 * _width)];
        var columnSums = sums[.._width];
        var columnSquares = sums[_width..];
        sums.Clear();

        var options = _options;
        var edgeMode = options.EdgeMode;
        var radius = options.WindowSize / 2;
        var area = (long)options.WindowSize * options.WindowSize;

        // The numerator of the variance fits in 64 bits when area^2 max^2 does: the sums of squares are at most area max^2.
        // Mean and Bradley are both "scale * mean - offset": Mean scales by 1 (exact), Bradley subtracts 0 (exact).
        var bradley = options.Method == ThresholdMethod.Bradley;
        var window = new AdaptiveWindow
        {
            Radius = radius,
            EdgeMode = edgeMode,
            Area = area,
            Sauvola = options.Method == ThresholdMethod.Sauvola,
            MeanScale = bradley ? 1 - options.BradleyT : 1,
            Offset = bradley ? 0 : options.Offset * _max,
            K = options.SauvolaK,
            Range = options.SauvolaR * _max,
            ExactInt64 = (UInt128)(ulong)area * (ulong)area * _max * _max <= long.MaxValue,
            Reciprocals = options.Method == ThresholdMethod.Sauvola && (UInt128)(ulong)area * (ulong)area * _max * _max < ExactDoubleLimit && !Resampler.TestForceScalar,
            InverseArea = 1 / (double)area,
            InverseAreaSquared = 1 / ((double)area * area),
            InverseRange = 1 / (options.SauvolaR * _max),
        };
        var mask = ToneSamples.GetLuma(_row, _width);
        for (var row = 0; row < _height; row++)
        {
            var count = ConvolutionPlan.CountReads(row, _height, radius, edgeMode);
            if (count == 1)
            {
                AddRow(luma.Slice(row * _width, _width), columnSums, columnSquares);
            }
            else if (count > 1)
            {
                AddRepeatedRow(luma.Slice(row * _width, _width), count, columnSums, columnSquares);
            }
        }

        for (var y = 0; y < _height; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (y > 0)
            {
                var leavingRow = ConvolutionPlan.MapIndex(y - 1 - radius, _height, edgeMode);
                var enteringRow = ConvolutionPlan.MapIndex(y + radius, _height, edgeMode);
                if (leavingRow >= 0 && enteringRow >= 0)
                {
                    ReplaceRow(luma.Slice(leavingRow * _width, _width), luma.Slice(enteringRow * _width, _width), columnSums, columnSquares);
                }
                else if (leavingRow >= 0)
                {
                    RemoveRow(luma.Slice(leavingRow * _width, _width), columnSums, columnSquares);
                }
                else if (enteringRow >= 0)
                {
                    AddRow(luma.Slice(enteringRow * _width, _width), columnSums, columnSquares);
                }
            }

            long sum = 0;
            long squares = 0;
            if (options.WindowSize > _width)
            {
                for (var column = 0; column < _width; column++)
                {
                    long count = ConvolutionPlan.CountReads(column, _width, radius, edgeMode);
                    sum += count * columnSums[column];
                    squares += count * columnSquares[column];
                }
            }
            else
            {
                for (var i = -radius; i <= radius; i++)
                {
                    var column = ConvolutionPlan.MapIndex(i, _width, edgeMode);
                    if (column >= 0)
                    {
                        sum += columnSums[column];
                        squares += columnSquares[column];
                    }
                }
            }

            ComputeAdaptiveMask(luma.Slice(y * _width, _width), columnSums, columnSquares, mask, window, sum, squares);
            StoreColors(mask, lease.GetRowBytes(y)[..(_width * _bytesPerPixel)]);
        }
    }

    /// <summary>
    /// Compares each luma of a row to the threshold of its window: <c>0xFFFF</c> in <paramref name="mask"/> when it is greater,
    /// 0 otherwise. <paramref name="sum"/> and <paramref name="squares"/> are the sums of the window of the first pixel.
    /// </summary>
    private static void ComputeAdaptiveMask(ReadOnlySpan<ushort> lumaRow, ReadOnlySpan<long> columnSums, ReadOnlySpan<long> columnSquares, Span<ushort> mask, in AdaptiveWindow window, long sum, long squares)
    {
        var width = lumaRow.Length;
        var radius = window.Radius;

        // Inside the frame, the columns that leave and enter the window are themselves
        var interiorStart = Math.Min(radius, width);
        var interiorEnd = Math.Max(interiorStart, width - radius - 1);
        var x = 0;
        for (; x < interiorStart; x++)
        {
            mask[x] = window.Reciprocals ? CompareSauvola(lumaRow[x], sum, squares, window) : Compare(lumaRow[x], sum, squares, window);
            MoveWindow(x, width, columnSums, columnSquares, window, ref sum, ref squares);
        }

        var sums = columnSums[..width];
        var squareSums = columnSquares[..width];
        if (!window.Sauvola)
        {
            var area = (double)window.Area;
            var scale = window.MeanScale;
            var offset = window.Offset;
            for (; x < interiorEnd; x++)
            {
                var threshold = (sum / area * scale) - offset;
                mask[x] = lumaRow[x] > threshold ? (ushort)0xFFFF : (ushort)0;
                sum += sums[x + radius + 1] - sums[x - radius];
            }
        }
        else
        {
            if (window.Reciprocals && Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian)
            {
                x = CompareSauvolaRow(lumaRow, sums, squareSums, mask, window, x, interiorEnd, ref sum, ref squares);
            }

            for (; x < interiorEnd; x++)
            {
                mask[x] = window.Reciprocals ? CompareSauvola(lumaRow[x], sum, squares, window) : Compare(lumaRow[x], sum, squares, window);
                sum += sums[x + radius + 1] - sums[x - radius];
                squares += squareSums[x + radius + 1] - squareSums[x - radius];
            }
        }

        for (; x < width; x++)
        {
            mask[x] = window.Reciprocals ? CompareSauvola(lumaRow[x], sum, squares, window) : Compare(lumaRow[x], sum, squares, window);
            MoveWindow(x, width, columnSums, columnSquares, window, ref sum, ref squares);
        }
    }

    /// <summary>Gets the mask of a luma: <c>0xFFFF</c> when it is greater than the threshold of its window, 0 otherwise.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort Compare(ushort luma, long sum, long squares, in AdaptiveWindow window)
    {
        var area = window.Area;
        var mean = (double)sum / area;
        double threshold;
        if (window.Sauvola)
        {
            // Exact: the numerator of the variance is never negative, and computed in 64 bits only when it cannot overflow
            var numerator = window.ExactInt64 ? (double)((squares * area) - (sum * sum)) : (double)(((Int128)squares * area) - ((Int128)sum * sum));
            var variance = numerator / ((double)area * area);
            threshold = mean * (1 + (window.K * ((Math.Sqrt(variance) / window.Range) - 1)));
        }
        else
        {
            threshold = (mean * window.MeanScale) - window.Offset;
        }

        return luma > threshold ? (ushort)0xFFFF : (ushort)0;
    }

    /// <summary>
    /// Compares the lumas of the interior of a row to the threshold of Sauvola of their windows, 4 at a time, from the pixel
    /// <paramref name="x"/> to at most <paramref name="end"/>, with the result of <see cref="Compare"/>: the computation of
    /// <see cref="CompareSauvola(ushort, long, long, in AdaptiveWindow)"/> in vectors. Returns the next pixel;
    /// <paramref name="windowSum"/> and <paramref name="windowSquares"/> are then the sums of its window.
    /// </summary>
    /// <remarks>
    /// The integers are below 2^52 (<see cref="AdaptiveWindow.Reciprocals"/>): they are converted exactly by adding their bits
    /// to those of 2^52.
    /// </remarks>
    private static int CompareSauvolaRow(ReadOnlySpan<ushort> lumaRow, ReadOnlySpan<long> sums, ReadOnlySpan<long> squareSums, Span<ushort> mask, in AdaptiveWindow window, int x, int end, ref long windowSum, ref long windowSquares)
    {
        var radius = window.Radius;
        var constants = new SauvolaConstants
        {
            Area = Vector128.Create((double)window.Area),
            InverseArea = Vector128.Create(window.InverseArea),
            InverseAreaSquared = Vector128.Create(window.InverseAreaSquared),
            K = Vector128.Create(window.K),
            InverseRange = Vector128.Create(window.InverseRange),
        };
        var exponent = Vector128.Create(0x4330000000000000UL);
        var offset = Vector128.Create(4503599627370496.0);

        // Locals: the sums would otherwise go through memory at each step
        var sum = windowSum;
        var squares = windowSquares;
        for (; x + 4 <= end; x += 4)
        {
            var sum0 = sum;
            var squares0 = squares;
            sum += sums[x + radius + 1] - sums[x - radius];
            squares += squareSums[x + radius + 1] - squareSums[x - radius];
            var sum1 = sum;
            var squares1 = squares;
            sum += sums[x + radius + 2] - sums[x - radius + 1];
            squares += squareSums[x + radius + 2] - squareSums[x - radius + 1];
            var sum2 = sum;
            var squares2 = squares;
            sum += sums[x + radius + 3] - sums[x - radius + 2];
            squares += squareSums[x + radius + 3] - squareSums[x - radius + 2];
            var sum3 = sum;
            var squares3 = squares;
            sum += sums[x + radius + 4] - sums[x - radius + 3];
            squares += squareSums[x + radius + 4] - squareSums[x - radius + 3];

            var lumas = Vector128.WidenLower(Vector128.CreateScalar(BinaryPrimitives.ReadUInt64LittleEndian(unsafe(MemoryMarshal.AsBytes(lumaRow.Slice(x, 4))))).AsUInt16());
            var (lumaLow, lumaHigh) = Vector128.Widen(lumas);
            var sumLow = Vector128.Create(sum0, sum1);
            var sumHigh = Vector128.Create(sum2, sum3);
            var squaresLow = Vector128.Create(squares0, squares1);
            var squaresHigh = Vector128.Create(squares2, squares3);
            var (greaterLow, decidedLow) = CompareSauvolaVector(
                (exponent | lumaLow).AsDouble() - offset,
                (exponent | sumLow.AsUInt64()).AsDouble() - offset,
                (exponent | squaresLow.AsUInt64()).AsDouble() - offset,
                constants);
            var (greaterHigh, decidedHigh) = CompareSauvolaVector(
                (exponent | lumaHigh).AsDouble() - offset,
                (exponent | sumHigh.AsUInt64()).AsDouble() - offset,
                (exponent | squaresHigh.AsUInt64()).AsDouble() - offset,
                constants);
            var greater = Vector128.Narrow(greaterLow.AsInt64(), greaterHigh.AsInt64());
            BinaryPrimitives.WriteUInt64LittleEndian(unsafe(MemoryMarshal.AsBytes(mask.Slice(x, 4))), Vector128.Narrow(greater, greater).AsUInt64().ToScalar());

            var decided = Vector128.Narrow(decidedLow.AsInt64(), decidedHigh.AsInt64());
            if (decided != Vector128<int>.AllBitsSet)
            {
                for (var i = 0; i < 4; i++)
                {
                    if (decided.GetElement(i) == 0)
                    {
                        var (lumaSum, lumaSquares) = i < 2 ? (sumLow.GetElement(i), squaresLow.GetElement(i)) : (sumHigh.GetElement(i - 2), squaresHigh.GetElement(i - 2));
                        mask[x + i] = Compare(lumaRow[x + i], lumaSum, lumaSquares, window);
                    }
                }
            }
        }

        windowSum = sum;
        windowSquares = squares;
        return x;
    }

    /// <summary>
    /// Compares two lumas with the threshold of Sauvola computed with reciprocals, as
    /// <see cref="CompareSauvola(ushort, long, long, in AdaptiveWindow)"/> does: whether each luma is greater, and whether it
    /// is beyond the margin around the threshold, where the comparison is the one of <see cref="Compare"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector128<double> Greater, Vector128<double> Decided) CompareSauvolaVector(Vector128<double> luma, Vector128<double> sum, Vector128<double> squares, in SauvolaConstants constants)
    {
        var one = Vector128<double>.One;
        var mean = sum * constants.InverseArea;
        var deviation = Vector128.Sqrt(((squares * constants.Area) - (sum * sum)) * constants.InverseAreaSquared) * constants.InverseRange;
        var threshold = mean * (one + (constants.K * (deviation - one)));
        var margin = ((mean * (one + (constants.K * (deviation + one)))) + one) * Vector128.Create(1e-12);
        var difference = luma - threshold;
        var greater = Vector128.GreaterThan(difference, margin);
        return (greater, greater | Vector128.LessThan(difference, -margin));
    }

    /// <summary>The constants of <see cref="CompareSauvolaVector(Vector128{double}, Vector128{double}, Vector128{double}, in SauvolaConstants)"/>.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct SauvolaConstants
    {
        public Vector128<double> Area { get; init; }

        public Vector128<double> InverseArea { get; init; }

        public Vector128<double> InverseAreaSquared { get; init; }

        public Vector128<double> K { get; init; }

        public Vector128<double> InverseRange { get; init; }
    }

    /// <summary>
    /// Compares a luma with the threshold of Sauvola of its window, with the result of <see cref="Compare"/>, but without its
    /// divisions, which bound its speed: the threshold computed with their reciprocals decides the comparison of the lumas
    /// that are not within a margin of it, and <see cref="Compare"/> decides the others.
    /// </summary>
    /// <remarks>
    /// Both computations are within about 20 units of roundoff of the exact threshold, relative to
    /// <c>m * (1 + k * (s / R + 1)) + 1</c>: each operation adds at most one unit of its result, and the operands of the
    /// formula (the mean, the deviation, the factor) are bounded by its terms. The margin is 10^-12 of it, 10^4 times more
    /// than both errors together, so a luma beyond the margin is on the same side of both thresholds. Not a number and the
    /// infinities (a tiny <c>R</c>) are not beyond any margin. The numerator of the variance is the exact integer: its terms
    /// are below 2^52 (<see cref="AdaptiveWindow.Reciprocals"/>).
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort CompareSauvola(ushort luma, long sum, long squares, in AdaptiveWindow window)
    {
        double windowSum = sum;
        double windowSquares = squares;
        var mean = windowSum * window.InverseArea;
        var deviation = Math.Sqrt(((windowSquares * window.Area) - (windowSum * windowSum)) * window.InverseAreaSquared) * window.InverseRange;
        var threshold = mean * (1 + (window.K * (deviation - 1)));
        var margin = ((mean * (1 + (window.K * (deviation + 1)))) + 1) * 1e-12;
        var difference = luma - threshold;
        if (difference > margin)
            return 0xFFFF;

        if (difference < -margin)
            return 0;

        return Compare(luma, sum, squares, window);
    }

    /// <summary>Moves the window of the pixel <paramref name="x"/> one column to the right, mapping the columns outside the frame.</summary>
    private static void MoveWindow(int x, int width, ReadOnlySpan<long> columnSums, ReadOnlySpan<long> columnSquares, in AdaptiveWindow window, ref long sum, ref long squares)
    {
        var leaving = x - window.Radius;
        leaving = (uint)leaving < (uint)width ? leaving : ConvolutionPlan.MapIndex(leaving, width, window.EdgeMode);
        if (leaving >= 0)
        {
            sum -= columnSums[leaving];
            squares -= columnSquares[leaving];
        }

        var entering = x + window.Radius + 1;
        entering = (uint)entering < (uint)width ? entering : ConvolutionPlan.MapIndex(entering, width, window.EdgeMode);
        if (entering >= 0)
        {
            sum += columnSums[entering];
            squares += columnSquares[entering];
        }
    }

    /// <summary>The parameters of the windows of the adaptive methods.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct AdaptiveWindow
    {
        public int Radius { get; init; }

        public ConvolutionEdgeMode EdgeMode { get; init; }

        public long Area { get; init; }

        public bool Sauvola { get; init; }

        /// <summary>Gets what the mean is multiplied by, before <see cref="Offset"/> is subtracted (Mean and Bradley).</summary>
        public double MeanScale { get; init; }

        public double Offset { get; init; }

        public double K { get; init; }

        public double Range { get; init; }

        /// <summary>Gets a value indicating whether the numerator of the variance always fits in 64 bits.</summary>
        public bool ExactInt64 { get; init; }

        /// <summary>
        /// Gets a value indicating whether the threshold of Sauvola is computed with reciprocals (<see cref="CompareSauvola(ushort, long, long, in AdaptiveWindow)"/>):
        /// the sums, the sums of squares and the terms of the numerator of the variance are below <see cref="ExactDoubleLimit"/>,
        /// so their <see cref="double"/> values and products are exact.
        /// </summary>
        public bool Reciprocals { get; init; }

        public double InverseArea { get; init; }

        public double InverseAreaSquared { get; init; }

        public double InverseRange { get; init; }
    }
}
