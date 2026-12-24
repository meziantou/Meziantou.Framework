using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// A PSD file must only throw the exceptions the library documents for invalid input. A header identification, a full
/// scan and a load must agree (the same size, pixel format, color model and transparency, the same rejections: a load also
/// rejects the files that only a load examines, a composite that is not there, CMYK and Lab samples without a
/// conversion), the pixels of an image without transparency must be opaque, a sequential reader must give the pixels of
/// the load, and the CMYK and Lab samples must load with their conversions.
/// </summary>
public static partial class ImagingFuzzTargets
{
    // The signatures, the versions and color modes of the header, the identifiers of the image resources the decoder reads, the
    // keys of the tagged blocks of the layers, and the PackBits headers.
    private static byte[][] PsdTokens =>
    FuzzDictionary.Binary([
        "8BPS", "8BIM", "8B64", "MeSa", "\0\x01", "\0\x02", "\0\0\0\0\0\0", "\0\x03", "\0\x04", "\0\x05", "\0\x38",
        "\0\x01\0\0", "\0\x08", "\0\x10", "\0\x20", "\0\0", "\0\x03\0\0", "\0\x09", "\0\x07",
        "\x03\xed", "\x04\x0f", "\x04\x17", "\x04\x21", "\x04\x22", "\x04\x24", "\x04\x0c", "\x04\x04",
        "Layr", "Lr16", "Lr32", "LMsk", "Mtrn", "Mt16", "Mt32", "Patt", "\xff\xff", "\0\0\0\x02", "\0\0\x03\0", "\0\x02\x78\x9c", "\0\x03\x78\x9c", "\x7f", "\x80", "\x81", "\xff",
    ]);

    private static readonly ImageConfiguration PsdConfiguration = new()
    {
        Limits = new ImageResourceLimits { MaxEncodedBytes = 4 * 1024 * 1024, MaxFramePixels = 1 << 20, MaxMetadataBytes = 1 << 20 },
    };

    [FuzzTarget("imaging-psd")]
    [FuzzSeedSource(nameof(GetPsdSeeds))]
    [FuzzDictionary(nameof(PsdTokens))]
    internal static void PsdTarget(ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        var header = Catch(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = PsdConfiguration }));
        var identified = Catch(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = PsdConfiguration, Mode = ImageIdentifyMode.FullScan }));
        Image? image = null;
        var loaded = Catch(() => image = Image.Load(input, new ImageDecodeOptions { Configuration = PsdConfiguration }));
        try
        {
            if (identified.Info is not { Format: ImageFormat.Psd } info)
            {
                // A mutated input can be a valid image of another format (a TGA header has no signature)
                FuzzAssert.True(image is null || image.Metadata.SourceFormat != ImageFormat.Psd, "A load succeeds where a full scan fails: " + identified.Exception?.Message);
                return;
            }

            FuzzAssert.True(header.Info is { } headerInfo && headerInfo.Size == info.Size && headerInfo.PixelFormat == info.PixelFormat && headerInfo.ColorModel == info.ColorModel && headerInfo.MayHaveTransparency == info.MayHaveTransparency,
                "A header identification describes another image than the full scan: " + header.Exception?.Message);
            if (image is null)
            {
                FuzzAssert.True(loaded.Exception is UnsupportedImageFeatureException { Feature: "No composite image" or "CMYK samples without color conversion" or "Lab samples without color conversion" },
                    "A load fails where a full scan succeeds: " + loaded.Exception?.Message);
                if (info.ColorModel is ImageColorModel.Cmyk or ImageColorModel.CieLab)
                {
                    // The samples load with a conversion, unless the file has no composite
                    var converted = Catch(() => Image.Load(input, new ImageDecodeOptions { Configuration = PsdConfiguration, CmykConversion = CmykConversionOptions.Default, CieLabConversion = CieLabConversionOptions.Default }).Dispose());
                    FuzzAssert.True(converted.Exception is null or UnsupportedImageFeatureException { Feature: "No composite image" or "CMYK samples without color profile" }, "A conversion fails: " + converted.Exception?.Message);
                }

                return;
            }

            FuzzAssert.Equal(info.Size, image.Size, "The identified size");
            FuzzAssert.Equal(info.PixelFormat, image.PixelFormat, "The identified pixel format");
            var pixels = new byte[image.Width * image.Height * PixelFormats.GetBytesPerPixel(image.PixelFormat)];
            image.Frames[0].CopyPixelBytesTo(pixels);
            if (info.MayHaveTransparency == false && image.PixelFormat == PixelFormat.RgbaFloat)
            {
                for (var i = 12; i < pixels.Length; i += 16)
                {
                    FuzzAssert.True(BitConverter.ToSingle(pixels, i) == 1f, "An image without transparency has a transparent pixel");
                }
            }

            // Integer samples convert to floats exactly; a grayscale profile cannot label RGBA floats, the pixels are compared
            var conversion = new PixelConversionOptions { DiscardIncompatibleColorProfile = true };
            using var expected = image.CloneAs<RgbaFloat>(conversion);
            using var reader = Image.OpenReader<RgbaFloat>(new MemoryStream(input), new ImageReaderOptions { Configuration = PsdConfiguration, Conversion = conversion });
            using var frame = reader.ReadFrame();
            FuzzAssert.True(frame is not null && GetBytes(frame).AsSpan().SequenceEqual(GetBytes(expected)), "The reader gives other pixels than the load");
        }
        finally
        {
            image?.Dispose();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPsdSeeds()
    {
        var assembly = typeof(ImagingFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Seeds/psd/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            yield return (name["Seeds/psd/".Length..^".psd".Length], buffer.ToArray());
        }

        // A gray and an extra channel after an empty layer info: a tagged block padded to 4 bytes, then the one that makes the extra channel the transparency
        yield return ("tagged-block-merged-transparency",
        [
            .. "8BPS\0\x01\0\0\0\0\0\0\0\x02"u8, 0, 0, 0, 1, 0, 0, 0, 2, 0, 8, 0, 1, // 2x1, 8 bits, grayscale
            0, 0, 0, 0, 0, 0, 0, 0, // no color mode data, no image resource
            0, 0, 0, 40, 0, 0, 0, 0, 0, 0, 0, 0,
            .. "8BIMPatt\0\0\0\x05"u8, 1, 2, 3, 4, 5, 0, 0, 0,
            .. "8BIMMtrn\0\0\0\0"u8,
            0, 0, 227, 10, 128, 255,
        ]);
    }
}
