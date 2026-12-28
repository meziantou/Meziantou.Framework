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
            return Create(enlarged);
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
        var smoothed = Image.CloneAs<Gray8>();
        try
        {
            smoothed.BoxBlur(radius: 1, cancellationToken: cancellationToken);
            return Create(smoothed);
        }
        catch
        {
            smoothed.Dispose();
            throw;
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

    private static Luminance Create(Image<Gray8> luminance)
    {
        var pixels = new byte[luminance.Width * luminance.Height];
        luminance.Frames[0].CopyPixelBytesTo(pixels);
        return new Luminance(luminance, pixels);
    }

    public void Dispose() => Image.Dispose();
}
