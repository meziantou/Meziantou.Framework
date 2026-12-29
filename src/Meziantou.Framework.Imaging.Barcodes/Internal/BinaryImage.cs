using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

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
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Gets how many times larger the image is than the one to read: its grain is as many times larger.</summary>
    public int Enlargement { get; init; } = 1;

    /// <summary>Gets the pixels, row by row: 0 for a light one.</summary>
    public ReadOnlySpan<byte> Pixels => _dark.AsSpan(0, Width * Height);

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
        var ones = Vector128.Create((byte)1);
        var i = 0;
        for (; i <= length - Vector128<byte>.Count; i += Vector128<byte>.Count)
        {
            (Vector128.Create(_dark.AsSpan(i, Vector128<byte>.Count)) ^ ones).CopyTo(dark.AsSpan(i));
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
        var threshold = luminance.Image.Frames[0].ComputeHistogram(HistogramChannel.Luminance, cancellationToken).GetOtsuThreshold();
        var pixels = luminance.Pixels;
        var dark = RentPixels(luminance.Width, luminance.Height);
        var level = (byte)Math.Min(threshold, byte.MaxValue);
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var levels = Vector128.Create(level);
            var ones = Vector128.Create((byte)1);
            for (; i <= pixels.Length - Vector128<byte>.Count; i += Vector128<byte>.Count)
            {
                (Vector128.LessThanOrEqual(Vector128.Create(pixels.AsSpan(i, Vector128<byte>.Count)), levels) & ones).CopyTo(dark.AsSpan(i));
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
    /// <remarks>Two blocks side by side are 16 pixels: a vector of a row of each. The sums, minimums and maximums are exact.</remarks>
    public static BinaryImage CreateLocalBlocks(Luminance luminance, CancellationToken cancellationToken)
    {
        var width = luminance.Width;
        var height = luminance.Height;
        var pixels = luminance.Pixels;
        var blocksX = (width + BlockSize - 1) / BlockSize;
        var blocksY = (height + BlockSize - 1) / BlockSize;
        var vectorize = Vector128.IsHardwareAccelerated;

        // The black point of each block: the mean where the block has contrast
        var blackPoints = new int[blocksX * blocksY];
        for (var by = 0; by < blocksY; by++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The last blocks overlap the previous ones to stay in the image
            var y0 = Math.Max(0, Math.Min(by * BlockSize, height - BlockSize));
            var y1 = Math.Min(height, y0 + BlockSize);
            for (var bx = 0; bx < blocksX; bx++)
            {
                if (vectorize && (bx + 2) * BlockSize <= width)
                {
                    // Two whole blocks, which do not overlap the previous ones
                    var (first, second) = GetBlockPairStatistics(pixels, width, bx * BlockSize, y0, y1);
                    var count = BlockSize * (y1 - y0);
                    blackPoints[(by * blocksX) + bx] = GetBlackPoint(blackPoints, blocksX, bx, by, first.Sum, first.Minimum, first.Maximum, count);
                    blackPoints[(by * blocksX) + bx + 1] = GetBlackPoint(blackPoints, blocksX, bx + 1, by, second.Sum, second.Minimum, second.Maximum, count);
                    bx++;
                    continue;
                }

                var x0 = Math.Max(0, Math.Min(bx * BlockSize, width - BlockSize));
                var x1 = Math.Min(width, x0 + BlockSize);
                var sum = 0;
                var min = 255;
                var max = 0;
                for (var y = y0; y < y1; y++)
                {
                    var row = y * width;
                    for (var x = x0; x < x1; x++)
                    {
                        int value = pixels[row + x];
                        sum += value;
                        min = Math.Min(min, value);
                        max = Math.Max(max, value);
                    }
                }

                blackPoints[(by * blocksX) + bx] = GetBlackPoint(blackPoints, blocksX, bx, by, sum, min, max, (x1 - x0) * (y1 - y0));
            }
        }

        // Each pixel is dark when it is at most the mean of the black points of the 5x5 blocks around its block
        var dark = RentPixels(width, height);
        var ones = Vector128.Create((byte)1);
        for (var by = 0; by < blocksY; by++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var top = Math.Clamp(by, 2, Math.Max(2, blocksY - 3));
            var y0 = by * BlockSize;
            var y1 = Math.Min(height, y0 + BlockSize);
            for (var bx = 0; bx < blocksX; bx++)
            {
                var threshold = GetThreshold(blackPoints, blocksX, blocksY, bx, top);
                var x0 = bx * BlockSize;
                if (vectorize && (bx + 2) * BlockSize <= width)
                {
                    var secondThreshold = GetThreshold(blackPoints, blocksX, blocksY, bx + 1, top);
                    var thresholds = Vector128.Create(
                        (byte)threshold, (byte)threshold, (byte)threshold, (byte)threshold, (byte)threshold, (byte)threshold, (byte)threshold, (byte)threshold,
                        (byte)secondThreshold, (byte)secondThreshold, (byte)secondThreshold, (byte)secondThreshold, (byte)secondThreshold, (byte)secondThreshold, (byte)secondThreshold, (byte)secondThreshold);
                    for (var y = y0; y < y1; y++)
                    {
                        var start = (y * width) + x0;
                        (Vector128.LessThanOrEqual(Vector128.Create(pixels.AsSpan(start, 2 * BlockSize)), thresholds) & ones).CopyTo(dark.AsSpan(start));
                    }

                    bx++;
                    continue;
                }

                var x1 = Math.Min(width, x0 + BlockSize);
                for (var y = y0; y < y1; y++)
                {
                    var row = y * width;
                    for (var x = x0; x < x1; x++)
                    {
                        dark[row + x] = pixels[row + x] <= threshold ? (byte)1 : (byte)0;
                    }
                }
            }
        }

        return new BinaryImage(width, height, dark) { Enlargement = luminance.Enlargement };
    }

    private const int BlockSize = 8;

    // The sum, the minimum and the maximum of two blocks side by side, from the column x0 and the rows y0 to y1 (excluded)
    private static ((int Sum, int Minimum, int Maximum) First, (int Sum, int Minimum, int Maximum) Second) GetBlockPairStatistics(byte[] pixels, int width, int x0, int y0, int y1)
    {
        var minimums = Vector128.Create(byte.MaxValue);
        var maximums = Vector128<byte>.Zero;
        var firstSums = Vector128<ushort>.Zero;
        var secondSums = Vector128<ushort>.Zero;
        for (var y = y0; y < y1; y++)
        {
            var values = Vector128.Create(pixels.AsSpan((y * width) + x0, 2 * BlockSize));
            minimums = Vector128.Min(minimums, values);
            maximums = Vector128.Max(maximums, values);
            var (lower, upper) = Vector128.Widen(values);
            firstSums += lower;
            secondSums += upper;
        }

        int firstMinimum = 255, firstMaximum = 0, secondMinimum = 255, secondMaximum = 0;
        for (var i = 0; i < BlockSize; i++)
        {
            firstMinimum = Math.Min(firstMinimum, minimums.GetElement(i));
            firstMaximum = Math.Max(firstMaximum, maximums.GetElement(i));
            secondMinimum = Math.Min(secondMinimum, minimums.GetElement(BlockSize + i));
            secondMaximum = Math.Max(secondMaximum, maximums.GetElement(BlockSize + i));
        }

        return ((Vector128.Sum(firstSums), firstMinimum, firstMaximum), (Vector128.Sum(secondSums), secondMinimum, secondMaximum));
    }

    private static int GetBlackPoint(int[] blackPoints, int blocksX, int bx, int by, int sum, int min, int max, int count)
    {
        const int MinimumContrast = 24;

        var average = sum / count;
        if (max - min <= MinimumContrast)
        {
            // An even block is assumed light, unless its neighbors have a black point above its minimum: then it is part
            // of a dark area (a large module) and takes their threshold
            average = min / 2;
            if (by > 0 && bx > 0)
            {
                var neighbors = (blackPoints[((by - 1) * blocksX) + bx] + (2 * blackPoints[(by * blocksX) + bx - 1]) + blackPoints[((by - 1) * blocksX) + bx - 1]) / 4;
                if (min < neighbors)
                {
                    average = neighbors;
                }
            }
        }

        return average;
    }

    // The mean of the black points of the 5x5 blocks around a block: the blocks near the edges take the 5x5 blocks inside
    private static int GetThreshold(int[] blackPoints, int blocksX, int blocksY, int bx, int top)
    {
        var left = Math.Clamp(bx, 2, Math.Max(2, blocksX - 3));
        var sum = 0;
        var count = 0;
        for (var dy = -2; dy <= 2; dy++)
        {
            var ny = top + dy;
            if ((uint)ny >= (uint)blocksY)
                continue;

            for (var dx = -2; dx <= 2; dx++)
            {
                var nx = left + dx;
                if ((uint)nx >= (uint)blocksX)
                    continue;

                sum += blackPoints[(ny * blocksX) + nx];
                count++;
            }
        }

        return sum / count;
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

        // The columns where the color changes: a vector of pixels is compared with the pixels before them, so the long runs
        // of a printed symbol are skipped, and the short ones of a photograph take no branch per pixel
        var row = _dark.AsSpan(y * Width, Width);
        buffer[0] = 0;
        var changes = row.Length > 0 && row[0] is not 0 ? 1 : 0;
        var i = 1;
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= row.Length - Vector256<byte>.Count; i += Vector256<byte>.Count)
            {
                var equal = Vector256.Equals(Vector256.Create(row.Slice(i, Vector256<byte>.Count)), Vector256.Create(row.Slice(i - 1, Vector256<byte>.Count)));
                for (var bits = ~equal.ExtractMostSignificantBits(); bits is not 0; bits &= bits - 1)
                {
                    buffer[changes++] = i + BitOperations.TrailingZeroCount(bits);
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= row.Length - Vector128<byte>.Count; i += Vector128<byte>.Count)
            {
                var different = ~Vector128.Equals(Vector128.Create(row.Slice(i, Vector128<byte>.Count)), Vector128.Create(row.Slice(i - 1, Vector128<byte>.Count)));
                if (different == Vector128<byte>.Zero)
                    continue;

                for (var bits = different.ExtractMostSignificantBits(); bits is not 0; bits &= bits - 1)
                {
                    buffer[changes++] = i + BitOperations.TrailingZeroCount(bits);
                }
            }
        }

        for (; i < row.Length; i++)
        {
            buffer[changes] = i;
            changes += row[i] != row[i - 1] ? 1 : 0;
        }

        return RunBuilder.FromChanges(buffer, changes, Width);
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
