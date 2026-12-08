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
            var pixels = new byte[luminance.Width * luminance.Height];
            luminance.Frames[0].CopyPixelBytesTo(pixels);
            return new Luminance(luminance, pixels);
        }
        catch
        {
            luminance.Dispose();
            throw;
        }
    }

    public void Dispose() => Image.Dispose();
}
