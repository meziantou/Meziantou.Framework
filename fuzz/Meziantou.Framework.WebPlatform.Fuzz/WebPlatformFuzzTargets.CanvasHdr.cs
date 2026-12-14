using System.Runtime.InteropServices;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>The targets of the high dynamic range images: the ones the canvases are serialized as, and the decoding of any image.</summary>
public static partial class WebPlatformFuzzTargets
{
    private const int HdrImageMaxLength = 1 << 16;

    /// <summary>The largest component (encoded as sRGB) that BT.2020 PQ holds: 10,000 cd/m², the white being at 203 cd/m².</summary>
    private const double HdrMaxComponent = 5.28;

    private static readonly string[] HdrImageTypes = ["image/png", "image/jpeg", "image/webp"];

    private static readonly ImagingRenderingBackend HdrBackend = new();

    /// <summary>The tokens of the target of the decoding: the structures that make an image a high dynamic range one.</summary>
    private static readonly string[] HdrImageTokens = ["cICP", "cLLI", "mDCV", "iCCP", "cicp", "MPF\u0000", "tmap", "ICCP", "hdrgm:Version", "hdrgm:GainMapMax", "urn:iso:std:iso:ts:21496:-1", "\u0009\u0010\u0000\u0001", "\u0009\u0012\u0000\u0001"];

    /// <summary>
    /// Serializes the pixels of an extended tone mapped canvas in each format, and decodes the files: the standard dynamic
    /// range and the high dynamic range pixels are the ones of the canvas, within the precision of the format.
    /// </summary>
    [FuzzTarget("webplatform-canvas-hdr")]
    [FuzzSeedSource(nameof(GetCanvasHdrSeeds))]
    public static void CanvasHdr(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
            return;

        // The first byte is the width of the bitmap and its color space, the other ones are the components
        var width = (data[0] & 15) + 1;
        var colorSpace = (data[0] & 16) != 0 ? RenderingColorSpace.DisplayP3 : RenderingColorSpace.Srgb;
        var bytes = data[1..Math.Min(data.Length, 1 + (16 * 16 * 8))];
        var height = bytes.Length / (width * 8);
        if (height == 0)
            return;

        var pixels = bytes[..(width * height * 8)].ToArray();
        var halves = unsafe(MemoryMarshal.Cast<byte, Half>(pixels.AsSpan()));
        var bitmap = new BitmapPixels(width, height, pixels, pixelFormat: ImageDataPixelFormat.RgbaFloat16, colorSpace: colorSpace);
        foreach (var type in HdrImageTypes)
        {
            var file = CanvasContexts.Serialize(bitmap, type, quality: 1, HdrBackend, CanvasToneMappingMode.Extended);
            FuzzAssert.True(file is not null, "a bitmap that has pixels is serialized");
            using var decoder = HdrBackend.CreateImageDecoder(file.Value.Data, file.Value.MimeType);
            using var image = decoder?.DecodeFrame(0, ExifOrientation.TopLeft, convertToSrgb: true);
            FuzzAssert.True(image is not null, "a serialized bitmap can be decoded");
            FuzzAssert.Equal((width, height), (image.Width, image.Height), "the size of a serialized bitmap");
            var hdr = image.GetHdrRendition();
            if (!HdrPixels.HasHighlights(pixels))
            {
                FuzzAssert.True(hdr is null, "a bitmap without highlights is serialized in the standard dynamic range");
                continue;
            }

            FuzzAssert.True(hdr is not null, "a bitmap that has highlights is serialized in high dynamic range");
            FuzzAssert.Equal((width, height), (hdr.Width, hdr.Height), "the size of the high dynamic range rendition");
            var decoded = new byte[pixels.Length];
            hdr.ReadPixels(decoded, ImageDataPixelFormat.RgbaFloat16, colorSpace);
            var decodedHalves = unsafe(MemoryMarshal.Cast<byte, Half>(decoded.AsSpan()));
            for (var i = 0; i < halves.Length; i++)
            {
                FuzzAssert.True(Half.IsFinite(decodedHalves[i]), "a decoded component is finite");

                // The PNG samples have 16 bits: the colors in the range of the format are kept. The components are mixed by the
                // conversion of the primaries, so the error is relative to the brightest one.
                var pixel = halves.Slice(i & ~3, 4);
                if (type == "image/png" && i % 4 != 3 && IsInRange(pixel[0]) && IsInRange(pixel[1]) && IsInRange(pixel[2]))
                {
                    var max = Math.Max(1, Math.Max(HdrPixels.ToLinear((double)pixel[0]), Math.Max(HdrPixels.ToLinear((double)pixel[1]), HdrPixels.ToLinear((double)pixel[2]))));
                    FuzzAssert.True(Math.Abs(HdrPixels.ToLinear((double)halves[i]) - HdrPixels.ToLinear((double)decodedHalves[i])) < 0.005 * max, "a component of a PNG image is the one of the bitmap");
                }
            }
        }

        static bool IsInRange(Half value) => value >= Half.Zero && (double)value < HdrMaxComponent;
    }

    /// <summary>Decodes an image: its high dynamic range rendition has its size, and finite components.</summary>
    [FuzzTarget("webplatform-hdr-image", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetHdrImageSeeds))]
    [FuzzDictionary(nameof(HdrImageTokens))]
    public static void HdrImage(ReadOnlySpan<byte> data)
    {
        if (data.Length > HdrImageMaxLength)
            return;

        using var decoder = HdrBackend.CreateImageDecoder(data.ToArray(), mimeType: null);
        if (decoder is null || (long)decoder.Width * decoder.Height > 256 * 256)
            return;

        using var image = decoder.DecodeFrame(0, ExifOrientation.RightTop, convertToSrgb: true);
        if (image?.GetHdrRendition() is not { } hdr)
            return;

        FuzzAssert.Equal((image.Width, image.Height), (hdr.Width, hdr.Height), "the size of the high dynamic range rendition");
        FuzzAssert.Equal(ImageDataPixelFormat.RgbaFloat16, hdr.PixelFormat, "the pixels of the high dynamic range rendition");
        var pixels = new byte[hdr.Width * hdr.Height * 8];
        hdr.ReadPixels(pixels, ImageDataPixelFormat.RgbaFloat16, RenderingColorSpace.Srgb);
        foreach (var component in unsafe(MemoryMarshal.Cast<byte, Half>(pixels.AsSpan())))
        {
            FuzzAssert.True(Half.IsFinite(component), "a decoded component is finite");
        }
    }

    /// <summary>
    /// Adds the <c>gAMA</c> and <c>cHRM</c> chunks the input describes to a PNG image, and decodes it: the image is decoded,
    /// whatever their values, its size and its alpha do not depend on them, and black stays black. They are ignored when the
    /// image has a <c>sRGB</c> chunk.
    /// </summary>
    [FuzzTarget("webplatform-png-color-chunks")]
    [FuzzSeedSource(nameof(GetPngColorChunksSeeds))]
    [FuzzDictionary(nameof(HdrImageTokens))]
    public static void PngColorChunks(ReadOnlySpan<byte> data)
    {
        // The flags of the chunks, then the numbers of the gamma and of the chromaticities
        Span<byte> values = stackalloc byte[37];
        values.Clear();
        data[..Math.Min(data.Length, values.Length)].CopyTo(values);
        byte[] pixels = [0, 0, 0, 255, 200, 100, 50, 128];
        var file = CanvasContexts.Serialize(new BitmapPixels(2, 1, pixels), "image/png", quality: 1, HdrBackend)!.Value.Data.ToArray();
        var header = file.AsSpan(0, 33).ToArray();
        byte[] chunks =
        [
            .. (values[0] & 1) != 0 ? CreateChunk("gAMA"u8, values.Slice(1, 4)) : [],
            .. (values[0] & 2) != 0 ? CreateChunk("cHRM"u8, values.Slice(5, 32)) : [],
        ];
        var decoded = Decode([.. header, .. chunks, .. file.AsSpan(33)]);
        FuzzAssert.Equal((pixels[3], pixels[7]), (decoded[3], decoded[7]), "the alpha of the pixels");
        FuzzAssert.Equal((0, 0, 0), ((int)decoded[0], (int)decoded[1], (int)decoded[2]), "black");
        FuzzAssert.True(decoded.AsSpan().SequenceEqual(Decode([.. header, .. chunks, .. file.AsSpan(33)])), "the decoding is deterministic");
        FuzzAssert.True(Decode([.. header, .. CreateChunk("sRGB"u8, [0]), .. chunks, .. file.AsSpan(33)]).AsSpan().SequenceEqual(pixels), "the sRGB chunk takes precedence");

        static byte[] Decode(byte[] png)
        {
            using var decoder = HdrBackend.CreateImageDecoder(png, "image/png");
            using var image = decoder?.DecodeFrame(0, ExifOrientation.TopLeft, convertToSrgb: true);
            FuzzAssert.True(image is not null, "the image is decoded");
            FuzzAssert.Equal((2, 1), (image.Width, image.Height), "the size of the image");
            var result = new byte[8];
            image.ReadPixels(result, ImageDataPixelFormat.RgbaUnorm8, RenderingColorSpace.Srgb);
            return result;
        }

        static byte[] CreateChunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> content)
        {
            var chunk = new byte[12 + content.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(chunk, content.Length);
            type.CopyTo(chunk.AsSpan(4));
            content.CopyTo(chunk.AsSpan(8));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + content.Length), System.IO.Hashing.Crc32.HashToUInt32(chunk.AsSpan(4, 4 + content.Length)));
            return chunk;
        }
    }

    /// <summary>The seeds of <see cref="PngColorChunks"/>: the chunks of the unit tests, and values that describe no color space.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPngColorChunksSeeds()
    {
        byte[] srgb = [0, 0, 0x7A, 0x26, 0, 0, 0x80, 0x84, 0, 0, 0xFA, 0, 0, 0, 0x80, 0xE8, 0, 0, 0x75, 0x30, 0, 0, 0xEA, 0x60, 0, 0, 0x3A, 0x98, 0, 0, 0x17, 0x70];
        byte[] p3 = [0, 0, 0x7A, 0x26, 0, 0, 0x80, 0x84, 0, 1, 0x09, 0xA0, 0, 0, 0x7D, 0, 0, 0, 0x67, 0x84, 0, 1, 0x0D, 0x88, 0, 0, 0x3A, 0x98, 0, 0, 0x17, 0x70];
        yield return ("gamma-linear", [1, 0, 1, 0x86, 0xA0]);
        yield return ("gamma-srgb", [1, 0, 0, 0xB1, 0x8F]);
        yield return ("gamma-zero", [3, 0, 0, 0, 0, .. srgb]);
        yield return ("gamma-max", [3, 255, 255, 255, 255, .. srgb]);
        yield return ("gamma-one", [1, 0, 0, 0, 1]);
        yield return ("srgb-primaries", [3, 0, 0, 0xB1, 0x8F, .. srgb]);
        yield return ("p3-primaries", [3, 0, 0, 0xB1, 0x8F, .. p3]);
        yield return ("primaries-only", [2, 0, 0, 0, 0, .. p3]);
        yield return ("primaries-zero", [3, 0, 0, 0xB1, 0x8F]);
    }

    /// <summary>The seeds of <see cref="CanvasHdr"/>: highlights, colors outside of the gamut, translucent pixels, values that are not finite.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetCanvasHdrSeeds()
    {
        Half[][] bitmaps =
        [
            [(Half)3.294, (Half)3.294, (Half)3.294, Half.One],
            [(Half)0.5, Half.Zero, Half.One, Half.One, (Half)2, (Half)0.25, Half.Zero, (Half)0.5],
            [(Half)0.5, (Half)0.5, (Half)0.5, Half.One],
            [(Half)(-1), (Half)2, (Half)(-0.5), Half.One, (Half)100, Half.Zero, Half.Zero, Half.Zero],
            [Half.PositiveInfinity, Half.NaN, Half.NegativeInfinity, Half.One],
            [Half.MaxValue, Half.MinValue, Half.Epsilon, Half.NaN],
        ];
        for (var i = 0; i < bitmaps.Length; i++)
        {
            var pixels = unsafe(MemoryMarshal.AsBytes(bitmaps[i].AsSpan())).ToArray();
            yield return ("srgb-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), [(byte)((bitmaps[i].Length / 4) - 1), .. pixels]);
            yield return ("display-p3-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), [(byte)(((bitmaps[i].Length / 4) - 1) | 16), .. pixels]);
        }
    }

    /// <summary>The seeds of <see cref="HdrImage"/>: the images of an extended tone mapped canvas, and one of the standard dynamic range.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetHdrImageSeeds()
    {
        foreach (var value in (double[])[0.5, 3.294])
        {
            Half[] halves = [(Half)value, (Half)0.25, Half.Zero, Half.One, (Half)value, (Half)value, (Half)value, (Half)0.5];
            foreach (var colorSpace in (RenderingColorSpace[])[RenderingColorSpace.Srgb, RenderingColorSpace.DisplayP3])
            {
                var bitmap = new BitmapPixels(2, 1, unsafe(MemoryMarshal.AsBytes(halves.AsSpan())).ToArray(), pixelFormat: ImageDataPixelFormat.RgbaFloat16, colorSpace: colorSpace);
                foreach (var type in HdrImageTypes)
                {
                    if (CanvasContexts.Serialize(bitmap, type, quality: 1, HdrBackend, CanvasToneMappingMode.Extended) is { } file)
                        yield return ($"{(value > 1 ? "hdr" : "sdr")}-{colorSpace}-{type["image/".Length..]}", file.Data);
                }
            }
        }
    }
}
