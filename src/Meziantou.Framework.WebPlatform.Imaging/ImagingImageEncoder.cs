using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Imaging;

/// <summary>
/// Encodes the bitmaps as JPEG and WebP image files with the codecs of Meziantou.Framework.Imaging
/// (https://html.spec.whatwg.org/multipage/canvas.html#a-serialisation-of-the-bitmap-as-a-file). The PNG files are encoded by
/// the core library.
/// </summary>
internal static class ImagingImageEncoder
{
    /// <summary>The default quality of the JPEG images of the browsers.</summary>
    private const double DefaultJpegQuality = 0.92;

    /// <summary>The default quality of the WebP images of the browsers.</summary>
    private const double DefaultWebPQuality = 0.8;

    /// <summary>Encodes pixels (RGBA, not premultiplied) as an image file, tagged with the Display P3 profile when they are Display P3.</summary>
    /// <param name="width">The width in pixels (at least 1).</param>
    /// <param name="height">The height in pixels (at least 1).</param>
    /// <param name="pixels">The pixels: 4 bytes per pixel, row by row.</param>
    /// <param name="mimeType">The MIME type of the image file (lowercase).</param>
    /// <param name="quality">The quality from 0 to 1 of a lossy format, or null (or a value out of the range) for the default quality.</param>
    /// <param name="colorSpace">The color space of the pixels.</param>
    /// <returns>
    /// The bytes of the file, or null when the type is not <c>image/jpeg</c> or <c>image/webp</c>, or when the format cannot
    /// store the image (it is larger than the largest image of the format): the image is then encoded as PNG.
    /// </returns>
    public static byte[]? Encode(int width, int height, ReadOnlySpan<byte> pixels, string mimeType, double? quality, RenderingColorSpace colorSpace = RenderingColorSpace.Srgb)
    {
        ImageEncoder encoder;
        switch (mimeType)
        {
            case "image/jpeg":
                // The JPEG images have no alpha channel: the pixels are composited over opaque black. The chroma is subsampled
                // (4:2:0), as by the browsers.
                encoder = new JpegEncoder
                {
                    Quality = ToJpegQuality(quality),
                    ChromaSubsampling = JpegChromaSubsampling.Ratio420,
                    BackgroundColor = new Rgba64(0, 0, 0, ushort.MaxValue),
                };
                break;

            case "image/webp":
                encoder = CreateWebPEncoder(quality);
                break;

            default:
                return null;
        }

        try
        {
            using var image = Image.ImportPixelBytes<Rgba32>(pixels, width, height, width * 4, ImagingImageDecoder.Configuration);
            if (colorSpace == RenderingColorSpace.DisplayP3)
            {
                image.Metadata.IccProfile = IccProfile.DisplayP3;
            }
            using var stream = new MemoryStream();
            image.Save(stream, encoder);
            return stream.ToArray();
        }
        catch (ImageException)
        {
            // The format cannot store an image of this size (65,535 pixels per side for JPEG, 16,383 for WebP)
            return null;
        }
    }

    /// <summary>
    /// Encodes pixels that have colors brighter than the white of the standard dynamic range as a high dynamic range image
    /// file: a JPEG image whose colors are clipped to the standard dynamic range with the gain map that restores the
    /// highlights (Ultra HDR, ISO 21496-1), or a WebP image of PQ samples, which the <c>cicp</c> tag of its ICC
    /// profile describes.
    /// </summary>
    /// <param name="width">The width in pixels (at least 1).</param>
    /// <param name="height">The height in pixels (at least 1).</param>
    /// <param name="pixels">The pixels: 4 half floats per pixel (RGBA, not premultiplied), row by row.</param>
    /// <param name="mimeType">The MIME type of the image file (lowercase).</param>
    /// <param name="quality">The quality from 0 to 1 of a lossy format, or null (or a value out of the range) for the default quality.</param>
    /// <param name="colorSpace">The color space of the pixels.</param>
    /// <returns>The bytes of the file, or null when the type is not <c>image/jpeg</c> or <c>image/webp</c>, or when the format cannot store the image.</returns>
    public static byte[]? EncodeHdr(int width, int height, ReadOnlySpan<byte> pixels, string mimeType, double? quality, RenderingColorSpace colorSpace)
    {
        try
        {
            return mimeType switch
            {
                "image/jpeg" => EncodeHdrJpeg(width, height, pixels, quality, colorSpace),
                "image/webp" => EncodeHdrWebP(width, height, pixels, quality, colorSpace),
                _ => null,
            };
        }
        catch (ImageException)
        {
            return null;
        }
    }

    private static byte[] EncodeHdrJpeg(int width, int height, ReadOnlySpan<byte> pixels, double? quality, RenderingColorSpace colorSpace)
    {
        // The offset that Ultra HDR recommends: the gain of the dark colors stays small
        const double Offset = 1.0 / 64;
        var halves = unsafe(MemoryMarshal.Cast<byte, Half>(pixels));
        var basePixels = new byte[halves.Length];
        var gains = new double[halves.Length];
        var maxGain = 0.0;
        var maxLight = 1.0;
        for (var i = 0; i < halves.Length; i += 4)
        {
            // The JPEG images have no alpha channel: the pixels are composited over opaque black
            var alpha = (double)halves[i + 3] is var value && value > 0 ? Math.Min(value, 1) : 0;
            for (var c = 0; c < 3; c++)
            {
                var component = (double)halves[i + c] * alpha;
                basePixels[i + c] = ColorSpaces.ToByte((float)component);
                var light = HdrPixels.ToLinear(component);
                var gain = Math.Max(Math.Log2((light + Offset) / (HdrPixels.ToLinear(basePixels[i + c] / 255.0) + Offset)), 0);
                gains[i + c] = gain;
                maxGain = Math.Max(maxGain, gain);
                maxLight = Math.Max(maxLight, light);
            }

            basePixels[i + 3] = 255;
        }

        // The image may have no highlight once it is composited over black
        maxGain = Math.Max(maxGain, 1.0 / 64);
        var gainPixels = new byte[halves.Length];
        for (var i = 0; i < gains.Length; i++)
        {
            gainPixels[i] = i % 4 == 3 ? (byte)255 : (byte)Math.Round(gains[i] / maxGain * 255, MidpointRounding.AwayFromZero);
        }

        using var gainMap = Image.ImportPixelBytes<Rgba32>(gainPixels, width, height, width * 4, ImagingImageDecoder.Configuration);
        using var image = Image.ImportPixelBytes<Rgba32>(basePixels, width, height, width * 4, ImagingImageDecoder.Configuration);
        if (colorSpace == RenderingColorSpace.DisplayP3)
        {
            image.Metadata.IccProfile = IccProfile.DisplayP3;
            gainMap.Metadata.IccProfile = IccProfile.DisplayP3;
        }

        // The chroma is not subsampled: the gain map amplifies its errors
        var encoder = new JpegEncoder
        {
            Quality = ToJpegQuality(quality),
            ChromaSubsampling = JpegChromaSubsampling.Ratio444,
            GainMap = new GainMap(gainMap, new GainMapMetadata(baseHdrHeadroom: 0, Math.Max(Math.Log2(maxLight), 1.0 / 64), [new GainMapChannel(0, maxGain, 1, Offset, Offset)])),
        };
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    private static byte[] EncodeHdrWebP(int width, int height, ReadOnlySpan<byte> pixels, double? quality, RenderingColorSpace colorSpace)
    {
        var samples = HdrPixels.ToPq(pixels, colorSpace, out _, out _);
        var bytes = new byte[samples.Length];
        for (var i = 0; i < samples.Length; i++)
        {
            bytes[i] = (byte)(((samples[i] * 255u) + 32767u) / 65535u);
        }

        using var image = Image.ImportPixelBytes<Rgba32>(bytes, width, height, width * 4, ImagingImageDecoder.Configuration);
        image.Metadata.IccProfile = HdrImages.GetPqProfile(HdrPixels.GetColorPrimaries(colorSpace));
        using var stream = new MemoryStream();
        image.Save(stream, CreateWebPEncoder(quality));
        return stream.ToArray();
    }

    /// <summary>Creates the encoder of the WebP images: an image of quality 1 is lossless, as in Chrome.</summary>
    private static WebPEncoder CreateWebPEncoder(double? quality)
    {
        var webPQuality = ToQuality(quality, DefaultWebPQuality);
        return webPQuality >= 100
            ? new WebPEncoder { Compression = WebPCompression.Lossless }
            : new WebPEncoder { Compression = WebPCompression.Lossy, Quality = webPQuality };
    }

    // The lowest quality of the JPEG encoder is 1
    private static int ToJpegQuality(double? quality) => Math.Max(1, ToQuality(quality, DefaultJpegQuality));

    private static int ToQuality(double? quality, double defaultQuality) => (int)Math.Round((quality is >= 0 and <= 1 ? quality.Value : defaultQuality) * 100, MidpointRounding.AwayFromZero);
}
