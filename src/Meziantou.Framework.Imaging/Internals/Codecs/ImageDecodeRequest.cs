namespace Meziantou.Framework.Imaging.Internals;

/// <summary>What an eager load asks a decoder to produce.</summary>
/// <param name="PixelFormat">The requested pixel format (typed loads), or <see langword="null"/> for the default working representation of the file.</param>
/// <param name="FrameLimit">The maximum number of displayed frames (deliberate prefix selection), or <see langword="null"/> for all frames.</param>
/// <param name="Conversion">The conversion policy applied when the decoded samples are converted to <paramref name="PixelFormat"/>.</param>
internal sealed record ImageDecodeRequest(PixelFormat? PixelFormat, int? FrameLimit, PixelConversionOptions Conversion)
{
    /// <summary>
    /// Gets a value indicating whether the decoded image is a payload embedded in the file being loaded (a frame of an
    /// animated cursor), whose displayed frames the outer decoder charges itself: the frames of this decode are then not
    /// charged to the per-input tracker a second time.
    /// </summary>
    public bool IsEmbeddedPayload { get; init; }

    /// <summary>
    /// Gets the item of a file of the HEIF family (HEIC, AVIF) that is decoded instead of the primary item or the image
    /// sequence (an auxiliary image, a thumbnail), or <see langword="null"/> for the image that the file presents.
    /// </summary>
    public uint? HeifItemId { get; init; }

    /// <summary>
    /// Gets the level of a tiled OpenEXR image that is decoded instead of the one <see cref="OpenExrDecodingOptions.LevelX"/>
    /// and <see cref="OpenExrDecodingOptions.LevelY"/> select (a level of <see cref="AuxiliaryImageCollection"/>), or
    /// <see langword="null"/>.
    /// </summary>
    public (int X, int Y)? OpenExrLevel { get; init; }

    /// <summary>
    /// Gets the index of an image file directory of the SubIFD tree of a DNG file to decode as a TIFF page instead of the
    /// raw image (a preview, <see cref="DngAuxiliaryScanner"/>), or <see langword="null"/>.
    /// </summary>
    public int? DngDirectoryIndex { get; init; }

    /// <summary>Gets the color conversion that makes CMYK samples loadable, or <see langword="null"/> to reject them.</summary>
    public CmykConversionOptions? CmykConversion { get; init; }

    /// <summary>Gets the color conversion that makes CIE L*a*b* samples loadable, or <see langword="null"/> to reject them.</summary>
    public CieLabConversionOptions? CieLabConversion { get; init; }

    /// <summary>Gets the factor by which the width and the height are divided (<see cref="ImageDecodeOptions.ScaleDenominator"/>), a power of two.</summary>
    public int ScaleDenominator { get; init; } = 1;

    /// <summary>Gets the smallest size a reduced-resolution decode may produce (<see cref="ImageDecodeOptions.TargetSize"/>).</summary>
    public Size? TargetSize { get; init; }

    /// <summary>Gets a value indicating whether the request asks for a reduced resolution, exact or not.</summary>
    public bool IsScaled => ScaleDenominator > 1 || TargetSize is not null;

    /// <summary>Gets the area of the image to decode (<see cref="ImageDecodeOptions.Region"/>), or <see langword="null"/> for the whole image.</summary>
    public Rectangle? Region { get; init; }

    public static ImageDecodeRequest Create(ImageDecodeOptions options, PixelFormat? pixelFormat)
        => new(pixelFormat, options.FrameLimit, options.Conversion)
        {
            CmykConversion = options.CmykConversion,
            CieLabConversion = options.CieLabConversion,
            ScaleDenominator = options.ScaleDenominator,
            TargetSize = options.TargetSize,
            Region = options.Region,
        };

    public static ImageDecodeRequest Create(ImageReaderOptions options, PixelFormat? pixelFormat)
        => new(pixelFormat, options.FrameLimit, options.Conversion)
        {
            CmykConversion = options.CmykConversion,
            CieLabConversion = options.CieLabConversion,
            ScaleDenominator = options.ScaleDenominator,
            TargetSize = options.TargetSize,
        };

    /// <summary>
    /// Gets the scale denominator of an image that a decoder can divide by the powers of two up to
    /// <paramref name="maxDenominator"/>: <see cref="ScaleDenominator"/>, or the largest one whose size is still at least
    /// <see cref="TargetSize"/>.
    /// </summary>
    /// <param name="size">The full size of the image.</param>
    /// <param name="maxDenominator">The largest denominator the decoder supports for this image, a power of two (1 when it supports none).</param>
    /// <param name="format">The format, for the error.</param>
    /// <param name="reason">Why the image cannot be divided by a larger denominator, for the error.</param>
    /// <returns>The denominator.</returns>
    /// <exception cref="UnsupportedImageFeatureException"><see cref="ScaleDenominator"/> is larger than <paramref name="maxDenominator"/>.</exception>
    public int GetScaleDenominator(Size size, int maxDenominator, ImageFormat format, string reason)
        => GetScaleDenominator(maxDenominator, format, reason, denominator => new Size(GetScaledLength(size.Width, denominator), GetScaledLength(size.Height, denominator)));

    /// <summary>
    /// Gets the scale denominator of an image that a decoder can divide by the powers of two up to
    /// <paramref name="maxDenominator"/>, for a format whose reduced size is not always <c>ceil(size / denominator)</c>:
    /// <see cref="ScaleDenominator"/>, or the largest one whose size, as <paramref name="getScaledSize"/> computes it, is
    /// still at least <see cref="TargetSize"/>.
    /// </summary>
    /// <param name="maxDenominator">The largest denominator the decoder supports for this image, a power of two (1 when it supports none).</param>
    /// <param name="format">The format, for the error.</param>
    /// <param name="reason">Why the image cannot be divided by a larger denominator, for the error.</param>
    /// <param name="getScaledSize">Gets the size of the image decoded at a denominator.</param>
    /// <returns>The denominator.</returns>
    /// <exception cref="UnsupportedImageFeatureException"><see cref="ScaleDenominator"/> is larger than <paramref name="maxDenominator"/>.</exception>
    public int GetScaleDenominator(int maxDenominator, ImageFormat format, string reason, Func<int, Size> getScaledSize)
    {
        if (ScaleDenominator > maxDenominator)
            throw CreateUnsupportedScaleException(format, reason);

        if (TargetSize is not { } target)
            return ScaleDenominator;

        var denominator = 1;
        while (denominator < maxDenominator)
        {
            var scaled = getScaledSize(denominator * 2);
            if (scaled.Width < target.Width || scaled.Height < target.Height)
                break;

            denominator *= 2;
        }

        return denominator;
    }

    /// <summary>Gets the request given to the decoder of a codec, which may not decode at a reduced resolution.</summary>
    /// <param name="codec">The codec of the input.</param>
    /// <returns>This request.</returns>
    /// <exception cref="UnsupportedImageFeatureException">The request asks for an exact scale and the codec only decodes at full resolution, or for a region and the codec only decodes whole images.</exception>
    public ImageDecodeRequest For(ImageCodec codec)
    {
        if (Region is not null && !codec.SupportsRegionDecoding)
            throw CreateUnsupportedRegionException(codec.Format);

        return codec.SupportsScaledDecoding ? this : ForFullResolution(codec.Format, codec.SupportsRegionDecoding);
    }

    /// <summary>
    /// Gets the request given to a decoder that only decodes at full resolution: a request for an exact scale is
    /// rejected, and a <see cref="TargetSize"/> is satisfied by the full image.
    /// </summary>
    /// <param name="format">The format of the decoder.</param>
    /// <param name="supportsRegion">Whether the decoder reads <see cref="Region"/>.</param>
    /// <returns>This request.</returns>
    /// <exception cref="UnsupportedImageFeatureException">The request asks for an exact scale, or for a region that the decoder does not read.</exception>
    public ImageDecodeRequest ForFullResolution(ImageFormat format, bool supportsRegion = false)
    {
        if (Region is not null && !supportsRegion)
            throw CreateUnsupportedRegionException(format);

        if (ScaleDenominator > 1)
            throw CreateUnsupportedScaleException(format, string.Create(CultureInfo.InvariantCulture, $"{ImageFormatNames.Get(format)} images are only decoded at full resolution"));

        return this;
    }

    /// <summary>
    /// Gets the part of <see cref="Region"/> that is in an image of <paramref name="size"/> pixels, or the whole image when
    /// the request has no region.
    /// </summary>
    /// <param name="size">The size of the stored image, before its orientation.</param>
    /// <param name="format">The format, for the error.</param>
    /// <returns>The area to decode, never empty.</returns>
    /// <exception cref="UnsupportedImageFeatureException">The region does not meet the image.</exception>
    public Rectangle GetRegion(Size size, ImageFormat format)
    {
        var image = new Rectangle(0, 0, size.Width, size.Height);
        if (Region is not { } region)
            return image;

        // The region may extend past the image: only its part in the image is decoded. Its right and bottom edges are
        // computed on 64 bits, as a region may end past int.MaxValue
        var x1 = (int)Math.Min(size.Width, (long)region.X + region.Width);
        var y1 = (int)Math.Min(size.Height, (long)region.Y + region.Height);
        if (region.X >= x1 || region.Y >= y1)
            throw new UnsupportedImageFeatureException(string.Create(CultureInfo.InvariantCulture, $"The region {region} does not meet the image of {size.Width}x{size.Height} pixels."), format, "Region decoding");

        return Rectangle.FromLTRB(region.X, region.Y, x1, y1);
    }

    /// <summary>Gets <c>ceil(length / denominator)</c>.</summary>
    /// <param name="length">A width or a height.</param>
    /// <param name="denominator">The scale denominator.</param>
    /// <returns>The scaled length.</returns>
    public static int GetScaledLength(int length, int denominator) => (int)(((long)length + denominator - 1) / denominator);

    private static UnsupportedImageFeatureException CreateUnsupportedRegionException(ImageFormat format)
        => new(string.Create(CultureInfo.InvariantCulture, $"{ImageFormatNames.Get(format)} images cannot be decoded by area: decode the whole image and crop it."), format, "Region decoding");

    /// <summary>Creates the error of a request for an exact scale (<see cref="ScaleDenominator"/>) that the image does not allow.</summary>
    /// <param name="format">The format.</param>
    /// <param name="reason">Why the image cannot be decoded at that scale.</param>
    /// <returns>The exception.</returns>
    public UnsupportedImageFeatureException CreateUnsupportedScaleException(ImageFormat format, string reason)
        => new(string.Create(CultureInfo.InvariantCulture, $"The image cannot be decoded at 1/{ScaleDenominator} of its size: {reason}. Set TargetSize instead of ScaleDenominator to decode at the smallest size the image allows."), format, "Scaled decoding");
}
