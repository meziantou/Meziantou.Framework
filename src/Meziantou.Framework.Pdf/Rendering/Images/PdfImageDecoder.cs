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
        lacksData = false;
        var dictionary = stream.Dictionary;
        var filters = PdfFilterPipeline.GetFilterNames(dictionary);
        var last = filters.Count > 0 ? filters[^1].Value : null;
        byte[] data;
        if (last is "DCTDecode" or "JPXDecode")
        {
            // The compressed image: decoded by Imaging, with its own color management
            data = PdfFilterPipeline.Decode(stream, stopBeforeImageFilters: true, out _);
            return DecodeCompressed(data, dictionary, resources, cache, isJpx: last == "JPXDecode");
        }

        data = stream.GetDecodedData();
        return DecodeSamples(data, dictionary, resources, cache, checkData, out lacksData);
    }

    public static DecodedImage? DecodeInline(PdfDictionary inline, ReadOnlyMemory<byte> encoded, PdfDictionary? resources, PdfDecodeLimits limits, RenderCache cache) => DecodeInline(inline, encoded, resources, limits, cache, checkData: false, out _);

    /// <summary>Decodes an inline image, as <see cref="Decode(PdfStream, PdfDictionary?, RenderCache, bool, out bool)"/>.</summary>
    public static DecodedImage? DecodeInline(PdfDictionary inline, ReadOnlyMemory<byte> encoded, PdfDictionary? resources, PdfDecodeLimits limits, RenderCache cache, bool checkData, out bool lacksData)
    {
        lacksData = false;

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
        var data = PdfFilterPipeline.Decode(encoded, dictionary, limits, stopBeforeImage, out _);
        if (stopBeforeImage)
            return DecodeCompressed(data, dictionary, resources, cache, isJpx: last == "JPXDecode");

        return DecodeSamples(data, dictionary, resources, cache, checkData, out lacksData);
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
    /// Decodes a JPEG or JPEG 2000 image with Imaging: the errors of Imaging are those of the content of the document, so
    /// that the callers (the redaction, the color conversion, <see cref="PdfImageOccurrence.Decode"/>) get the exceptions of
    /// the library (fuzz regression: the 3 bytes of a JPXDecode inline image escaped the redaction).
    /// </summary>
    private static DecodedImage? DecodeCompressed(byte[] data, PdfDictionary dictionary, PdfDictionary? resources, RenderCache cache, bool isJpx)
    {
        var filter = isJpx ? "JPXDecode" : "DCTDecode";
        try
        {
            return DecodeCompressedCore(data, dictionary, resources, cache, isJpx);
        }
        catch (UnsupportedImageFeatureException ex)
        {
            throw new UnsupportedPdfFeatureException($"The {filter} image uses a feature the library does not support: {ex.Message}", ex);
        }
        catch (ImageResourceLimitException ex)
        {
            throw new PdfResourceLimitException($"The {filter} image exceeds a limit: {ex.Message}", ex);
        }
        catch (ImageException ex)
        {
            throw new InvalidPdfContentException($"The {filter} data is not a valid image: {ex.Message}", ex);
        }
    }

    private static DecodedImage? DecodeCompressedCore(byte[] data, PdfDictionary dictionary, PdfDictionary? resources, RenderCache cache, bool isJpx)
    {
        var options = new ImageDecodeOptions
        {
            Configuration = cache.Options.Configuration ?? ImageConfiguration.Default,
            CmykConversion = GetCmykConversion(dictionary),
        };

        if (!isJpx && DecodeMappedSamples(data, dictionary, resources, cache, options) is { } mapped)
            return mapped;

        // The image Imaging decodes is the image drawn: its pixels are not copied
        var image = Image.Load<Rgba32>(data, options);
        try
        {
            cache.Charge(image.Width * image.Height / 1024);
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
    /// Decodes a gray or RGB JPEG image whose decode array is not the default one (8.9.5.2): the array maps its samples,
    /// which are then converted from its color space. The array is ignored for a JPEG 2000 image (7.4.9), and the array of a
    /// CMYK image tells how its inks are stored (<see cref="GetCmykConversion"/>).
    /// </summary>
    /// <returns>The image, or <see langword="null"/> when its samples are not mapped.</returns>
    private static DecodedImage? DecodeMappedSamples(byte[] data, PdfDictionary dictionary, PdfDictionary? resources, RenderCache cache, ImageDecodeOptions options)
    {
        if (RenderFunction.ReadNumbers(dictionary.Get<PdfArray>(PdfNames.Decode)) is not { } decode || dictionary.GetBoolean(PdfNames.ImageMask) || !decode.All(double.IsFinite))
            return null;

        var info = Image.Identify(data);
        if (info.ColorModel is ImageColorModel.Cmyk or ImageColorModel.Ycck)
            return null;

        var isGray = info.ColorModel is ImageColorModel.Grayscale;
        var colorSpace = isGray ? RenderColorSpace.Gray : RenderColorSpace.Rgb;
        try
        {
            // The device color space of the samples when the color space is not one of theirs, or cannot be read
            if (dictionary.GetResolved(PdfNames.ColorSpace) is { } value && RenderColorSpace.Read(value, resources, cache) is var read && read.ComponentCount == colorSpace.ComponentCount)
            {
                colorSpace = read;
            }
        }
        catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException)
        {
        }

        var components = colorSpace.ComponentCount;
        if (decode.Length < components * 2 || decode.AsSpan(0, components * 2).SequenceEqual(colorSpace.GetDefaultDecode(8)))
            return null;

        if ((long)info.Width * info.Height > MaxPixels)
            throw new PdfResourceLimitException($"The image is {info.Width} x {info.Height} pixels");

        using Image image = isGray ? Image.Load<Gray8>(data, options) : Image.Load<Rgb24>(data, options);
        var samples = new byte[image.Width * image.Height * components];
        image.Frames[0].CopyPixelBytesTo(samples);
        return DecodeSamples(samples, dictionary, colorSpace, decode, image.Width, image.Height, bitsPerComponent: 8, cache);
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

        if ((long)width * height > MaxPixels)
            throw new PdfResourceLimitException($"The image is {width} x {height} pixels");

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

            return new DecodedImage(Track(cache, Image.ImportPixelData<Rgba32>(stencil, width, height, configuration: cache.Options.Configuration)), isStencil: true, interpolate);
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
    {
        // The samples are decoded row by row to the pixels of the image: an image of 8-bit samples does not need more
        // memory than its pixels
        var components = colorSpace.ComponentCount;
        var sampleCount = (long)width * height * components;
        if (sampleCount > MaxSamples)
            throw new PdfResourceLimitException($"The image has {sampleCount} samples");

        cache.Charge(sampleCount / 256);
        var rowBytes = (((long)width * components * bitsPerComponent) + 7) / 8;
        var maxValue = (1 << bitsPerComponent) - 1;
        var colorKey = ReadColorKey(dictionary, components);

        // The matte color of the soft mask: the samples were mixed with it, c' = m + alpha (c - m), and are restored
        // before they are converted (11.6.5.3)
        var matte = GetMatte(dictionary, out var softMask);

        // A soft mask of a higher resolution keeps it: the matte is removed from the colors scaled to the mask
        var matteAtMaskSize = matte is not null && (softMask!.Dictionary.GetInteger(PdfNames.Width, 0) > width || softMask.Dictionary.GetInteger(PdfNames.Height, 0) > height);
        var alpha = matte is not null && matte.Length == components && !matteAtMaskSize ? DecodeMaskSamples(softMask!, cache, width, height, stencil: false) : null;
        Image<Rgba32> image;
        try
        {
            image = new Image<Rgba32>(width, height, cache.Options.Configuration);
        }
        catch (ImageResourceLimitException ex)
        {
            // The limits of the image configuration (a side of at most 32768 pixels by default) are lower than the number of samples
            throw new PdfResourceLimitException($"The image is {width} x {height} pixels: {ex.Message}", ex);
        }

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
    /// The conversion of the inks of a CMYK or YCCK image to sRGB: Imaging loads them only with one. Imaging reads the
    /// samples as Adobe applications write them (255 is no ink), which is what the inverted decode array of these images
    /// says (Adobe Technical Note #5116). The profile embedded in the file is used first; the CMYK profile of an ICCBased
    /// color space of the image (8.6.5.5) is used when the file has none, and the CMYK profile of DeviceCMYK otherwise.
    /// </summary>
    private static CmykConversionOptions GetCmykConversion(PdfDictionary dictionary)
    {
        if (dictionary.GetResolved(PdfNames.ColorSpace) is PdfArray { Count: > 1 } array && array.GetResolved(0) is PdfName { Value: "ICCBased" } && array.GetResolved(1) is PdfStream stream && stream.Dictionary.GetInteger(PdfNames.N, 0) == 4)
        {
            try
            {
                var profile = new IccProfile(new MetadataBlob(stream.GetDecodedData()));
                if (profile.ColorSpace == IccProfileColorSpace.Cmyk)
                    return new CmykConversionOptions { AssumedSourceProfile = profile };
            }
            catch (Exception ex) when (ex is InvalidImageContentException or UnsupportedImageFeatureException or InvalidPdfContentException or ArgumentException)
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
        var width = Math.Max(image.Width, maskWidth);
        var height = Math.Max(image.Height, maskHeight);
        if ((width != image.Width || height != image.Height) && (long)width * height <= MaxPixels)
        {
            cache.Charge((long)width * height / 1024);
            image.Resize(new ResizeOptions(width, height) { Mode = ResizeMode.Stretch });
        }
    }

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

        if (alpha is null)
            return;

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
        if (maskWidth == 0 || maskHeight == 0 || (long)maskWidth * maskHeight > MaxPixels)
            return null;

        byte[] values;
        var decode = RenderFunction.ReadNumbers(dictionary.Get<PdfArray>(PdfNames.Decode));
        var low = decode is { Length: >= 2 } ? decode[0] : 0;
        var high = decode is { Length: >= 2 } ? decode[1] : 1;
        var filters = PdfFilterPipeline.GetFilterNames(dictionary);
        if (filters.Count > 0 && filters[^1].Value is "DCTDecode" or "JPXDecode")
        {
            var data = PdfFilterPipeline.Decode(mask, stopBeforeImageFilters: true, out _);
            using var image = Image.Load<Gray8>(data, new ImageDecodeOptions { Configuration = cache.Options.Configuration ?? ImageConfiguration.Default });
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
            var data = mask.GetDecodedData();
            var bitsPerComponent = stencil ? 1 : (int)dictionary.GetInteger(PdfNames.BitsPerComponent, 8);
            if (bitsPerComponent is not (1 or 2 or 4 or 8 or 16))
                return null;

            var maxValue = (1 << bitsPerComponent) - 1;
            var rowBytes = (((long)maskWidth * bitsPerComponent) + 7) / 8;
            values = new byte[maskWidth * maskHeight];

            // The alpha of every sample value, computed once up to 8 bits per component
            var table = bitsPerComponent <= 8 ? new byte[maxValue + 1] : null;
            if (table is not null)
            {
                for (var sample = 0; sample <= maxValue; sample++)
                {
                    table[sample] = ToMaskValue(sample, maxValue, low, high, stencil);
                }
            }

            for (var y = 0; y < maskHeight; y++)
            {
                for (var x = 0; x < maskWidth; x++)
                {
                    var sample = ReadSample(data, y * rowBytes, x, bitsPerComponent);
                    values[(y * maskWidth) + x] = table is not null ? table[sample] : ToMaskValue(sample, maxValue, low, high, stencil);
                }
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
