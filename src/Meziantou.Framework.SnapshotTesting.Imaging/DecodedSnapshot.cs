using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.SnapshotTesting.Imaging;

/// <summary>
/// Every frame of an image file: the displayed frames of an animation, the pages of a TIFF file, or the representations of
/// an ICO or CUR file, in file order.
/// </summary>
internal sealed class DecodedSnapshot : IDisposable
{
    private static readonly ImageDecodeOptions DecodeOptions = new() { CmykConversion = CmykConversionOptions.Default };

    // The pixels are compared, not the colors they mean: a gray profile on an image converted to RGBA is dropped
    private static readonly PixelConversionOptions ConversionOptions = new() { DiscardIncompatibleColorProfile = true };

    private readonly List<Image> _images;

    // The images disposed with this instance: all of them, except the ones a conversion shares with its source
    private readonly List<Image> _ownedImages;

    private DecodedSnapshot(List<Image> images)
        : this(images, images)
    {
    }

    private DecodedSnapshot(List<Image> images, List<Image> ownedImages)
    {
        _images = images;
        _ownedImages = ownedImages;
        var frames = new List<ImageFrame>();
        foreach (var image in images)
        {
            foreach (var frame in image.Frames)
            {
                frames.Add(frame);
            }
        }

        Frames = frames;
    }

    /// <summary>Gets the decoded images: one, or one per page or representation.</summary>
    public IReadOnlyList<Image> Images => _images;

    /// <summary>Gets the frames of every image, in order.</summary>
    public IReadOnlyList<ImageFrame> Frames { get; }

    /// <summary>Gets a value indicating whether a frame has samples of more than 8 bits.</summary>
    public bool HasHighPrecisionSamples => _images.Exists(static image => image.PixelFormat is PixelFormat.Rgba64 or PixelFormat.Gray16 or PixelFormat.La32 or PixelFormat.Rgb48 or PixelFormat.Rgba1010102);

    /// <summary>Gets a value indicating whether a frame has floating-point samples.</summary>
    public bool HasFloatingPointSamples => _images.Exists(static image => IsFloatingPoint(image.PixelFormat));

    /// <summary>Gets a value indicating whether the samples of a pixel format are floating-point numbers, which can be outside [0, 1].</summary>
    public static bool IsFloatingPoint(PixelFormat format) => format is PixelFormat.RgbaFloat or PixelFormat.RgbaHalf or PixelFormat.GrayFloat or PixelFormat.GrayHalf or PixelFormat.LaFloat or PixelFormat.LaHalf;

    /// <summary>Decodes an image file. CMYK images are converted to RGB.</summary>
    /// <exception cref="ImageException">The data is not an image, or the library cannot decode it.</exception>
    /// <exception cref="NotSupportedException">The library cannot decode the data.</exception>
    public static DecodedSnapshot Load(byte[] data)
    {
        var images = new List<Image>();
        try
        {
            var format = Image.DetectFormat(data.AsSpan(0, Math.Min(data.Length, Image.FormatDetectionPrefixLength)));
            if (format is ImageFormat.Tiff or ImageFormat.Ico or ImageFormat.Cur)
            {
                using var collection = ImageCollection.Load(data);
                foreach (var entry in collection.Entries)
                {
                    images.Add(entry.Decode(DecodeOptions));
                }
            }
            else
            {
                images.Add(Image.Load(data, DecodeOptions));
            }

            return new DecodedSnapshot(images);
        }
        catch
        {
            DisposeAll(images);
            throw;
        }
    }

    /// <summary>
    /// Gets every frame as <typeparamref name="TPixel"/> pixels; the frames of the result are <see cref="ImageFrame{TPixel}"/>.
    /// An image that already has <typeparamref name="TPixel"/> pixels is shared with this instance, not copied: the result
    /// must not outlive this instance, and its pixels must not be modified.
    /// </summary>
    public DecodedSnapshot ConvertTo<TPixel>()
        where TPixel : unmanaged
    {
        var images = new List<Image>(_images.Count);
        var ownedImages = new List<Image>(_images.Count);
        try
        {
            foreach (var image in _images)
            {
                // A conversion to the same pixel format copies the pixels unchanged
                if (image is Image<TPixel>)
                {
                    images.Add(image);
                }
                else
                {
                    var converted = image.CloneAs<TPixel>(ConversionOptions);
                    ownedImages.Add(converted);
                    images.Add(converted);
                }
            }

            return new DecodedSnapshot(images, ownedImages);
        }
        catch
        {
            DisposeAll(ownedImages);
            throw;
        }
    }

    public void Dispose() => DisposeAll(_ownedImages);

    private static void DisposeAll(List<Image> images)
    {
        foreach (var image in images)
        {
            image.Dispose();
        }
    }
}
