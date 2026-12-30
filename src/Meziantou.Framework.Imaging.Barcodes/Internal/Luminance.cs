using System.Buffers;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// The luminance of the first frame of an image, a transparent background being white: the image, for the threshold
/// methods of the imaging library, and its levels, row by row, which the binarizations and the scan lines read.
/// </summary>
internal sealed class Luminance : IDisposable
{
    // The levels, in a buffer of the shared pool that can be longer than the pixels, returned when the image is disposed: the
    // readers create a few images, too large to allocate each of them
    private byte[] _pixels;
    private ImageHistogram? _histogram;

    private Luminance(byte[] pixels, int width, int height, ImageConfiguration configuration)
    {
        // An image over the same levels, without a copy
        Image = Imaging.Image.WrapMemory<Gray8>(pixels.AsMemory(0, width * height), width, height, configuration: configuration);
        _pixels = pixels;
        Width = width;
        Height = height;
    }

    /// <summary>Gets the image, whose pixels are <see cref="Pixels"/>. It must not be modified.</summary>
    public Image<Gray8> Image { get; }

    /// <summary>Gets the levels of the pixels, row by row.</summary>
    public ReadOnlySpan<byte> Pixels => _pixels.AsSpan(0, Width * Height);

    /// <summary>Gets the buffer of <see cref="Pixels"/>, which can be longer. It must not be modified, or used after the image is disposed.</summary>
    public byte[] Buffer => _pixels;

    public int Width { get; }

    public int Height { get; }

    /// <summary>Gets how many times larger the image is than the one to read.</summary>
    public int Enlargement { get; private init; } = 1;

    public static Luminance Create(Image image)
    {
        var options = new PixelConversionOptions
        {
            BackgroundColor = Rgba64.FromRgba32(Colors.White),
            DiscardIncompatibleColorProfile = true,
        };

        if (image.Frames.Count > 1)
        {
            using var firstFrame = image.CloneFrame(0);
            using var firstLuminance = firstFrame.CloneAs<Gray8>(options);
            return Create(firstLuminance);
        }

        // The levels of the pixels are their luminance
        if (image is Image<Gray8> gray)
            return Create(gray);

        using var luminance = image.CloneAs<Gray8>(options);
        return Create(luminance);
    }

    // The enlarged images of the photographs of a phone would be too large
    private const long MaximumEnlargedPixels = 16_000_000;

    /// <summary>
    /// Creates a larger image, for the symbols whose modules are 1 or 2 pixels wide: the threshold of a pixel comes from
    /// the pixels around it, and the interpolation separates the modules that a whole pixel cannot.
    /// </summary>
    /// <returns>The enlarged image, or <see langword="null"/> when it would be too large, for the reader or for the resource limits of the image.</returns>
    public Luminance? Enlarge(int factor, ResamplingFilter filter, CancellationToken cancellationToken)
    {
        if ((long)Width * factor * Height * factor > MaximumEnlargedPixels)
            return null;

        using var enlarged = Image.CloneAs<Gray8>();
        try
        {
            enlarged.Resize(new ResizeOptions(Width * factor, Height * factor) { Filter = filter }, cancellationToken);
            return Create(enlarged, factor);
        }
        catch (ImageResourceLimitException)
        {
            // The image is within its limits (the largest side is 32,768 pixels by default), but not the enlarged one
            return null;
        }
    }

    /// <summary>Creates an image whose pixels are the mean of the 3x3 pixels around them: the noise is 3 times lower.</summary>
    public Luminance Smooth(CancellationToken cancellationToken)
    {
        // The sums of the 3 pixels of each column, with the ones on the left and on the right of the image
        var sums = new ushort[Width + 2];
        return Create(Width, Height, Image.Configuration, Enlargement, averages =>
        {
            for (var y = 0; y < Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var above = Pixels.Slice(Math.Max(y - 1, 0) * Width, Width);
                var row = Pixels.Slice(y * Width, Width);
                var below = Pixels.Slice(Math.Min(y + 1, Height - 1) * Width, Width);
                SumColumns(above, row, below, sums.AsSpan(1, Width));
                sums[0] = sums[1];
                sums[^1] = sums[^2];
                AverageColumns(sums, averages.Slice(y * Width, Width));
            }
        });
    }

    private static void SumColumns(ReadOnlySpan<byte> above, ReadOnlySpan<byte> row, ReadOnlySpan<byte> below, Span<ushort> sums)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            for (; x <= row.Length - Vector128<byte>.Count; x += Vector128<byte>.Count)
            {
                var (aboveLower, aboveUpper) = Vector128.Widen(Vector128.Create(above.Slice(x, Vector128<byte>.Count)));
                var (rowLower, rowUpper) = Vector128.Widen(Vector128.Create(row.Slice(x, Vector128<byte>.Count)));
                var (belowLower, belowUpper) = Vector128.Widen(Vector128.Create(below.Slice(x, Vector128<byte>.Count)));
                (aboveLower + rowLower + belowLower).CopyTo(sums.Slice(x));
                (aboveUpper + rowUpper + belowUpper).CopyTo(sums.Slice(x + Vector128<ushort>.Count));
            }
        }

        for (; x < row.Length; x++)
        {
            sums[x] = (ushort)(above[x] + row[x] + below[x]);
        }
    }

    // The mean of 9 pixels, rounded to the nearest level: the product divides exactly all the sums of 9 levels
    private static void AverageColumns(ReadOnlySpan<ushort> sums, Span<byte> averages)
    {
        const uint Rounding = 4;
        const uint Reciprocal = (65536 / 9) + 1;
        var x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            for (; x <= averages.Length - Vector128<byte>.Count; x += Vector128<byte>.Count)
            {
                Vector128.Narrow(Average(sums.Slice(x)), Average(sums.Slice(x + Vector128<ushort>.Count))).CopyTo(averages.Slice(x));
            }
        }

        for (; x < averages.Length; x++)
        {
            averages[x] = (byte)(((sums[x] + (uint)sums[x + 1] + sums[x + 2] + Rounding) * Reciprocal) >> 16);
        }

        static Vector128<ushort> Average(ReadOnlySpan<ushort> sums)
        {
            var sum = Vector128.Create(sums.Slice(0, Vector128<ushort>.Count)) + Vector128.Create(sums.Slice(1, Vector128<ushort>.Count)) + Vector128.Create(sums.Slice(2, Vector128<ushort>.Count)) + Vector128.Create((ushort)Rounding);
            var (lower, upper) = Vector128.Widen(sum);
            return Vector128.Narrow((lower * Reciprocal) >> 16, (upper * Reciprocal) >> 16);
        }
    }

    /// <summary>Gets the threshold of Otsu: the levels at most at the threshold are dark.</summary>
    public byte GetOtsuThreshold(CancellationToken cancellationToken) => (byte)Math.Min(GetHistogram(cancellationToken).GetOtsuThreshold(), byte.MaxValue);

    /// <summary>
    /// Gets whether the image has two levels, and the lowest one is 0. The thresholds of Otsu and of Sauvola are then equivalent: the
    /// one of Sauvola is never negative, and it is less than the mean of the window where the window has both levels, and
    /// than its only level otherwise.
    /// </summary>
    public bool IsBlackAndAnotherLevel(CancellationToken cancellationToken)
    {
        var counts = GetHistogram(cancellationToken).Counts;
        return counts[0] > 0 && counts[1..].IndexOfAnyExcept(0) is >= 0 and var other && counts[(other + 2)..].IndexOfAnyExcept(0) < 0;
    }

    private ImageHistogram GetHistogram(CancellationToken cancellationToken) => _histogram ??= Image.Frames[0].ComputeHistogram(HistogramChannel.Luminance, cancellationToken);

    /// <summary>
    /// Gets whether the image is out of focus: its steepest edges take several pixels to go from its dark levels to its light ones.
    /// </summary>
    public bool IsBlurred()
    {
        // Enough rows to know, and a few pixels, such as the ones of the noise, do not count
        const int RowStep = 4;
        const double SteepestEdges = 0.001;
        const double ExtremeLevels = 0.01;
        const double MaximumStep = 0.3;
        Span<int> levels = stackalloc int[PartialCounts * 256];
        Span<int> steps = stackalloc int[PartialCounts * 256];
        levels.Clear();
        steps.Clear();
        var count = 0;
        var rowSteps = new byte[Width - 1];
        for (var y = 0; y < Height - 1; y += RowStep)
        {
            var row = Pixels.Slice(y * Width, Width);
            GetSteps(row, Pixels.Slice((y + 1) * Width, Width), rowSteps);
            CountLevels(row[..^1], levels);
            CountLevels(rowSteps, steps);
            count += rowSteps.Length;
        }

        AddPartialCounts(levels);
        AddPartialCounts(steps);
        var range = GetPercentile(levels, count, 1 - ExtremeLevels) - GetPercentile(levels, count, ExtremeLevels);
        return range > 0 && GetPercentile(steps, count, 1 - SteepestEdges) < range * MaximumStep;

        static int GetPercentile(ReadOnlySpan<int> histogram, int count, double percentile)
        {
            var total = 0;
            for (var i = 0; i < 256; i++)
            {
                total += histogram[i];
                if (total >= count * percentile)
                    return i;
            }

            return 255;
        }
    }

    // The largest difference between each pixel and the ones on its right and below it
    private static void GetSteps(ReadOnlySpan<byte> row, ReadOnlySpan<byte> below, Span<byte> steps)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            for (; x <= steps.Length - Vector128<byte>.Count; x += Vector128<byte>.Count)
            {
                var pixels = Vector128.Create(row.Slice(x, Vector128<byte>.Count));
                var right = Vector128.Create(row.Slice(x + 1, Vector128<byte>.Count));
                var bottom = Vector128.Create(below.Slice(x, Vector128<byte>.Count));
                var highest = Vector128.Max(pixels, Vector128.Max(right, bottom));
                var lowest = Vector128.Min(pixels, Vector128.Min(right, bottom));
                Vector128.Max(highest - pixels, pixels - lowest).CopyTo(steps.Slice(x));
            }
        }

        for (; x < steps.Length; x++)
        {
            steps[x] = (byte)Math.Max(Math.Abs(row[x] - row[x + 1]), Math.Abs(row[x] - below[x]));
        }
    }

    // Each of the 4 consecutive pixels has its own counts: the count of a level that repeats does not wait for the previous one
    private const int PartialCounts = 4;

    private static void CountLevels(ReadOnlySpan<byte> pixels, Span<int> counts)
    {
        counts = counts[..(PartialCounts * 256)];
        for (; pixels.Length >= PartialCounts; pixels = pixels[PartialCounts..])
        {
            counts[pixels[0]]++;
            counts[256 + pixels[1]]++;
            counts[512 + pixels[2]]++;
            counts[768 + pixels[3]]++;
        }

        foreach (var pixel in pixels)
        {
            counts[pixel]++;
        }
    }

    // The counts of each level are then the first ones
    private static void AddPartialCounts(Span<int> counts)
    {
        for (var level = 0; level < 256; level++)
        {
            counts[level] += counts[256 + level] + counts[512 + level] + counts[768 + level];
        }
    }

    /// <summary>
    /// Creates an image whose edges are sharper: the difference between each pixel and the mean of the pixels around it is
    /// larger. It separates the modules of a symbol that is out of focus.
    /// </summary>
    public Luminance Sharpen(CancellationToken cancellationToken)
    {
        const int Radius = 3;
        const int Strength = 4;
        using var blurred = Image.CloneAs<Gray8>();
        blurred.BoxBlur(Radius, cancellationToken: cancellationToken);
        return Create(Width, Height, Image.Configuration, enlargement: 1, sharpened =>
        {
            blurred.Frames[0].CopyPixelBytesTo(sharpened);
            var source = Pixels;
            for (var i = 0; i < sharpened.Length; i++)
            {
                sharpened[i] = (byte)Math.Clamp(source[i] + (Strength * (source[i] - sharpened[i])), 0, 255);
            }
        });
    }

    /// <summary>Creates a smaller image, whose pixels are the mean of the pixels they cover.</summary>
    /// <returns>The reduced image, or <see langword="null"/> when no symbol would fit in it.</returns>
    public Luminance? Reduce(double factor, CancellationToken cancellationToken)
    {
        // The smallest symbol, 11 modules wide, with modules of 2 pixels
        const int MinimumSize = 22;
        var width = (int)Math.Ceiling(Width * factor);
        var height = (int)Math.Ceiling(Height * factor);
        if (Math.Max(width, height) < MinimumSize)
            return null;

        if (factor is 0.5 && Width % 2 is 0 && Height % 2 is 0)
        {
            return Create(width, height, Image.Configuration, enlargement: 1, reduced =>
            {
                for (var y = 0; y < height; y++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AverageSquares(Pixels.Slice(2 * y * Width, Width), Pixels.Slice(((2 * y) + 1) * Width, Width), reduced.Slice(y * width, width));
                }
            });
        }

        using var reduced = Image.CloneAs<Gray8>();
        reduced.Resize(new ResizeOptions(width, height) { Filter = ResamplingFilter.Box }, cancellationToken);
        return Create(reduced);
    }

    // The mean of the squares of 2x2 pixels of two rows, rounded to the nearest level, as the box filter computes it
    private static void AverageSquares(ReadOnlySpan<byte> row, ReadOnlySpan<byte> below, Span<byte> averages)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            for (; x <= averages.Length - Vector128<byte>.Count; x += Vector128<byte>.Count)
            {
                Vector128.Narrow(Average(row, below, 2 * x), Average(row, below, (2 * x) + Vector128<byte>.Count)).CopyTo(averages.Slice(x));
            }
        }

        for (; x < averages.Length; x++)
        {
            averages[x] = (byte)((row[2 * x] + row[(2 * x) + 1] + below[2 * x] + below[(2 * x) + 1] + 2) / 4);
        }

        static Vector128<ushort> Average(ReadOnlySpan<byte> row, ReadOnlySpan<byte> below, int x)
        {
            var sums = AddPairs(row.Slice(x, Vector128<byte>.Count)) + AddPairs(below.Slice(x, Vector128<byte>.Count));
            return (sums + Vector128.Create((ushort)2)) >>> 2;
        }

        static Vector128<ushort> AddPairs(ReadOnlySpan<byte> pixels)
        {
            var values = Vector128.Create(pixels).AsUInt16();
            return (values & Vector128.Create((ushort)0x00FF)) + (values >>> 8);
        }
    }

    private static Luminance Create(Image<Gray8> image, int enlargement = 1)
        => Create(image.Width, image.Height, image.Configuration, enlargement, pixels => image.Frames[0].CopyPixelBytesTo(pixels));

    // The action writes all the levels: the buffer has the ones of a previous image
    private static Luminance Create(int width, int height, ImageConfiguration configuration, int enlargement, SpanAction write)
    {
        var pixels = ArrayPool<byte>.Shared.Rent(width * height);
        try
        {
            write(pixels.AsSpan(0, width * height));
            return new Luminance(pixels, width, height, configuration) { Enlargement = enlargement };
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(pixels);
            throw;
        }
    }

    private delegate void SpanAction(Span<byte> pixels);

    public void Dispose()
    {
        Image.Dispose();
        var pixels = _pixels;
        _pixels = [];
        ArrayPool<byte>.Shared.Return(pixels);
    }
}
