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

    private static Luminance Create(Image<Gray8> luminance)
    {
        var pixels = new byte[luminance.Width * luminance.Height];
        luminance.Frames[0].CopyPixelBytesTo(pixels);
        return new Luminance(luminance, pixels);
    }

    public void Dispose() => Image.Dispose();
}
