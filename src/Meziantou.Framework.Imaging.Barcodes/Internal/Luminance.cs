using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// The luminance of the first frame of an image, a transparent background being white: the image, for the threshold
/// methods of the imaging library, and its levels, row by row, which the binarizations and the scan lines read.
/// </summary>
internal sealed class Luminance : IDisposable
{
    private Luminance(Image<Gray8> image, byte[] pixels)
    {
        Image = image;
        Pixels = pixels;
    }

    public Image<Gray8> Image { get; }

    /// <summary>Gets the levels of the pixels, row by row. They must not be modified.</summary>
    public byte[] Pixels { get; }

    public int Width => Image.Width;

    public int Height => Image.Height;

    /// <summary>Gets how many times larger the image is than the one to read.</summary>
    public int Enlargement { get; private init; } = 1;

    public static Luminance Create(Image image)
    {
        var options = new PixelConversionOptions
        {
            BackgroundColor = Rgba64.FromRgba32(Colors.White),
            DiscardIncompatibleColorProfile = true,
        };

        Image<Gray8> luminance;
        if (image.Frames.Count > 1)
        {
            using var firstFrame = image.CloneFrame(0);
            luminance = firstFrame.CloneAs<Gray8>(options);
        }
        else
        {
            luminance = image.CloneAs<Gray8>(options);
        }

        try
        {
            return Create(luminance);
        }
        catch
        {
            luminance.Dispose();
            throw;
        }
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

        var enlarged = Image.CloneAs<Gray8>();
        try
        {
            enlarged.Resize(new ResizeOptions(Width * factor, Height * factor) { Filter = filter }, cancellationToken);
            return Create(enlarged, factor);
        }
        catch (ImageResourceLimitException)
        {
            // The image is within its limits (the largest side is 32,768 pixels by default), but not the enlarged one
            enlarged.Dispose();
            return null;
        }
        catch
        {
            enlarged.Dispose();
            throw;
        }
    }

    /// <summary>Creates an image whose pixels are the mean of the 3x3 pixels around them: the noise is 3 times lower.</summary>
    public Luminance Smooth(CancellationToken cancellationToken)
    {
        // The sums of the 3 pixels of each column, with the ones on the left and on the right of the image
        var pixels = new byte[Pixels.Length];
        var sums = new ushort[Width + 2];
        for (var y = 0; y < Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var above = Pixels.AsSpan(Math.Max(y - 1, 0) * Width, Width);
            var row = Pixels.AsSpan(y * Width, Width);
            var below = Pixels.AsSpan(Math.Min(y + 1, Height - 1) * Width, Width);
            SumColumns(above, row, below, sums.AsSpan(1, Width));
            sums[0] = sums[1];
            sums[^1] = sums[^2];
            AverageColumns(sums, pixels.AsSpan(y * Width, Width));
        }

        return new Luminance(Imaging.Image.ImportPixelBytes<Gray8>(pixels, Width, Height, configuration: Image.Configuration), pixels) { Enlargement = Enlargement };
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
        Span<int> levels = stackalloc int[256];
        Span<int> steps = stackalloc int[256];
        levels.Clear();
        steps.Clear();
        var count = 0;
        for (var y = 0; y < Height - 1; y += RowStep)
        {
            var row = Pixels.AsSpan(y * Width, Width);
            var next = Pixels.AsSpan((y + 1) * Width, Width);
            for (var x = 0; x < row.Length - 1; x++)
            {
                levels[row[x]]++;
                steps[Math.Max(Math.Abs(row[x] - row[x + 1]), Math.Abs(row[x] - next[x]))]++;
                count++;
            }
        }

        var range = GetPercentile(levels, count, 1 - ExtremeLevels) - GetPercentile(levels, count, ExtremeLevels);
        return range > 0 && GetPercentile(steps, count, 1 - SteepestEdges) < range * MaximumStep;

        static int GetPercentile(ReadOnlySpan<int> histogram, int count, double percentile)
        {
            var total = 0;
            for (var i = 0; i < histogram.Length; i++)
            {
                total += histogram[i];
                if (total >= count * percentile)
                    return i;
            }

            return histogram.Length - 1;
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
        var sharpened = Image.CloneAs<Gray8>();
        try
        {
            // The pixels are replaced by the ones of the sharpened image
            sharpened.BoxBlur(Radius, cancellationToken: cancellationToken);
            sharpened.Frames[0].ProcessPixelRows(accessor =>
            {
                for (var y = 0; y < accessor.Height; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    var source = Pixels.AsSpan(y * Width, Width);
                    for (var x = 0; x < row.Length; x++)
                    {
                        row[x] = new Gray8((byte)Math.Clamp(source[x] + (Strength * (source[x] - row[x].Value)), 0, 255));
                    }
                }
            });
            return Create(sharpened);
        }
        catch
        {
            sharpened.Dispose();
            throw;
        }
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

        var reduced = Image.CloneAs<Gray8>();
        try
        {
            reduced.Resize(new ResizeOptions(width, height) { Filter = ResamplingFilter.Box }, cancellationToken);
            return Create(reduced);
        }
        catch
        {
            reduced.Dispose();
            throw;
        }
    }

    private static Luminance Create(Image<Gray8> luminance, int enlargement = 1)
    {
        var pixels = new byte[luminance.Width * luminance.Height];
        luminance.Frames[0].CopyPixelBytesTo(pixels);
        return new Luminance(luminance, pixels) { Enlargement = enlargement };
    }

    public void Dispose() => Image.Dispose();
}
