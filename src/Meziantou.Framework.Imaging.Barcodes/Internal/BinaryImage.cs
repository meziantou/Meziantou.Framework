using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// The pixels of an image classified as dark or light, for the locators of the symbols. The pixels are in a buffer of the
/// shared pool, returned when the image is disposed: the readers classify the pixels of each image a few times.
/// </summary>
internal sealed class BinaryImage : IDisposable
{
    // 1 for a dark pixel, 0 for a light one: the runs and the inverse are found a vector of pixels at a time. The buffer can
    // be longer than the pixels.
    private byte[] _dark;

    private readonly Dictionary<(int Height, int Width), bool[,]> _moduleBuffers = [];

    private BinaryImage(int width, int height, byte[] dark)
    {
        Width = width;
        Height = height;
        _dark = dark;
    }

    // A buffer for the pixels of an image: each method that creates an image writes all its pixels
    private static byte[] RentPixels(int width, int height) => ArrayPool<byte>.Shared.Rent(width * height);

    public void Dispose()
    {
        var dark = _dark;
        _dark = [];
        ArrayPool<byte>.Shared.Return(dark);
        if (_columnBits is { } columnBits)
        {
            _columnBits = null;
            ArrayPool<byte>.Shared.Return(columnBits);
        }
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Gets how many times larger the image is than the one to read: its grain is as many times larger.</summary>
    public int Enlargement { get; init; } = 1;

    /// <summary>Gets the pixels, row by row: 0 for a light one.</summary>
    public ReadOnlySpan<byte> Pixels => _dark.AsSpan(0, Width * Height);

    /// <summary>Gets the pixels of a row: 0 for a light one.</summary>
    public ReadOnlySpan<byte> GetRow(int y) => Pixels.Slice(y * Width, Width);

    /// <summary>Gets whether another image of the same size has the same dark pixels.</summary>
    public bool HasSamePixels(BinaryImage other) => Width == other.Width && Height == other.Height && Pixels.SequenceEqual(other.Pixels);

    /// <summary>
    /// Gets a matrix for the modules of a symbol. It is reused by the next symbols of the same size: its modules must all be
    /// written, and not kept.
    /// </summary>
    public bool[,] GetModuleBuffer(int height, int width)
    {
        ref var modules = ref CollectionsMarshal.GetValueRefOrAddDefault(_moduleBuffers, (height, width), out _);
        return modules ??= new bool[height, width];
    }

    /// <summary>Gets whether a pixel is dark: the pixels outside the image are light.</summary>
    public bool IsDark(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height && _dark[(y * Width) + x] is not 0;

    /// <summary>Gets whether the pixel under a point is dark.</summary>
    public bool IsDark(double x, double y) => IsDark((int)Math.Floor(x), (int)Math.Floor(y));

    /// <summary>Gets whether the pixel under a point is dark.</summary>
    public bool IsDark(PointD point) => IsDark(point.X, point.Y);

    /// <summary>Gets the image with the dark and light pixels swapped, for symbols printed light on a dark background.</summary>
    public BinaryImage Invert()
    {
        var length = Width * Height;
        var dark = RentPixels(Width, Height);
        var i = 0;
        for (; i <= length - Vector256<byte>.Count; i += Vector256<byte>.Count)
        {
            (Vector256.Create(_dark.AsSpan(i, Vector256<byte>.Count)) ^ Vector256<byte>.One).CopyTo(dark.AsSpan(i));
        }

        for (; i < length; i++)
        {
            dark[i] = (byte)(_dark[i] ^ 1);
        }

        return new BinaryImage(Width, Height, dark) { Enlargement = Enlargement };
    }

    /// <summary>
    /// Classifies the pixels with the threshold of Otsu: the pixels at most at the threshold of the luminance histogram are
    /// dark, as <see cref="ImageProcessingExtensions.Threshold(Image, ThresholdOptions?, CancellationToken)"/> classifies them.
    /// </summary>
    public static BinaryImage CreateOtsu(Luminance luminance, CancellationToken cancellationToken)
    {
        var level = luminance.GetOtsuThreshold(cancellationToken);
        var pixels = luminance.Pixels;
        var dark = RentPixels(luminance.Width, luminance.Height);
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var levels = Vector256.Create(level);
            for (; i <= pixels.Length - Vector256<byte>.Count; i += Vector256<byte>.Count)
            {
                (Vector256.LessThanOrEqual(Vector256.Create(pixels.Slice(i, Vector256<byte>.Count)), levels) & Vector256<byte>.One).CopyTo(dark.AsSpan(i));
            }
        }

        for (; i < pixels.Length; i++)
        {
            dark[i] = pixels[i] <= level ? (byte)1 : (byte)0;
        }

        return new BinaryImage(luminance.Width, luminance.Height, dark) { Enlargement = luminance.Enlargement };
    }

    /// <summary>Classifies the pixels with a threshold method of the imaging library.</summary>
    public static BinaryImage Create(Luminance luminance, ThresholdOptions options, CancellationToken cancellationToken)
    {
        using var thresholded = luminance.Image.CloneAs<Gray8>();
        thresholded.Threshold(options, cancellationToken);

        // The levels below the middle are dark: 1, and the others 0
        var length = luminance.Pixels.Length;
        var dark = RentPixels(luminance.Width, luminance.Height);
        thresholded.Frames[0].CopyPixelBytesTo(dark.AsSpan(0, length));
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var ones = Vector128.Create((byte)1);
            for (; i <= length - Vector128<byte>.Count; i += Vector128<byte>.Count)
            {
                (Vector128.ShiftRightLogical(Vector128.Create(dark.AsSpan(i, Vector128<byte>.Count)), 7) ^ ones).CopyTo(dark.AsSpan(i));
            }
        }

        for (; i < length; i++)
        {
            dark[i] = dark[i] < 128 ? (byte)1 : (byte)0;
        }

        return new BinaryImage(luminance.Width, luminance.Height, dark) { Enlargement = luminance.Enlargement };
    }

    /// <summary>
    /// Classifies the pixels with a threshold per block of 8x8 pixels: the mean of the 5x5 blocks around it, where the
    /// blocks have contrast. A block of even luminance takes the threshold of its neighbors, or half its minimum (it is
    /// light) when they have none, so a blank area does not turn into noise. It follows the shadows and the gradients of
    /// photographs, at the scale of a few modules.
    /// </summary>
    public static BinaryImage CreateLocalBlocks(Luminance luminance, CancellationToken cancellationToken)
    {
        var width = luminance.Width;
        var height = luminance.Height;
        var pixels = luminance.Pixels;
        var blocksX = (width + BlockSize - 1) / BlockSize;
        var blocksY = (height + BlockSize - 1) / BlockSize;

        // The black point of each block: the mean where the block has contrast
        var blackPoints = new byte[blocksX * blocksY];
        var statistics = new BlockStatistics[blocksX];
        for (var by = 0; by < blocksY; by++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The last blocks overlap the previous ones to stay in the image
            var y0 = Math.Max(0, Math.Min(by * BlockSize, height - BlockSize));
            var rows = Math.Min(height, y0 + BlockSize) - y0;
            GetBlockStatistics(pixels.Slice(y0 * width, rows * width), width, statistics);
            var count = Math.Min(width, BlockSize) * rows;
            SetBlackPoints(statistics, count, by > 0 ? blackPoints.AsSpan((by - 1) * blocksX, blocksX) : default, blackPoints.AsSpan(by * blocksX, blocksX));
        }

        // Each pixel is dark when it is at most the mean of the black points of the 5x5 blocks around its block
        var dark = RentPixels(width, height);
        var thresholds = new byte[blocksX * BlockSize];
        var columnSums = new ushort[blocksX];
        var previousTop = -1;
        for (var by = 0; by < blocksY; by++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The rows of blocks near the top and the bottom take the thresholds of the 5 rows inside the image
            var top = Math.Clamp(by, 2, Math.Max(2, blocksY - 3));
            if (top != previousTop)
            {
                GetThresholds(blackPoints, blocksX, blocksY, top, columnSums, thresholds);
                previousTop = top;
            }

            for (var y = by * BlockSize; y < Math.Min(height, (by + 1) * BlockSize); y++)
            {
                Classify(pixels.Slice(y * width, width), thresholds.AsSpan(0, width), dark.AsSpan(y * width, width));
            }
        }

        return new BinaryImage(width, height, dark) { Enlargement = luminance.Enlargement };
    }

    private const int BlockSize = 8;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct BlockStatistics(int Sum, byte Minimum, byte Maximum);

    // The sum, the minimum and the maximum of the blocks of a row of blocks. The last block overlaps the previous one to stay
    // in the image.
    private static void GetBlockStatistics(ReadOnlySpan<byte> pixels, int width, Span<BlockStatistics> statistics)
    {
        if (Vector128.IsHardwareAccelerated && width >= 2 * BlockSize)
        {
            var bx = 0;
            if (Vector256.IsHardwareAccelerated)
            {
                for (; (bx + 4) * BlockSize <= width; bx += 4)
                {
                    GetFourBlockStatistics(pixels, width, bx * BlockSize, statistics.Slice(bx, 4));
                }
            }

            for (; (bx + 2) * BlockSize <= width; bx += 2)
            {
                (statistics[bx], statistics[bx + 1]) = GetBlockPairStatistics(pixels, width, bx * BlockSize);
            }

            // The remaining blocks, with the 8 pixels before them
            for (; bx < statistics.Length; bx++)
            {
                (_, statistics[bx]) = GetBlockPairStatistics(pixels, width, Math.Min(bx * BlockSize, width - BlockSize) - BlockSize);
            }

            return;
        }

        for (var bx = 0; bx < statistics.Length; bx++)
        {
            var x0 = Math.Max(0, Math.Min(bx * BlockSize, width - BlockSize));
            var sum = 0;
            var minimum = byte.MaxValue;
            var maximum = byte.MinValue;
            for (var row = 0; row < pixels.Length; row += width)
            {
                foreach (var value in pixels.Slice(row + x0, Math.Min(width, BlockSize)))
                {
                    sum += value;
                    minimum = Math.Min(minimum, value);
                    maximum = Math.Max(maximum, value);
                }
            }

            statistics[bx] = new(sum, minimum, maximum);
        }
    }

    // Two blocks side by side are 16 pixels: a vector of a row of each, a block in each half
    private static (BlockStatistics First, BlockStatistics Second) GetBlockPairStatistics(ReadOnlySpan<byte> pixels, int width, int x)
    {
        var minimums = Vector128<byte>.AllBitsSet;
        var maximums = Vector128<byte>.Zero;
        var sums = Vector128<ushort>.Zero;

        // The pixels are whole rows, read from a reference: the vectors are inside when the first one is in its row
        ref var first = ref unsafe(MemoryMarshal.GetReference(pixels[x..]));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(x, width - (2 * BlockSize));
        for (var offset = 0; offset < pixels.Length; offset += width)
        {
            var values = unsafe(Vector128.LoadUnsafe(ref first, (nuint)offset));
            minimums = Vector128.Min(minimums, values);
            maximums = Vector128.Max(maximums, values);
            sums = AddBytes(sums, values);
        }

        // The minimum and the maximum of the 8 values of each half, in its first byte
        minimums = Vector128.Min(minimums, (minimums.AsUInt64() >>> 32).AsByte());
        maximums = Vector128.Max(maximums, (maximums.AsUInt64() >>> 32).AsByte());
        minimums = Vector128.Min(minimums, (minimums.AsUInt64() >>> 16).AsByte());
        maximums = Vector128.Max(maximums, (maximums.AsUInt64() >>> 16).AsByte());
        minimums = Vector128.Min(minimums, (minimums.AsUInt64() >>> 8).AsByte());
        maximums = Vector128.Max(maximums, (maximums.AsUInt64() >>> 8).AsByte());
        return (
            new(AddLanes(sums.AsUInt64().GetElement(0)), minimums.GetElement(0), maximums.GetElement(0)),
            new(AddLanes(sums.AsUInt64().GetElement(1)), minimums.GetElement(BlockSize), maximums.GetElement(BlockSize)));
    }

    // The same, for 4 blocks side by side
    private static void GetFourBlockStatistics(ReadOnlySpan<byte> pixels, int width, int x, Span<BlockStatistics> statistics)
    {
        var minimums = Vector256<byte>.AllBitsSet;
        var maximums = Vector256<byte>.Zero;
        var sums = Vector256<ushort>.Zero;

        // The pixels are whole rows, read from a reference: the vectors are inside when the first one is in its row
        ref var first = ref unsafe(MemoryMarshal.GetReference(pixels[x..]));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(x, width - (4 * BlockSize));
        for (var offset = 0; offset < pixels.Length; offset += width)
        {
            var values = unsafe(Vector256.LoadUnsafe(ref first, (nuint)offset));
            minimums = Vector256.Min(minimums, values);
            maximums = Vector256.Max(maximums, values);
            sums = AddBytes(sums, values);
        }

        minimums = Vector256.Min(minimums, (minimums.AsUInt64() >>> 32).AsByte());
        maximums = Vector256.Max(maximums, (maximums.AsUInt64() >>> 32).AsByte());
        minimums = Vector256.Min(minimums, (minimums.AsUInt64() >>> 16).AsByte());
        maximums = Vector256.Max(maximums, (maximums.AsUInt64() >>> 16).AsByte());
        minimums = Vector256.Min(minimums, (minimums.AsUInt64() >>> 8).AsByte());
        maximums = Vector256.Max(maximums, (maximums.AsUInt64() >>> 8).AsByte());
        for (var i = 0; i < 4; i++)
        {
            statistics[i] = new(AddLanes(sums.AsUInt64().GetElement(i)), (byte)minimums.AsUInt64().GetElement(i), (byte)maximums.AsUInt64().GetElement(i));
        }
    }

    // Adds the 8 bytes of each half to some of its 4 numbers of 16 bits
    private static Vector128<ushort> AddBytes(Vector128<ushort> sums, Vector128<byte> values)
    {
        if (Sse2.IsSupported)
            return sums + Sse2.SumAbsoluteDifferences(values, Vector128<byte>.Zero);

        if (AdvSimd.IsSupported)
            return AdvSimd.AddPairwiseWideningAndAdd(sums, values);

        return sums + (values.AsUInt16() & Vector128.Create((ushort)0x00FF)) + (values.AsUInt16() >>> 8);
    }

    private static Vector256<ushort> AddBytes(Vector256<ushort> sums, Vector256<byte> values)
    {
        if (Avx2.IsSupported)
            return sums + Avx2.SumAbsoluteDifferences(values, Vector256<byte>.Zero);

        return sums + (values.AsUInt16() & Vector256.Create((ushort)0x00FF)) + (values.AsUInt16() >>> 8);
    }

    // The sum of the 4 numbers of 16 bits, at most 64 pixels of 255: the highest 16 bits of the product
    private static int AddLanes(ulong sums) => (int)((sums * 0x0001_0001_0001_0001) >> 48);

    // The black point of the blocks of a row: their mean, or for an even block, which is assumed light, half its minimum. When
    // its neighbors have a black point above its minimum, it is part of a dark area (a large module) and takes their threshold.
    private static void SetBlackPoints(ReadOnlySpan<BlockStatistics> statistics, int count, ReadOnlySpan<byte> above, Span<byte> blackPoints)
    {
        const int MinimumContrast = 24;

        // The first row and the first column have no neighbors: the value of -4 is never above a minimum. The blocks alternate
        // in the middle of a symbol: their conditions are masks, as the processor would not predict the branches.
        var previous = -4 * byte.MaxValue;
        for (var bx = 0; bx < blackPoints.Length; bx++)
        {
            var (sum, minimum, maximum) = statistics[bx];
            var mean = count is BlockSize * BlockSize ? sum / (BlockSize * BlockSize) : sum / count;
            var neighbors = bx < above.Length && bx > 0 ? above[bx] + above[bx - 1] : -4 * byte.MaxValue;
            neighbors = (neighbors + (2 * previous)) >> 2;
            var half = minimum >> 1;
            var even = half + ((neighbors - half) & ((minimum - neighbors) >> 31));
            previous = even + ((mean - even) & ((MinimumContrast - (maximum - minimum)) >> 31));
            blackPoints[bx] = (byte)previous;
        }
    }

    // The threshold of each pixel of a row of blocks: the mean of the black points of the 5x5 blocks around its block. The
    // blocks near the edges take the 5x5 blocks inside.
    private static void GetThresholds(ReadOnlySpan<byte> blackPoints, int blocksX, int blocksY, int top, Span<ushort> columnSums, Span<byte> thresholds)
    {
        var firstRow = Math.Max(0, top - 2);
        var rowCount = Math.Min(blocksY, top + 3) - firstRow;
        columnSums.Clear();
        for (var row = firstRow; row < firstRow + rowCount; row++)
        {
            var points = blackPoints.Slice(row * blocksX, blocksX);
            var x = 0;
            for (; x <= points.Length - Vector128<ushort>.Count; x += Vector128<ushort>.Count)
            {
                (Vector128.Create(columnSums.Slice(x)) + Vector128.WidenLower(Vector128.CreateScalar(BinaryPrimitives.ReadUInt64LittleEndian(points.Slice(x))).AsByte())).CopyTo(columnSums.Slice(x));
            }

            for (; x < points.Length; x++)
            {
                columnSums[x] += points[x];
            }
        }

        var columnCount = Math.Min(blocksX, 5);
        var sum = 0;
        for (var bx = 0; bx < columnCount; bx++)
        {
            sum += columnSums[bx];
        }

        var count = rowCount * columnCount;
        for (var bx = 0; bx < columnSums.Length; bx++)
        {
            if (bx >= 3 && bx + 2 < columnSums.Length)
            {
                sum += columnSums[bx + 2] - (int)columnSums[bx - 3];
            }

            BinaryPrimitives.WriteUInt64LittleEndian(thresholds.Slice(bx * BlockSize), (ulong)(count is 25 ? sum / 25 : sum / count) * 0x0101_0101_0101_0101);
        }
    }

    // Writes 1 for the pixels at most at their threshold, and 0 for the others
    private static void Classify(ReadOnlySpan<byte> pixels, ReadOnlySpan<byte> thresholds, Span<byte> dark)
    {
        thresholds = thresholds[..pixels.Length];
        dark = dark[..pixels.Length];
        if (Vector256.IsHardwareAccelerated && pixels.Length >= Vector256<byte>.Count)
        {
            var pixelVectors = unsafe(MemoryMarshal.Cast<byte, Vector256<byte>>(pixels));
            var thresholdVectors = unsafe(MemoryMarshal.Cast<byte, Vector256<byte>>(thresholds))[..pixelVectors.Length];
            var darkVectors = unsafe(MemoryMarshal.Cast<byte, Vector256<byte>>(dark))[..pixelVectors.Length];
            for (var i = 0; i < pixelVectors.Length; i++)
            {
                darkVectors[i] = Vector256.LessThanOrEqual(pixelVectors[i], thresholdVectors[i]) & Vector256<byte>.One;
            }

            // The last pixels, with some of the previous ones
            var last = pixels.Length - Vector256<byte>.Count;
            (Vector256.LessThanOrEqual(Vector256.Create(pixels[last..]), Vector256.Create(thresholds[last..])) & Vector256<byte>.One).CopyTo(dark[last..]);
        }
        else if (Vector128.IsHardwareAccelerated && pixels.Length >= Vector128<byte>.Count)
        {
            var pixelVectors = unsafe(MemoryMarshal.Cast<byte, Vector128<byte>>(pixels));
            var thresholdVectors = unsafe(MemoryMarshal.Cast<byte, Vector128<byte>>(thresholds))[..pixelVectors.Length];
            var darkVectors = unsafe(MemoryMarshal.Cast<byte, Vector128<byte>>(dark))[..pixelVectors.Length];
            for (var i = 0; i < pixelVectors.Length; i++)
            {
                darkVectors[i] = Vector128.LessThanOrEqual(pixelVectors[i], thresholdVectors[i]) & Vector128<byte>.One;
            }

            var last = pixels.Length - Vector128<byte>.Count;
            (Vector128.LessThanOrEqual(Vector128.Create(pixels[last..]), Vector128.Create(thresholds[last..])) & Vector128<byte>.One).CopyTo(dark[last..]);
        }
        else
        {
            for (var x = 0; x < pixels.Length; x++)
            {
                dark[x] = pixels[x] <= thresholds[x] ? (byte)1 : (byte)0;
            }
        }
    }

    /// <summary>Gets the size of the buffers of <see cref="GetRowRuns"/> and <see cref="GetColumnRuns"/>: a run per pixel, plus the first light run.</summary>
    public int RunBufferLength => Math.Max(Width, Height) + 1;

    /// <summary>
    /// Gets the runs of a row: alternating light and dark widths, starting with a light run (possibly 0 wide). The runs are
    /// written to <paramref name="buffer"/>, of <see cref="RunBufferLength"/> at least: the callers read the rows one by one.
    /// </summary>
    public ReadOnlySpan<int> GetRowRuns(int y, Span<int> buffer)
    {
        if ((uint)y >= (uint)Height)
        {
            buffer[0] = Width;
            return buffer[..1];
        }

        buffer[0] = 0;
        return RunBuilder.FromChanges(buffer, GetRowChanges(y, buffer), Width);
    }

    /// <summary>
    /// Gets the columns of a row where the color changes, from a light color before the first pixel: the starts of the runs of
    /// <see cref="GetRowRuns"/> after the first one. The buffer has a column more than the pixels of the row.
    /// </summary>
    /// <returns>The number of columns.</returns>
    public int GetRowChanges<T>(int y, Span<T> buffer)
        where T : struct, INumberBase<T>
    {
        // A vector of pixels is compared with the pixels before them, so the long runs of a printed symbol are skipped
        var row = GetRow(y);
        buffer[0] = T.Zero;
        var changes = row[0] is not 0 ? 1 : 0;
        var i = 1;
        var offsets = BitOffsets;
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= row.Length - Vector256<byte>.Count; i += Vector256<byte>.Count)
            {
                var equal = Vector256.Equals(Vector256.Create(row.Slice(i, Vector256<byte>.Count)), Vector256.Create(row.Slice(i - 1, Vector256<byte>.Count)));
                var bits = ~equal.ExtractMostSignificantBits();
                if (bits is 0)
                    continue;

                if (TryWriteFewChanges(bits, i, buffer, ref changes))
                    continue;

                changes = WriteChanges(offsets, (byte)bits, i, buffer, changes);
                changes = WriteChanges(offsets, (byte)(bits >> 8), i + 8, buffer, changes);
                changes = WriteChanges(offsets, (byte)(bits >> 16), i + 16, buffer, changes);
                changes = WriteChanges(offsets, (byte)(bits >> 24), i + 24, buffer, changes);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= row.Length - Vector128<byte>.Count; i += Vector128<byte>.Count)
            {
                var different = ~Vector128.Equals(Vector128.Create(row.Slice(i, Vector128<byte>.Count)), Vector128.Create(row.Slice(i - 1, Vector128<byte>.Count)));
                if (different == Vector128<byte>.Zero)
                    continue;

                var bits = different.ExtractMostSignificantBits();
                if (TryWriteFewChanges(bits, i, buffer, ref changes))
                    continue;

                changes = WriteChanges(offsets, (byte)bits, i, buffer, changes);
                changes = WriteChanges(offsets, (byte)(bits >> 8), i + 8, buffer, changes);
            }
        }

        for (; i < row.Length; i++)
        {
            buffer[changes] = T.CreateTruncating(i);
            changes += row[i] != row[i - 1] ? 1 : 0;
        }

        return changes;
    }

    // One or two changes: most of the vectors of a printed symbol that have some. The second column is always written, and the
    // next one replaces it when it is not a change.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryWriteFewChanges<T>(uint bits, int column, Span<T> buffer, ref int changes)
        where T : struct, INumberBase<T>
    {
        var next = bits & (bits - 1);
        if ((next & (next - 1)) is not 0)
            return false;

        buffer[changes] = T.CreateTruncating(column + BitOperations.TrailingZeroCount(bits));
        buffer[changes + 1] = T.CreateTruncating(column + BitOperations.TrailingZeroCount(next));
        changes += next is 0 ? 1 : 2;
        return true;
    }

    // The noise of a photograph changes the color every few pixels: the changes of 8 pixels are written at once, without a
    // branch for each of them. 8 columns are always written, and the next ones replace those that are not changes: there are at
    // most as many changes as pixels before, so the columns are inside the buffer.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WriteChanges<T>(ulong[] offsets, byte bits, int column, Span<T> buffer, int changes)
        where T : struct, INumberBase<T>
    {
        var columns = Vector128.WidenLower(Vector128.CreateScalar(offsets[bits]).AsByte());
        if (typeof(T) == typeof(ushort))
        {
            (columns + Vector128.Create((ushort)column)).As<ushort, T>().CopyTo(buffer[changes..]);
        }
        else
        {
            // The int columns of a wide image, or of the runs of a row
            var (lower, upper) = Vector128.Widen(columns);
            (lower.AsInt32() + Vector128.Create(column)).As<int, T>().CopyTo(buffer[changes..]);
            (upper.AsInt32() + Vector128.Create(column)).As<int, T>().CopyTo(buffer[(changes + Vector128<int>.Count)..]);
        }

        return changes + BitOperations.PopCount(bits);
    }

    // The offsets of the bits set in each value of 8 bits, one per byte, from the lowest one
    private static readonly ulong[] BitOffsets = CreateBitOffsets();

    private static ulong[] CreateBitOffsets()
    {
        var result = new ulong[256];
        for (var value = 0; value < result.Length; value++)
        {
            var count = 0;
            for (var bit = 0; bit < 8; bit++)
            {
                if ((value & (1 << bit)) is not 0)
                {
                    result[value] |= (ulong)bit << (8 * count);
                    count++;
                }
            }
        }

        return result;
    }

    /// <summary>The largest length of the runs read from <see cref="GetColumnBitsDown"/>, which gives the pixel after them too.</summary>
    public const int MaximumColumnRuns = 56;

    // The pixels of 8 rows in each byte, the first row in the lowest bit, for the groups of 8 rows from _firstColumnGroup to
    // _endColumnGroup. They are set when they are read, around the rows that have small patterns to confirm: the other rows are
    // the most common. The groups around the image, which a column can reach, are light.
    private const int ColumnGroupSize = 8;
    private const int ColumnGroupCount = 8;
    private byte[]? _columnBits;
    private int _firstColumnGroup;
    private int _endColumnGroup;

    /// <summary>
    /// Gets the pixels of a column of the image from a row, the one of the row in the lowest bit: 1 for a dark pixel. It
    /// gives 57 pixels at least, those outside the image being light.
    /// </summary>
    public ulong GetColumnBitsDown(int x, int y)
    {
        var group = y / ColumnGroupSize;
        var pixels = GetColumnGroups(group).Slice(x);
        var bits = 0UL;
        for (var i = ColumnGroupCount - 1; i >= 0; i--)
        {
            bits = (bits << 8) | pixels[i * Width];
        }

        return bits >> (y % ColumnGroupSize);
    }

    /// <summary>Gets the pixels of a column up to a row, the one of the row in the highest bit (see <see cref="GetColumnBitsDown"/>).</summary>
    public ulong GetColumnBitsUp(int x, int y)
    {
        var group = y / ColumnGroupSize;
        var pixels = GetColumnGroups(group - (ColumnGroupCount - 1)).Slice(x);
        var bits = 0UL;
        for (var i = ColumnGroupCount - 1; i >= 0; i--)
        {
            bits = (bits << 8) | pixels[i * Width];
        }

        return bits << (ColumnGroupSize - 1 - (y % ColumnGroupSize));
    }

    // The rows of ColumnGroupCount groups. The first group can be before the image.
    private ReadOnlySpan<byte> GetColumnGroups(int first)
    {
        if (_columnBits is null || first < _firstColumnGroup || first + ColumnGroupCount > _endColumnGroup)
        {
            SetColumnGroups(first);
        }

        return _columnBits.AsSpan((first + ColumnGroupCount) * Width, ColumnGroupCount * Width);
    }

    private void SetColumnGroups(int first)
    {
        var groupCount = (Height + ColumnGroupSize - 1) / ColumnGroupSize;
        _columnBits ??= ArrayPool<byte>.Shared.Rent((groupCount + (2 * ColumnGroupCount)) * Width);

        // The locators read the image from the top to the bottom: the groups follow those that are set, or replace them
        if (first < _firstColumnGroup || first > _endColumnGroup || _firstColumnGroup == _endColumnGroup)
        {
            _firstColumnGroup = first;
            _endColumnGroup = first;
        }

        for (; _endColumnGroup < first + ColumnGroupCount; _endColumnGroup++)
        {
            var bits = _columnBits.AsSpan((_endColumnGroup + ColumnGroupCount) * Width, Width);
            bits.Clear();
            for (var bit = 0; bit < ColumnGroupSize; bit++)
            {
                var y = (_endColumnGroup * ColumnGroupSize) + bit;
                if ((uint)y < (uint)Height)
                {
                    AddColumnBits(GetRow(y), bit, bits);
                }
            }
        }
    }

    private static void AddColumnBits(ReadOnlySpan<byte> row, int bit, Span<byte> bits)
    {
        var x = 0;
        for (; x <= bits.Length - Vector128<byte>.Count; x += Vector128<byte>.Count)
        {
            (Vector128.Create(bits.Slice(x)) | (Vector128.Create(row.Slice(x)) << bit)).CopyTo(bits.Slice(x));
        }

        for (; x < bits.Length; x++)
        {
            bits[x] |= (byte)(row[x] << bit);
        }
    }

    /// <summary>Gets the runs of a column, from the top, in <paramref name="buffer"/> (see <see cref="GetRowRuns"/>).</summary>
    public ReadOnlySpan<int> GetColumnRuns(int x, Span<int> buffer)
    {
        if ((uint)x >= (uint)Width)
        {
            buffer[0] = Height;
            return buffer[..1];
        }

        // The rows where the color changes, from a light color before the first row, without a branch per pixel: each row is
        // written, and kept when its color differs from the previous one
        var dark = _dark;
        var changes = 0;
        var previous = 0;
        for (int i = 0, index = x; i < Height; i++, index += Width)
        {
            var value = dark[index] is not 0 ? 1 : 0;
            buffer[changes] = i;
            changes += value ^ previous;
            previous = value;
        }

        return RunBuilder.FromChanges(buffer, changes, Height);
    }
}
