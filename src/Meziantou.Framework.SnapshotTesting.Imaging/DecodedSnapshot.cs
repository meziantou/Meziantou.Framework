using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.SnapshotTesting.Imaging;

/// <summary>
/// Every frame of an image file: the displayed frames of an animation, the pages of a TIFF file, the images of a PNM file, the
/// representations of an ICO or CUR file, or the surfaces of a DDS or KTX 2.0 texture, in file order.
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
    public bool HasHighPrecisionSamples => _images.Exists(static image => PixelFormats.GetBitsPerComponent(image.PixelFormat) > 8);

    /// <summary>Gets a value indicating whether a frame has floating-point samples, which can be outside the range of the integer ones.</summary>
    public bool HasFloatingPointSamples => _images.Exists(static image => PixelFormats.IsFloatingPoint(image.PixelFormat));

    /// <summary>Decodes an image file. CMYK images are converted to RGB.</summary>
    /// <exception cref="ImageException">The data is not an image, or the library cannot decode it.</exception>
    /// <exception cref="NotSupportedException">The library cannot decode the data.</exception>
    public static DecodedSnapshot Load(byte[] data)
    {
        var images = new List<Image>();
        try
        {
            var format = Image.DetectFormat(data.AsSpan(0, Math.Min(data.Length, Image.FormatDetectionPrefixLength)));
            if (format is ImageFormat.Pnm)
            {
                LoadPnm(data, images);
            }
            else if (IsCollection(format))
            {
                LoadCollection(data, images);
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

    private static void LoadCollection(ReadOnlySpan<byte> data, List<Image> images)
    {
        using var collection = ImageCollection.Load(data);
        foreach (var entry in collection.Entries)
        {
            images.Add(entry.Decode(DecodeOptions));
        }
    }

    /// <summary>
    /// Decodes the images of a PNM file. The bytes after the last image are ignored when they are not an image, such as padding:
    /// <see cref="ImageCollection"/> rejects a file that has them, but <see cref="Image.Load(ReadOnlySpan{byte}, ImageDecodeOptions?)"/> does not.
    /// </summary>
    private static void LoadPnm(ReadOnlySpan<byte> data, List<Image> images)
    {
        try
        {
            LoadCollection(data, images);
            return;
        }
        catch (InvalidImageContentException) when (IsBinaryPnm(data))
        {
            DisposeAll(images);
            images.Clear();
        }

        do
        {
            images.Add(Image.Load(data, DecodeOptions));
            data = data[GetLengthOfFirstImage(data)..].TrimStart(" \t\n\r\v\f"u8);
        }
        while (IsBinaryPnm(data));

        // The pixels of the other PNM images are text, which can be followed by any other text
        if (IsPnm(data))
        {
            LoadCollection(data, images);
        }
    }

    private static bool IsBinaryPnm(ReadOnlySpan<byte> data) => IsPnm(data) && data[1] is >= (byte)'4';

    private static bool IsPnm(ReadOnlySpan<byte> data)
        => data is [(byte)'P', >= (byte)'1' and <= (byte)'7'] or [(byte)'P', >= (byte)'1' and <= (byte)'7', (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\v' or (byte)'\f', ..];

    /// <summary>
    /// Gets the length of the binary PNM image at the start of the data, which can be decoded. The decoder ignores the bytes after
    /// the image without telling where it ends: this is the length of the shortest data that it decodes.
    /// </summary>
    private static int GetLengthOfFirstImage(ReadOnlySpan<byte> data)
    {
        var start = 0;
        var end = data.Length;
        while (start < end)
        {
            var middle = start + ((end - start) / 2);
            if (CanDecode(data[..middle]))
            {
                end = middle;
            }
            else
            {
                start = middle + 1;
            }
        }

        return end;

        static bool CanDecode(ReadOnlySpan<byte> data)
        {
            try
            {
                using var image = Image.Load(data, DecodeOptions);
                return true;
            }
            catch (ImageException)
            {
                return false;
            }
        }
    }

    /// <summary>Indicates whether a file of the format can have several images, which <see cref="Image.Load(ReadOnlySpan{byte}, ImageDecodeOptions?)"/> does not read.</summary>
    internal static bool IsCollection(ImageFormat format) => format is ImageFormat.Tiff or ImageFormat.Ico or ImageFormat.Cur or ImageFormat.Pnm or ImageFormat.Dds or ImageFormat.Ktx2;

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
