using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering.Colors;
using Meziantou.Framework.Pdf.Rendering.Functions;

namespace Meziantou.Framework.Pdf.Rendering.Images;

/// <summary>
/// Decodes the image XObjects and inline images of a document (ISO 32000-2, 8.9) to sRGB with alpha: the samples of
/// every bit depth and color space with their decode array, the stencil masks, the explicit and color key masks, the
/// soft masks. The JPEG and JPEG 2000 images are decoded by the codecs of Meziantou.Framework.Imaging.
/// </summary>
internal static class PdfImageDecoder
{
    // The pixels of an image: the limit of a frame of Imaging
    private const long MaxPixels = 100_000_000;

    // The samples of an image of several components, unpacked
    private const long MaxSamples = 256_000_000;

    // The pixels of a mask, reduced to MaxPixels when it has more: a mask of 1 bit per pixel is often much larger than its image
    private const long MaxMaskPixels = 4 * MaxPixels;

    // The pixels of a compressed image that has more than MaxPixels, once reduced: the decoders need several bytes of working memory for each
    private const long MaxReducedPixels = 32_000_000;

    // The pixels an image can declare when its data holds less than a quarter of them (LacksData)
    private const long MaxPixelsWithoutData = 16L * 1024 * 1024;

    public static DecodedImage? Decode(PdfStream stream, PdfDictionary? resources, RenderCache cache) => Decode(stream, resources, cache, checkData: false, out _);

    /// <summary>Decodes an image XObject.</summary>
    /// <param name="stream">The image.</param>
    /// <param name="resources">The resources the image is painted with.</param>
    /// <param name="cache">The cache, which owns the decoded image.</param>
    /// <param name="checkData">Whether an image that <see cref="LacksData"/> is not decoded.</param>
    /// <param name="lacksData">Whether the image is not decoded because it <see cref="LacksData"/>.</param>
    /// <returns>The image, or <see langword="null"/> when it has no pixels or lacks data.</returns>
    public static DecodedImage? Decode(PdfStream stream, PdfDictionary? resources, RenderCache cache, bool checkData, out bool lacksData)
    {
        var dictionary = stream.Dictionary;
        var filters = PdfFilterPipeline.GetFilterNames(dictionary);
        var last = filters.Count > 0 ? filters[^1].Value : null;
        var data = last is "DCTDecode" or "JPXDecode" ? PdfFilterPipeline.Decode(stream, stopBeforeImageFilters: true, out _) : PdfFilterPipeline.Decode(stream, CheckSize(dictionary, cache));
        return DecodeData(data, last, dictionary, resources, cache, checkData, out lacksData);
    }

    public static DecodedImage? DecodeInline(PdfDictionary inline, ReadOnlyMemory<byte> encoded, PdfDictionary? resources, PdfDecodeLimits limits, RenderCache cache) => DecodeInline(inline, encoded, resources, limits, cache, checkData: false, out _);

    /// <summary>Decodes an inline image, as <see cref="Decode(PdfStream, PdfDictionary?, RenderCache, bool, out bool)"/>.</summary>
    public static DecodedImage? DecodeInline(PdfDictionary inline, ReadOnlyMemory<byte> encoded, PdfDictionary? resources, PdfDecodeLimits limits, RenderCache cache, bool checkData, out bool lacksData)
    {
        // The abbreviations of inline images (8.9.7)
        var dictionary = new PdfDictionary();
        foreach (var (key, value) in inline)
        {
            // A key that is not abbreviated is kept as read: its text can have a null character, which PdfName.Create rejects (fuzz regression)
            var name = key.Value switch
            {
                "W" => "Width",
                "H" => "Height",
                "BPC" => "BitsPerComponent",
                "CS" => "ColorSpace",
                "D" => "Decode",
                "DP" => "DecodeParms",
                "F" => "Filter",
                "IM" => "ImageMask",
                "I" => "Interpolate",
                _ => null,
            };
            dictionary[name is null ? key : PdfName.Create(name)] = value;
        }

        var filters = PdfFilterPipeline.GetFilterNames(dictionary);
        var last = filters.Count > 0 ? filters[^1].Value : null;
        var stopBeforeImage = last is "DCTDecode" or "JPXDecode";
        var data = PdfFilterPipeline.Decode(encoded, dictionary, stopBeforeImage ? limits : limits.WithWork(CheckSize(dictionary, cache)), stopBeforeImage, out _);
        return DecodeData(data, last, dictionary, resources, cache, checkData, out lacksData);
    }

    /// <summary>Checks the count of pixels of an image that is not a JPEG or JPEG 2000 image, before its data is decoded.</summary>
    /// <returns>What counts the work of the filters.</returns>
    private static Action<long> CheckSize(PdfDictionary dictionary, RenderCache cache)
    {
        CheckSize((int)Math.Clamp(dictionary.GetInteger(PdfNames.Width, 0), 0, int.MaxValue), (int)Math.Clamp(dictionary.GetInteger(PdfNames.Height, 0), 0, int.MaxValue));
        return cache.ChargeCodedPixels;
    }

    private static void CheckSize(int width, int height)
    {
        if ((long)width * height > MaxPixels)
            throw new PdfResourceLimitException($"The image is {width} x {height} pixels") { IsImageLimit = true };
    }

    /// <summary>
    /// Indicates whether an image declares many more pixels than its data holds. The missing samples are 0, so a few bytes
    /// can declare an image of <see cref="MaxPixels"/>: writing it again would take gigabytes for pixels that are not in the
    /// file (fuzz regression). A damaged image that is small, or that keeps a quarter of its data, is not concerned.
    /// </summary>
    private static bool LacksData(byte[] data, int width, int height, int bitsPerPixel)
    {
        var rowBytes = (((long)width * bitsPerPixel) + 7) / 8;
        return (long)width * height > MaxPixelsWithoutData && data.Length < rowBytes * height / 4;
    }

    /// <summary>
    /// Decodes the data of an image, still compressed when its last filter is an image filter. The errors of Imaging, which
    /// decodes the compressed images and masks and holds the pixels of all the images, are those of the content of the
    /// document, so that the callers (the redaction, the color conversion, <see cref="PdfImageOccurrence.Decode"/>) get the
    /// exceptions of the library (fuzz regression: the 3 bytes of a JPXDecode inline image escaped the redaction).
    /// </summary>
    private static DecodedImage? DecodeData(byte[] data, string? filter, PdfDictionary dictionary, PdfDictionary? resources, RenderCache cache, bool checkData, out bool lacksData)
    {
        try
        {
            if (filter is "DCTDecode" or "JPXDecode")
            {
                lacksData = false;
                return DecodeCompressed(data, dictionary, resources, cache, isJpx: filter == "JPXDecode");
            }

            return DecodeSamples(data, dictionary, resources, cache, checkData, out lacksData);
        }
        catch (UnsupportedImageFeatureException ex)
        {
            throw new UnsupportedPdfFeatureException($"The image or its mask uses a feature the library does not support: {ex.Message}", ex);
        }
        catch (ImageResourceLimitException ex)
        {
            throw new PdfResourceLimitException($"The image or its mask exceeds a limit: {ex.Message}", ex);
        }
        catch (ImageException ex)
        {
            throw new InvalidPdfContentException($"The data of the image or of its mask is not valid: {ex.Message}", ex);
        }
    }

    private static DecodedImage? DecodeCompressed(byte[] data, PdfDictionary dictionary, PdfDictionary? resources, RenderCache cache, bool isJpx)
    {
        var options = new ImageDecodeOptions
        {
            Configuration = cache.ContentImageConfiguration,
            CmykConversion = GetCmykConversion(dictionary, cache),
        };

        if (GetReducedOptions(data, options, cache) is { } reducedOptions)
        {
            options = reducedOptions;
        }

        if (DecodeCompressedSamples(data, dictionary, resources, cache, options, isJpx) is { } converted)
            return converted;

        // The image Imaging decodes is the image drawn: its pixels are not copied
        var image = Image.Load<Rgba32>(data, options);
        try
        {
            cache.Charge((long)image.Width * image.Height / 1024);
            ApplyEmbeddedOpacity(image, dictionary, isJpx);
            ApplyMasks(image, dictionary, cache, RemoveMatte(image, dictionary, resources, cache));
        }
        catch
        {
            image.Dispose();
            throw;
        }

        return Finish(image, dictionary, cache);
    }

    /// <summary>
    /// Gets the options that decode an image of more than <see cref="MaxPixels"/> at a lower resolution (<see cref="MaxReducedPixels"/>),
    /// or <see langword="null"/> when the image is decoded at its full resolution.
    /// </summary>
    private static ImageDecodeOptions? GetReducedOptions(byte[] data, ImageDecodeOptions options, RenderCache cache)
    {
        if (cache.ReducedImageConfiguration is not { } configuration)
            return null;

        var info = Image.Identify(data, new ImageIdentifyOptions { Configuration = configuration });
        var pixels = (long)info.Width * info.Height;
        if (pixels <= MaxPixels)
            return null;

        var denominator = 2;
        while ((long)Reduce(info.Width, denominator) * Reduce(info.Height, denominator) > MaxReducedPixels)
        {
            denominator *= 2;
        }

        // The whole file is read, even if fewer pixels are computed
        cache.Charge(pixels / 256);
        return new ImageDecodeOptions { Configuration = configuration, CmykConversion = options.CmykConversion, ScaleDenominator = denominator };
    }

    /// <summary>
    /// Decodes a compressed image as the same samples without compression (7.4.8, 7.4.9): the color space, the decode array
    /// and the color key mask of the image apply to them. The decode array is ignored for a JPEG 2000 image, whose colors
    /// are those of its data when it has no color space. The profile embedded in a JPEG file is not used: the color space of
    /// the image is the one of its dictionary.
    /// </summary>
    /// <remarks>
    /// The four components of a CMYK or YCCK JPEG file are the samples as they are stored, whatever the file says of them:
    /// Adobe applications store the inks inverted, and write a decode array that inverts them in the PDF files.
    /// </remarks>
    /// <returns>The image, or <see langword="null"/> when its samples are the gray or RGB colors to draw, or when they are inks that the decoder converts to the same colors (<see cref="GetCmykConversion"/>).</returns>
    private static DecodedImage? DecodeCompressedSamples(byte[] data, PdfDictionary dictionary, PdfDictionary? resources, RenderCache cache, ImageDecodeOptions options, bool isJpx)
    {
        // Imaging also reads the files of other formats that have a wrong filter: they are drawn as they are
        var info = Image.Identify(data, new ImageIdentifyOptions { Configuration = options.Configuration });
        if (info.Format != (isJpx ? ImageFormat.Jpeg2000 : ImageFormat.Jpeg))
            return null;

        var isCmyk = info.ColorModel is ImageColorModel.Cmyk or ImageColorModel.Ycck;
        if (isCmyk && isJpx)
            return null;

        var isStencil = dictionary.GetBoolean(PdfNames.ImageMask);
        if (isStencil && !isCmyk)
            return null;

        var isGray = info.ColorModel is ImageColorModel.Grayscale or ImageColorModel.GrayscaleAlpha;
        if (isJpx && !isGray && !isStencil && IsIndexed(dictionary, resources, cache) && Jpeg2000Boxes.GetCodestream(data) is { } codestream)
        {
            // The color space of the dictionary replaces the one of the file (7.4.9): the samples are the indexes of its
            // palette, without the palette of the file, which can be wrong
            var codestreamInfo = Image.Identify(codestream, new ImageIdentifyOptions { Configuration = options.Configuration });
            if (codestreamInfo.ColorModel is ImageColorModel.Grayscale or ImageColorModel.GrayscaleAlpha)
            {
                (data, info, isGray) = (codestream, codestreamInfo, true);
            }
        }

        var colorSpace = isCmyk ? RenderColorSpace.Cmyk : isGray ? RenderColorSpace.Gray : RenderColorSpace.Rgb;
        try
        {
            // The device color space of the samples when the color space is not one of theirs, or cannot be read
            if (!isStencil && dictionary.GetResolved(PdfNames.ColorSpace) is { } value && RenderColorSpace.Read(value, resources, cache) is var read && read.ComponentCount == colorSpace.ComponentCount)
            {
                colorSpace = read;
            }
        }
        catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException)
        {
        }

        // The samples are decoded to 8 bits, whatever their depth: the ones of fewer bits are scaled, and are still the
        // indexes of an indexed color space
        var components = colorSpace.ComponentCount;
        var decode = colorSpace.GetDefaultDecode(Math.Min(8, info.BitsPerComponent));
        var isMapped = false;
        if (!isJpx && !isStencil && RenderFunction.ReadNumbers(dictionary.Get<PdfArray>(PdfNames.Decode)) is { } array && array.Length >= components * 2 && array.All(double.IsFinite))
        {
            isMapped = !array.AsSpan(0, components * 2).SequenceEqual(decode);
            decode = array;
        }

        var colorKey = ReadColorKey(dictionary, components);
        if (!isCmyk && !isMapped && colorKey is null && colorSpace.KeepsSamples)
            return null;

        if (isCmyk && colorKey is null && decode is [1, 0, 1, 0, 1, 0, 1, 0] && GetMatte(dictionary, out _) is null && ConvertsInks(colorSpace, options.CmykConversion!, info.Metadata.IccProfile))
            return null;

        // A reduced image has averages of the samples, which are neither the indexes of colors nor the samples a color key masks
        if (options.ScaleDenominator > 1 && (colorKey is not null || colorSpace.IsIndexed))
            throw new PdfResourceLimitException($"The image is {info.Width} x {info.Height} pixels") { IsImageLimit = true };

        if ((long)Reduce(info.Width, options.ScaleDenominator) * Reduce(info.Height, options.ScaleDenominator) > Math.Min(MaxPixels, MaxSamples / components))
            throw new PdfResourceLimitException($"The image is {info.Width} x {info.Height} pixels") { IsImageLimit = true };

        if (colorKey is not null && info.BitsPerComponent != 8)
        {
            // The ranges are those of the samples of the file
            var scale = 255 / (Math.Pow(2, info.BitsPerComponent) - 1);
            for (var i = 0; i < colorKey.Length; i++)
            {
                colorKey[i] = Math.Round(colorKey[i] * scale, MidpointRounding.AwayFromZero);
            }
        }

        var samples = LoadSamples(data, dictionary, options, components, isJpx, out var width, out var height, out var opacity);
        return DecodeSamples(samples, dictionary, colorSpace, decode, width, height, bitsPerComponent: 8, cache, colorKey, opacity);
    }

    private static bool IsIndexed(PdfDictionary dictionary, PdfDictionary? resources, RenderCache cache)
    {
        try
        {
            return dictionary.GetResolved(PdfNames.ColorSpace) is { } value && RenderColorSpace.Read(value, resources, cache).IsIndexed;
        }
        catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException)
        {
            return false;
        }
    }

    /// <summary>
    /// Gets whether Imaging converts the inks of a JPEG file whose decode array inverts them, as Adobe applications write it,
    /// to the colors of a color space: it reads the inks inverted, and converts them faster, while it decodes them.
    /// </summary>
    private static bool ConvertsInks(RenderColorSpace colorSpace, CmykConversionOptions conversion, IccProfile? embeddedProfile)
    {
        if (colorSpace.SampleTransform is null || (colorSpace == RenderColorSpace.Cmyk) != (conversion == CmykConversionOptions.Default))
            return false;

        // Imaging uses the profile of the file first
        return embeddedProfile is null || embeddedProfile.Data.Equals(conversion.AssumedSourceProfile!.Data);
    }

    /// <summary>Loads the samples of a compressed image, with the opacity of its pixels when they are not opaque (a JPEG 2000 image, <see cref="ApplyEmbeddedOpacity"/>).</summary>
    private static byte[] LoadSamples(byte[] data, PdfDictionary dictionary, ImageDecodeOptions options, int components, bool isJpx, out int width, out int height, out byte[]? opacity)
    {
        opacity = null;
        if (!isJpx)
        {
            using Image jpeg = components switch
            {
                1 => Image.Load<Gray8>(data, options),
                4 => Image.Load<Cmyk32>(data, options),
                _ => Image.Load<Rgb24>(data, options),
            };
            (width, height) = (jpeg.Width, jpeg.Height);
            var result = new byte[width * height * components];
            jpeg.Frames[0].CopyPixelBytesTo(result);
            if (components == 4)
            {
                // Imaging gives amounts of ink, and reads the samples of all the files as Adobe applications store them
                CcittFaxFilter.Invert(result);
            }

            return result;
        }

        using var image = Image.Load<Rgba32>(data, options);
        ApplyEmbeddedOpacity(image, dictionary, isJpx);
        (width, height) = (image.Width, image.Height);
        var samples = new byte[width * height * components];
        var alpha = new byte[width * height];
        image.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                var offset = y * rows.Width;
                for (var x = 0; x < row.Length; x++)
                {
                    var pixel = row[x];
                    alpha[offset + x] = pixel.A;
                    if (components == 1)
                    {
                        samples[offset + x] = pixel.R;
                    }
                    else
                    {
                        var sample = 3 * (offset + x);
                        samples[sample] = pixel.R;
                        samples[sample + 1] = pixel.G;
                        samples[sample + 2] = pixel.B;
                    }
                }
            }
        });
        if (alpha.AsSpan().ContainsAnyExcept((byte)255))
        {
            opacity = alpha;
        }

        return samples;
    }

    /// <summary>
    /// Applies the opacity of a JPEG 2000 image (8.9.5): ignored, unless <c>/SMaskInData</c> is 1, or 2 for colors
    /// premultiplied by it, and the image has no <c>/SMask</c>, which replaces it.
    /// </summary>
    private static void ApplyEmbeddedOpacity(Image<Rgba32> image, PdfDictionary dictionary, bool isJpx)
    {
        var smaskInData = isJpx && dictionary.GetResolved(PdfNames.SMask) is null ? dictionary.GetInteger(PdfName.Create("SMaskInData"), 0) : 0;
        if (smaskInData is not (0 or 2))
            return;

        image.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                foreach (ref var pixel in rows.GetRowSpan(y))
                {
                    if (smaskInData is 0)
                    {
                        pixel.A = 255;
                    }
                    else if (pixel.A is > 0 and < 255)
                    {
                        pixel.R = Unpremultiply(pixel.R, pixel.A);
                        pixel.G = Unpremultiply(pixel.G, pixel.A);
                        pixel.B = Unpremultiply(pixel.B, pixel.A);
                    }
                }
            }
        });
    }

    private static byte Unpremultiply(byte value, byte alpha) => (byte)Math.Min(255, ((value * 255) + (alpha / 2)) / alpha);

    /// <summary>Gets the matte color of the soft mask of an image (11.6.5.3): the color its samples were premultiplied with, in the color space of the image.</summary>
    private static double[]? GetMatte(PdfDictionary dictionary, out PdfStream? softMask)
    {
        softMask = dictionary.GetResolved(PdfNames.SMask) as PdfStream;
        return RenderFunction.ReadNumbers(softMask?.Dictionary.Get<PdfArray>(PdfName.Create("Matte"))) is { Length: > 0 } matte && matte.All(double.IsFinite) ? matte : null;
    }

    /// <summary>
    /// Removes the matte color of the soft mask from the 8-bit colors of a compressed image, in sRGB: c = m + (c' - m) / alpha
    /// (11.6.5.3). Returns the alpha of the soft mask when it was decoded, <see langword="null"/> otherwise.
    /// </summary>
    private static byte[]? RemoveMatte(Image<Rgba32> image, PdfDictionary dictionary, PdfDictionary? resources, RenderCache cache)
    {
        if (GetMatte(dictionary, out var softMask) is not { } matte)
            return null;

        RgbColor color;
        try
        {
            if (dictionary.GetResolved(PdfNames.ColorSpace) is not { } colorSpaceObject || RenderColorSpace.Read(colorSpaceObject, resources, cache) is not { } colorSpace || colorSpace.ComponentCount != matte.Length)
                return null;

            color = colorSpace.ToRgb(matte);
        }
        catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException)
        {
            return null;
        }

        return RemoveMatte(image, softMask!, color, cache);
    }

    /// <summary>Removes a matte color, in sRGB, from the colors of an image; returns the alpha of the soft mask.</summary>
    private static byte[]? RemoveMatte(Image<Rgba32> image, PdfStream softMask, RgbColor color, RenderCache cache)
    {
        // The colors are computed at the resolution of the mask, as the alpha
        ScaleToMask(image, softMask, cache);
        if (DecodeMaskSamples(softMask, cache, image.Width, image.Height, stencil: false) is not { } alpha)
            return null;

        var (r, g, b) = (color.R * 255, color.G * 255, color.B * 255);
        image.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    var value = alpha[(y * rows.Width) + x];
                    if (value is 0 or 255)
                        continue;

                    var a = value / 255.0;
                    ref var pixel = ref row[x];
                    pixel.R = ToByte(r + ((pixel.R - r) / a));
                    pixel.G = ToByte(g + ((pixel.G - g) / a));
                    pixel.B = ToByte(b + ((pixel.B - b) / a));
                }
            }
        });
        return alpha;

        static byte ToByte(double value) => (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
    }

    private static DecodedImage? DecodeSamples(byte[] data, PdfDictionary dictionary, PdfDictionary? resources, RenderCache cache, bool checkData, out bool lacksData)
    {
        lacksData = false;
        var width = (int)Math.Clamp(dictionary.GetInteger(PdfNames.Width, 0), 0, int.MaxValue);
        var height = (int)Math.Clamp(dictionary.GetInteger(PdfNames.Height, 0), 0, int.MaxValue);
        if (width == 0 || height == 0)
            return null;

        CheckSize(width, height);
        var isStencil = dictionary.GetBoolean(PdfName.Create("ImageMask"));
        var bitsPerComponent = isStencil ? 1 : (int)dictionary.GetInteger(PdfNames.BitsPerComponent, 8);
        if (bitsPerComponent is not (1 or 2 or 4 or 8 or 16))
            throw new InvalidPdfContentException($"The image has {bitsPerComponent} bits per component");

        var interpolate = dictionary.GetBoolean(PdfName.Create("Interpolate"));
        if (isStencil)
        {
            lacksData = checkData && LacksData(data, width, height, bitsPerPixel: 1);
            if (lacksData)
                return null;

            // A stencil mask: with the default decode array, a sample of 0 marks the painted area (8.9.6.2)
            var decode = RenderFunction.ReadNumbers(dictionary.Get<PdfArray>(PdfNames.Decode));
            var paintedValue = decode is { Length: >= 2 } && decode[0] > decode[1] ? 1 : 0;
            var stencil = new Rgba32[width * height];
            var stride = (width + 7) / 8;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var index = (y * stride) + (x >> 3);
                    var bit = index < data.Length ? (data[index] >> (7 - (x & 7))) & 1 : 1 - paintedValue;
                    stencil[(y * width) + x] = bit == paintedValue ? new Rgba32(255, 255, 255, 255) : default;
                }
            }

            return new DecodedImage(Track(cache, Image.ImportPixelData<Rgba32>(stencil, width, height, configuration: cache.ContentImageConfiguration)), isStencil: true, interpolate);
        }

        var colorSpaceObject = dictionary.GetResolved(PdfNames.ColorSpace);
        var colorSpace = colorSpaceObject is null ? RenderColorSpace.Gray : RenderColorSpace.Read(colorSpaceObject, resources, cache);
        var components = colorSpace.ComponentCount;
        if (components == 0)
            return null;

        lacksData = checkData && LacksData(data, width, height, components * bitsPerComponent);
        if (lacksData)
            return null;

        var decodeArray = RenderFunction.ReadNumbers(dictionary.Get<PdfArray>(PdfNames.Decode));
        if (decodeArray is null || decodeArray.Length < components * 2)
        {
            decodeArray = colorSpace.GetDefaultDecode(bitsPerComponent);
        }

        return DecodeSamples(data, dictionary, colorSpace, decodeArray, width, height, bitsPerComponent, cache);
    }

    public static DecodedImage DecodeSamples(byte[] data, PdfDictionary dictionary, RenderColorSpace colorSpace, double[] decodeArray, int width, int height, int bitsPerComponent, RenderCache cache)
        => DecodeSamples(data, dictionary, colorSpace, decodeArray, width, height, bitsPerComponent, cache, ReadColorKey(dictionary, colorSpace.ComponentCount), opacity: null);

    private static DecodedImage DecodeSamples(byte[] data, PdfDictionary dictionary, RenderColorSpace colorSpace, double[] decodeArray, int width, int height, int bitsPerComponent, RenderCache cache, double[]? colorKey, byte[]? opacity)
    {
        // The samples are decoded row by row to the pixels of the image: an image of 8-bit samples does not need more
        // memory than its pixels
        var components = colorSpace.ComponentCount;
        var sampleCount = (long)width * height * components;
        if (sampleCount > MaxSamples)
            throw new PdfResourceLimitException($"The image has {sampleCount} samples") { IsImageLimit = true };

        cache.Charge(sampleCount / 256);
        var rowBytes = (((long)width * components * bitsPerComponent) + 7) / 8;
        var maxValue = (1 << bitsPerComponent) - 1;

        // The matte color of the soft mask: the samples were mixed with it, c' = m + alpha (c - m), and are restored
        // before they are converted (11.6.5.3)
        var matte = GetMatte(dictionary, out var softMask);

        // A soft mask of a higher resolution keeps it: the matte is removed from the colors scaled to the mask
        var matteAtMaskSize = matte is not null && (softMask!.Dictionary.GetInteger(PdfNames.Width, 0) > width || softMask.Dictionary.GetInteger(PdfNames.Height, 0) > height);
        var alpha = matte is not null && matte.Length == components && !matteAtMaskSize ? DecodeMaskSamples(softMask!, cache, width, height, stencil: false) : null;
        var image = new Image<Rgba32>(width, height, cache.ContentImageConfiguration);
        try
        {
            image.Frames[0].ProcessPixelRows(rows =>
            {
                if (bitsPerComponent <= 8 && components == 1 && alpha is null)
                {
                    // The colors: a lookup per sample value for the bit depths up to 8
                    var lookup = new Rgba32[maxValue + 1];
                    for (var value = 0; value <= maxValue; value++)
                    {
                        lookup[value] = ToPixel(colorSpace.ToRgb([Decode(value, maxValue, decodeArray[0], decodeArray[1])]));
                    }

                    for (var y = 0; y < height; y++)
                    {
                        var row = rows.GetRowSpan(y);
                        var rowStart = y * rowBytes;
                        for (var x = 0; x < width; x++)
                        {
                            var sample = ReadSample(data, rowStart, x, bitsPerComponent);
                            row[x] = lookup[sample];
                            if (colorKey is not null && sample >= colorKey[0] && sample <= colorKey[1])
                            {
                                row[x].A = 0;
                            }
                        }
                    }

                    return;
                }

                if (bitsPerComponent <= 8 && alpha is null && colorSpace == RenderColorSpace.Rgb)
                {
                    DecodeRgbSamples(rows, data, decodeArray, colorKey, rowBytes, bitsPerComponent, cache);
                    return;
                }

                if (bitsPerComponent <= 8 && alpha is null && components <= sizeof(ulong))
                {
                    DecodeColors(rows, data, colorSpace, decodeArray, colorKey, rowBytes, bitsPerComponent, cache);
                    return;
                }

                // A conversion per pixel otherwise, a few rows at a time
                const int RowsPerBatch = 16;
                var rowSamples = width * components;
                var batch = new double[rowSamples * RowsPerBatch];
                var batchRgb = new byte[width * 3 * RowsPerBatch];
                var keyed = colorKey is null ? null : new bool[width * RowsPerBatch];
                for (var y = 0; y < height; y += RowsPerBatch)
                {
                    var rowCount = Math.Min(RowsPerBatch, height - y);
                    var count = width * rowCount;
                    for (var r = 0; r < rowCount; r++)
                    {
                        var rowStart = (y + r) * rowBytes;
                        for (var i = 0; i < rowSamples; i++)
                        {
                            var component = i % components;
                            var sample = ReadSample(data, rowStart, i, bitsPerComponent);
                            var decoded = Decode(sample, maxValue, decodeArray[2 * component], decodeArray[(2 * component) + 1]);
                            if (alpha is not null && alpha[((y + r) * width) + (i / components)] is > 0 and var pixelAlpha)
                            {
                                decoded = matte![component] + ((decoded - matte[component]) * 255 / pixelAlpha);
                            }

                            batch[(r * rowSamples) + i] = decoded;
                            if (keyed is not null)
                            {
                                // A color key mask: the pixels whose samples are all in the ranges are not painted (8.9.6.4)
                                var pixel = (r * width) + (i / components);
                                var inRange = sample >= colorKey![2 * component] && sample <= colorKey[(2 * component) + 1];
                                keyed[pixel] = component == 0 ? inRange : keyed[pixel] && inRange;
                            }
                        }
                    }

                    colorSpace.ToRgb(batch.AsSpan(0, count * components), batchRgb.AsSpan(0, count * 3));
                    for (var r = 0; r < rowCount; r++)
                    {
                        var row = rows.GetRowSpan(y + r);
                        for (var x = 0; x < width; x++)
                        {
                            var i = (r * width) + x;
                            row[x] = new Rgba32(batchRgb[3 * i], batchRgb[(3 * i) + 1], batchRgb[(3 * i) + 2], keyed is not null && keyed[i] ? (byte)0 : (byte)255);
                        }
                    }

                    cache.Charge(count / 1024);
                }
            });

            if (opacity is not null)
            {
                ApplyAlpha(image, opacity);
            }

            ApplyMasks(image, dictionary, cache, matteAtMaskSize && matte!.Length == components ? RemoveMatte(image, softMask!, colorSpace.ToRgb(matte), cache) : alpha);
        }
        catch
        {
            image.Dispose();
            throw;
        }

        return Finish(image, dictionary, cache);
    }

    /// <summary>
    /// Decodes the samples of a DeviceRGB image of up to 8 bits per component: DeviceRGB keeps the decoded components, so
    /// a table per component maps a sample to its byte, and a table per component says whether a sample is in the range of
    /// the color key mask (0xFF) or not (0).
    /// </summary>
    private static void DecodeRgbSamples(PixelAccessor<Rgba32> rows, byte[] data, double[] decodeArray, double[]? colorKey, long rowBytes, int bitsPerComponent, RenderCache cache)
    {
        const int RowsPerBatch = 16;
        var width = rows.Width;
        var height = rows.Height;
        var maxValue = (1 << bitsPerComponent) - 1;
        var tableLength = maxValue + 1;
        var colors = new byte[3 * tableLength];
        var keys = new byte[3 * tableLength];
        for (var component = 0; component < 3; component++)
        {
            for (var sample = 0; sample <= maxValue; sample++)
            {
                var index = (component * tableLength) + sample;
                colors[index] = RenderColorSpace.ToByte(Decode(sample, maxValue, decodeArray[2 * component], decodeArray[(2 * component) + 1]));

                // A color key mask: the pixels whose samples are all in the ranges are not painted (8.9.6.4)
                if (colorKey is not null && sample >= colorKey[2 * component] && sample <= colorKey[(2 * component) + 1])
                {
                    keys[index] = 0xFF;
                }
            }
        }

        var red = colors.AsSpan(0, tableLength);
        var green = colors.AsSpan(tableLength, tableLength);
        var blue = colors.AsSpan(2 * tableLength, tableLength);
        var redKey = keys.AsSpan(0, tableLength);
        var greenKey = keys.AsSpan(tableLength, tableLength);
        var blueKey = keys.AsSpan(2 * tableLength, tableLength);
        for (var y = 0; y < height; y += RowsPerBatch)
        {
            var rowCount = Math.Min(RowsPerBatch, height - y);
            for (var r = 0; r < rowCount; r++)
            {
                var row = rows.GetRowSpan(y + r);
                var rowStart = (y + r) * rowBytes;
                if (rowStart + rowBytes > data.Length)
                {
                    // The data ends in the row: the missing samples are 0
                    for (var x = 0; x < width; x++)
                    {
                        var s0 = ReadSample(data, rowStart, 3 * x, bitsPerComponent);
                        var s1 = ReadSample(data, rowStart, (3 * x) + 1, bitsPerComponent);
                        var s2 = ReadSample(data, rowStart, (3 * x) + 2, bitsPerComponent);
                        row[x] = new Rgba32(red[s0], green[s1], blue[s2], (byte)~(redKey[s0] & greenKey[s1] & blueKey[s2]));
                    }
                }
                else if (bitsPerComponent == 8)
                {
                    var source = data.AsSpan((int)rowStart, 3 * width);
                    for (var x = 0; x < row.Length; x++)
                    {
                        var s0 = source[3 * x];
                        var s1 = source[(3 * x) + 1];
                        var s2 = source[(3 * x) + 2];
                        row[x] = new Rgba32(red[s0], green[s1], blue[s2], (byte)~(redKey[s0] & greenKey[s1] & blueKey[s2]));
                    }
                }
                else
                {
                    var source = data.AsSpan((int)rowStart, (int)rowBytes);
                    var bit = 0;
                    for (var x = 0; x < row.Length; x++)
                    {
                        var s0 = (source[bit >> 3] >> (8 - bitsPerComponent - (bit & 7))) & maxValue;
                        bit += bitsPerComponent;
                        var s1 = (source[bit >> 3] >> (8 - bitsPerComponent - (bit & 7))) & maxValue;
                        bit += bitsPerComponent;
                        var s2 = (source[bit >> 3] >> (8 - bitsPerComponent - (bit & 7))) & maxValue;
                        bit += bitsPerComponent;
                        row[x] = new Rgba32(red[s0], green[s1], blue[s2], (byte)~(redKey[s0] & greenKey[s1] & blueKey[s2]));
                    }
                }
            }

            cache.Charge(width * rowCount / 1024);
        }
    }

    /// <summary>
    /// Decodes the samples of an image of several components and of up to 8 bits per component, whatever its color space.
    /// Most images repeat their colors: each one gets a number, found again with a small table of the last colors, and is
    /// converted once for the pixels that have it.
    /// </summary>
    private static void DecodeColors(PixelAccessor<Rgba32> rows, byte[] data, RenderColorSpace colorSpace, double[] decodeArray, double[]? colorKey, long rowBytes, int bitsPerComponent, RenderCache cache)
    {
        const int RowsPerBatch = 16;
        const int TableBits = 12;
        const int TableLength = 1 << TableBits;
        var width = rows.Width;
        var height = rows.Height;
        var components = colorSpace.ComponentCount;
        var maxValue = (1 << bitsPerComponent) - 1;
        var transform = colorSpace.SampleTransform;

        // The decoded value of each sample of each component: a number, or a byte for the transform of an ICC profile
        var decoded = new double[components << 8];
        var decodedBytes = new byte[components << 8];
        for (var component = 0; component < components; component++)
        {
            for (var sample = 0; sample <= maxValue; sample++)
            {
                var value = Decode(sample, maxValue, decodeArray[2 * component], decodeArray[(2 * component) + 1]);
                decoded[(component << 8) + sample] = value;
                decodedBytes[(component << 8) + sample] = RenderColorSpace.ToByte(value);
            }
        }

        // The colors: their components until they are converted, then their pixels. A batch of rows whose colors could
        // exceed the capacity starts again without color
        var pixelsPerBatch = width * Math.Min(RowsPerBatch, height);
        var capacity = pixelsPerBatch + (int)Math.Min(pixelsPerBatch, ((long)width * height) - pixelsPerBatch);
        var colors = new Rgba32[capacity];
        var colorCount = 0;
        var pending = transform is null ? new double[pixelsPerBatch * components] : [];
        var pendingBytes = transform is null ? [] : new byte[pixelsPerBatch * components];
        var pendingRgb = new byte[pixelsPerBatch * 3];

        // The number of a color is stored with 1 added: 0 is an empty entry
        var tableKeys = new ulong[TableLength];
        var tableColors = new int[TableLength];
        var pixels = new int[pixelsPerBatch];
        var samples = new byte[width * components];
        for (var y = 0; y < height; y += RowsPerBatch)
        {
            var rowCount = Math.Min(RowsPerBatch, height - y);
            if (colorCount + (width * rowCount) > capacity)
            {
                colorCount = 0;
                Array.Clear(tableColors);
            }

            var firstColor = colorCount;
            var lastKey = 0UL;
            var lastColor = -1;
            for (var r = 0; r < rowCount; r++)
            {
                var row = ReadRow(data, (y + r) * rowBytes, samples, bitsPerComponent);
                var rowPixels = pixels.AsSpan(r * width, width);
                for (int x = 0, position = 0; x < rowPixels.Length; x++, position += components)
                {
                    var pixelSamples = row.Slice(position, components);
                    var key = 0UL;
                    foreach (var sample in pixelSamples)
                    {
                        key = (key << 8) | sample;
                    }

                    if (key != lastKey || lastColor < 0)
                    {
                        var index = (int)((key * 0x9E3779B97F4A7C15UL) >> (64 - TableBits));
                        lastKey = key;
                        lastColor = tableColors[index] - 1;
                        if (lastColor < 0 || tableKeys[index] != key)
                        {
                            lastColor = colorCount++;
                            tableKeys[index] = key;
                            tableColors[index] = lastColor + 1;
                            AddColor(pixelSamples, lastColor, (lastColor - firstColor) * components);
                        }
                    }

                    rowPixels[x] = lastColor;
                }
            }

            var newColors = colors.AsSpan(firstColor, colorCount - firstColor);
            var rgb = pendingRgb.AsSpan(0, newColors.Length * 3);
            if (transform is null)
            {
                colorSpace.ToRgb(pending.AsSpan(0, newColors.Length * components), rgb);
            }
            else if (newColors.Length > 0)
            {
                transform.Convert(pendingBytes.AsSpan(0, newColors.Length * components), rgb);
            }

            for (var i = 0; i < newColors.Length; i++)
            {
                newColors[i] = new Rgba32(rgb[3 * i], rgb[(3 * i) + 1], rgb[(3 * i) + 2], newColors[i].A);
            }

            for (var r = 0; r < rowCount; r++)
            {
                var row = rows.GetRowSpan(y + r);
                var rowPixels = pixels.AsSpan(r * width, row.Length);
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = colors[rowPixels[x]];
                }
            }

            cache.Charge(width * rowCount / 1024);
        }

        void AddColor(ReadOnlySpan<byte> pixelSamples, int color, int position)
        {
            // A color key mask: the pixels whose samples are all in the ranges are not painted (8.9.6.4)
            var isKeyed = colorKey is not null;
            for (var component = 0; component < pixelSamples.Length; component++)
            {
                var sample = pixelSamples[component];
                if (transform is null)
                {
                    pending[position + component] = decoded[(component << 8) + sample];
                }
                else
                {
                    pendingBytes[position + component] = decodedBytes[(component << 8) + sample];
                }

                isKeyed = isKeyed && sample >= colorKey![2 * component] && sample <= colorKey[(2 * component) + 1];
            }

            colors[color].A = isKeyed ? (byte)0 : (byte)255;
        }
    }

    /// <summary>Gets the samples of a row, one per byte: the bytes of the data when they are those, else the samples unpacked in a buffer.</summary>
    private static ReadOnlySpan<byte> ReadRow(byte[] data, long rowStart, byte[] buffer, int bitsPerComponent)
    {
        if (bitsPerComponent == 8 && rowStart + buffer.Length <= data.Length)
            return data.AsSpan((int)rowStart, buffer.Length);

        for (var i = 0; i < buffer.Length; i++)
        {
            buffer[i] = (byte)ReadSample(data, rowStart, i, bitsPerComponent);
        }

        return buffer;
    }

    /// <summary>
    /// Reads the ranges of a color key mask (8.9.6.4), once for the pixels of the image; <see langword="null"/> when the
    /// image has none, or a soft mask or an explicit mask, which replace it.
    /// </summary>
    private static double[]? ReadColorKey(PdfDictionary dictionary, int components)
    {
        if (dictionary.GetResolved(PdfNames.SMask) is PdfStream || dictionary.GetResolved(PdfNames.Mask) is PdfStream)
            return null;

        if (dictionary.Get<PdfArray>(PdfNames.Mask) is not { } colorKey || colorKey.Count < components * 2)
            return null;

        var ranges = new double[components * 2];
        for (var i = 0; i < ranges.Length; i++)
        {
            ranges[i] = colorKey.GetNumber(i);
        }

        return ranges;
    }

    /// <summary>
    /// The conversion of the inks of a CMYK image to sRGB by Imaging: a JPEG 2000 image, which it loads only with one, or a
    /// JPEG image with inverted inks (<see cref="ConvertsInks"/>). The profile embedded in the file is used first; the CMYK
    /// profile of an ICCBased color space of the image (8.6.5.5) is used when the file has none, and the CMYK profile of
    /// DeviceCMYK otherwise.
    /// </summary>
    private static CmykConversionOptions GetCmykConversion(PdfDictionary dictionary, RenderCache cache)
    {
        if (dictionary.GetResolved(PdfNames.ColorSpace) is PdfArray { Count: > 1 } array && array.GetResolved(0) is PdfName { Value: "ICCBased" } && array.GetResolved(1) is PdfStream stream && stream.Dictionary.GetInteger(PdfNames.N, 0) == 4)
        {
            try
            {
                if (cache.GetIccProfile(stream) is { ColorSpace: IccProfileColorSpace.Cmyk } profile)
                    return new CmykConversionOptions { AssumedSourceProfile = profile };
            }
            catch (Exception ex) when (ex is InvalidImageContentException or UnsupportedImageFeatureException or ArgumentException)
            {
            }
        }

        return CmykConversionOptions.Default;
    }

    /// <summary>
    /// Scales an image to its mask when the mask has a higher resolution (8.9.6.3): the mask keeps its resolution. Mixed
    /// raster content paints the colors of the text at a low resolution through a sharp mask of the text.
    /// </summary>
    private static void ScaleToMask(Image<Rgba32> image, PdfStream mask, RenderCache cache)
    {
        var maskWidth = (int)Math.Clamp(mask.Dictionary.GetInteger(PdfNames.Width, 0), 0, int.MaxValue);
        var maskHeight = (int)Math.Clamp(mask.Dictionary.GetInteger(PdfNames.Height, 0), 0, int.MaxValue);
        var reduction = GetMaskReduction(maskWidth, maskHeight);
        (maskWidth, maskHeight) = (Reduce(maskWidth, reduction), Reduce(maskHeight, reduction));
        var width = Math.Max(image.Width, maskWidth);
        var height = Math.Max(image.Height, maskHeight);
        if ((width != image.Width || height != image.Height) && (long)width * height <= MaxPixels)
        {
            cache.Charge((long)width * height / 1024);
            image.Resize(new ResizeOptions(width, height) { Mode = ResizeMode.Stretch });
        }
    }

    /// <summary>
    /// Gets how many times the sides of a mask are divided to have at most <see cref="MaxPixels"/>: 1 for a mask that is
    /// not larger. A mask that cannot be read must not be ignored, as its image would hide what is under it.
    /// </summary>
    private static int GetMaskReduction(int width, int height)
    {
        if ((long)width * height > MaxMaskPixels)
            throw new PdfResourceLimitException($"The mask is {width} x {height} pixels") { IsImageLimit = true };

        var reduction = 1;
        while ((long)Reduce(width, reduction) * Reduce(height, reduction) > MaxPixels)
        {
            reduction++;
        }

        return reduction;
    }

    private static int Reduce(int length, int reduction) => (int)(((long)length + reduction - 1) / reduction);

    /// <summary>Applies the soft mask or the explicit mask of an image (8.9.6) to the alpha of its pixels; the alpha of the soft mask when it was decoded already.</summary>
    private static void ApplyMasks(Image<Rgba32> image, PdfDictionary dictionary, RenderCache cache, byte[]? softMaskAlpha)
    {
        byte[]? alpha;
        if (softMaskAlpha is not null)
        {
            alpha = softMaskAlpha;
        }
        else
        {
            var stencil = false;
            var mask = dictionary.GetResolved(PdfNames.SMask) as PdfStream;
            if (mask is null && dictionary.GetResolved(PdfNames.Mask) is PdfStream explicitMask)
            {
                mask = explicitMask;
                stencil = true;
            }

            if (mask is null)
                return;

            ScaleToMask(image, mask, cache);
            alpha = DecodeMaskSamples(mask, cache, image.Width, image.Height, stencil);
        }

        if (alpha is not null)
        {
            ApplyAlpha(image, alpha);
        }
    }

    private static void ApplyAlpha(Image<Rgba32> image, byte[] alpha)
    {
        image.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                var offset = y * rows.Width;
                for (var x = 0; x < row.Length; x++)
                {
                    row[x].A = (byte)((row[x].A * alpha[offset + x]) / 255);
                }
            }
        });
    }

    private static DecodedImage Finish(Image<Rgba32> image, PdfDictionary dictionary, RenderCache cache)
    {
        var interpolate = dictionary.GetBoolean(PdfName.Create("Interpolate"));
        return new DecodedImage(Track(cache, image), isStencil: false, interpolate);
    }

    /// <summary>Decodes a soft mask (its gray values) or an explicit mask (a stencil: 0 shows the image) to alpha values at the size of the image.</summary>
    public static byte[]? DecodeMaskSamples(PdfStream mask, RenderCache cache, int width, int height, bool stencil)
    {
        var dictionary = mask.Dictionary;
        var maskWidth = (int)Math.Clamp(dictionary.GetInteger(PdfNames.Width, 0), 0, int.MaxValue);
        var maskHeight = (int)Math.Clamp(dictionary.GetInteger(PdfNames.Height, 0), 0, int.MaxValue);
        if (maskWidth == 0 || maskHeight == 0)
            return null;

        var reduction = GetMaskReduction(maskWidth, maskHeight);

        byte[] values;
        var decode = RenderFunction.ReadNumbers(dictionary.Get<PdfArray>(PdfNames.Decode));
        var low = decode is { Length: >= 2 } ? decode[0] : 0;
        var high = decode is { Length: >= 2 } ? decode[1] : 1;
        var filters = PdfFilterPipeline.GetFilterNames(dictionary);
        if (filters.Count > 0 && filters[^1].Value is "DCTDecode" or "JPXDecode")
        {
            var data = PdfFilterPipeline.Decode(mask, stopBeforeImageFilters: true, out _);
            using var image = Image.Load<Gray8>(data, new ImageDecodeOptions { Configuration = cache.ContentImageConfiguration });
            maskWidth = image.Width;
            maskHeight = image.Height;
            var gray = new Gray8[maskWidth * maskHeight];
            image.Frames[0].CopyPixelDataTo(gray);

            // The decode array maps the values of a JPEG soft mask; it is ignored for JPEG 2000 data (7.4.9)
            var table = new byte[256];
            var decoded = !stencil && filters[^1].Value is "DCTDecode" && (low, high) is not (0, 1);
            for (var value = 0; value < table.Length; value++)
            {
                table[value] = decoded ? RenderColorSpace.ToByte(Decode(value, 255, low, high)) : (byte)value;
            }

            values = new byte[gray.Length];
            for (var i = 0; i < gray.Length; i++)
            {
                values[i] = table[gray[i].Value];
            }
        }
        else
        {
            var data = PdfFilterPipeline.Decode(mask, cache.ChargeCodedPixels);
            var bitsPerComponent = stencil ? 1 : (int)dictionary.GetInteger(PdfNames.BitsPerComponent, 8);
            if (bitsPerComponent is not (1 or 2 or 4 or 8 or 16))
                return null;

            var maxValue = (1 << bitsPerComponent) - 1;
            var rowBytes = (((long)maskWidth * bitsPerComponent) + 7) / 8;

            // The alpha of every sample value, computed once up to 8 bits per component
            var table = bitsPerComponent <= 8 ? new byte[maxValue + 1] : null;
            if (table is not null)
            {
                for (var sample = 0; sample <= maxValue; sample++)
                {
                    table[sample] = ToMaskValue(sample, maxValue, low, high, stencil);
                }
            }

            if (reduction > 1)
            {
                cache.Charge((long)maskWidth * maskHeight / 256);
                values = ReduceMask(maskWidth, maskHeight, reduction, (x, y) => ReadValue(x, y));
                (maskWidth, maskHeight) = (Reduce(maskWidth, reduction), Reduce(maskHeight, reduction));
            }
            else
            {
                values = new byte[maskWidth * maskHeight];
                for (var y = 0; y < maskHeight; y++)
                {
                    for (var x = 0; x < maskWidth; x++)
                    {
                        values[(y * maskWidth) + x] = ReadValue(x, y);
                    }
                }
            }

            byte ReadValue(int x, int y)
            {
                var sample = ReadSample(data, y * rowBytes, x, bitsPerComponent);
                return table is not null ? table[sample] : ToMaskValue(sample, maxValue, low, high, stencil);
            }
        }

        if (maskWidth == width && maskHeight == height)
            return values;

        // A mask of another size covers the same unit square: it is sampled at the centers of the pixels of the image
        var result = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var maskY = Math.Min(maskHeight - 1, (int)(((y + 0.5) * maskHeight) / height));
            for (var x = 0; x < width; x++)
            {
                var maskX = Math.Min(maskWidth - 1, (int)(((x + 0.5) * maskWidth) / width));
                result[(y * width) + x] = values[(maskY * maskWidth) + maskX];
            }
        }

        cache.Charge((long)width * height / 1024);
        return result;

        // An explicit mask paints where its decoded sample is 0
        static byte ToMaskValue(int sample, int maxValue, double low, double high, bool stencil)
        {
            var value = Decode(sample, maxValue, low, high);
            return stencil ? (value < 0.5 ? (byte)255 : (byte)0) : RenderColorSpace.ToByte(value);
        }
    }

    /// <summary>Reads the values of a mask larger than <see cref="MaxPixels"/> as the averages of squares of them.</summary>
    private static byte[] ReduceMask(int width, int height, int reduction, Func<int, int, byte> readValue)
    {
        var reducedWidth = Reduce(width, reduction);
        var result = new byte[reducedWidth * Reduce(height, reduction)];
        var sums = new int[reducedWidth];
        for (var top = 0; top < height; top += reduction)
        {
            sums.AsSpan().Clear();
            var bottom = Math.Min(height, top + reduction);
            for (var y = top; y < bottom; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    sums[x / reduction] += readValue(x, y);
                }
            }

            var row = result.AsSpan(top / reduction * reducedWidth, reducedWidth);
            for (var x = 0; x < row.Length; x++)
            {
                // The squares at the right and at the bottom can be cut
                var count = (Math.Min(width, (x + 1) * reduction) - (x * reduction)) * (bottom - top);
                row[x] = (byte)((sums[x] + (count / 2)) / count);
            }
        }

        return result;
    }

    private static int ReadSample(byte[] data, long rowStart, int index, int bitsPerComponent)
    {
        switch (bitsPerComponent)
        {
            case 8:
                {
                    var position = rowStart + index;
                    return position < data.Length ? data[position] : 0;
                }

            case 16:
                {
                    var position = rowStart + (2L * index);
                    return position + 1 < data.Length ? (data[position] << 8) | data[position + 1] : 0;
                }

            default:
                {
                    var bit = (long)index * bitsPerComponent;
                    var position = rowStart + (bit >> 3);
                    if (position >= data.Length)
                        return 0;

                    var shift = 8 - bitsPerComponent - (int)(bit & 7);
                    return (data[position] >> shift) & ((1 << bitsPerComponent) - 1);
                }
        }
    }

    private static double Decode(int sample, int maxValue, double low, double high) => low + (sample * (high - low) / maxValue);

    private static Rgba32 ToPixel(RgbColor color) => new(RenderColorSpace.ToByte(color.R), RenderColorSpace.ToByte(color.G), RenderColorSpace.ToByte(color.B), 255);

    private static Image<Rgba32> Track(RenderCache cache, Image<Rgba32> image) => cache.Track(image);
}
