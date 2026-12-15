using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// A KTX 2.0 file must only throw the exceptions the library documents for invalid input. An identification (header and
/// full scan) and a load must agree (the same size, pixel format and frames, the same rejections); the collection must
/// have the number of entries the identification reports, its first entry must decode to the pixels of the load (unless
/// the load is an animation), and every entry must decode to the size and the pixel format its description gives, or be
/// rejected with a documented exception. A color model has alpha when the texture may be transparent; the pixels of a
/// texture that may not are opaque, even in a pixel format with alpha.
/// </summary>
public static partial class ImagingFuzzTargets
{
    // The identifier, the reserved keys of the key/value data and their values, the supercompression schemes, the magic numbers
    // of Zstandard and ZLIB, and the bytes of the formats and color models.
    private static byte[][] Ktx2Tokens =>
    FuzzDictionary.Binary([
        "«KTX 20»\r\n\u001A\n", "KTXorientation\0", "KTXswizzle\0", "KTXwriter\0", "KTXwriterScParams\0", "KTXanimData\0",
        "KTXcubemapIncomplete\0", "KTXastcDecodeMode\0", "rd\0", "ru\0", "rdi\0", "rrr1\0", "rrrg\0", "000r\0", "unorm8\0",
        "\u0000\u0000\u0000\u0000", "\u0001\u0000\u0000\u0000", "\u0002\u0000\u0000\u0000", "\u0003\u0000\u0000\u0000", "\u0006\u0000\u0000\u0000",
        "(µ/ý", "x\u009C", "%\u0000\u0000\u0000", "+\u0000\u0000\u0000", "\u0093\u0000\u0000\u0000", "\u009D\u0000\u0000\u0000",
        "\u0083\u0000\u0000\u0000", "\u0087\u0000\u0000\u0000", "\u008B\u0000\u0000\u0000", "\u008F\u0000\u0000\u0000", "\u0091\u0000\u0000\u0000",
        "\u0080", "\u0082", "\u0083", "\u0085", "\u0086", "¡", "¢", "£", "¦", "ü\u0001", "\u0017", "ÿÿÿÿ",
    ]);

    // Small textures: a file that declares a large one fails at the limits instead of allocating
    private static readonly ImageConfiguration Ktx2Configuration = new()
    {
        Limits = new ImageResourceLimits { MaxEncodedBytes = 4 * 1024 * 1024, MaxFramePixels = 1 << 18, MaxTotalPixels = 1 << 20, MaxFrames = 64, MaxMetadataBytes = 1 << 18 },
    };

    [FuzzTarget("imaging-ktx2")]
    [FuzzSeedSource(nameof(GetKtx2Seeds))]
    [FuzzDictionary(nameof(Ktx2Tokens))]
    internal static void Ktx2Target(ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        var header = Catch(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = Ktx2Configuration }));
        var identified = Catch(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = Ktx2Configuration, Mode = ImageIdentifyMode.FullScan }));
        Image? image = null;
        var loaded = Catch(() => image = Image.Load(input, new ImageDecodeOptions { Configuration = Ktx2Configuration }));
        try
        {
            if (header.Info is not { Format: ImageFormat.Ktx2 } info)
            {
                FuzzAssert.True(image is null || image.Metadata.SourceFormat != ImageFormat.Ktx2, "A load succeeds where the identification fails: " + header.Exception?.Message);
                return;
            }

            FuzzAssert.True(identified.Info is not null || identified.Exception is ImageResourceLimitException, "A full scan fails where the header identification succeeds: " + identified.Exception?.Message);
            if (image is null)
            {
                // The texels are only read by a load: a block or a supercompressed level may be malformed
                FuzzAssert.True(loaded.Exception is InvalidImageContentException or ImageResourceLimitException, "A load fails with an unexpected exception: " + loaded.Exception);
                return;
            }

            FuzzAssert.Equal(info.Size, image.Size, "The identified size");
            FuzzAssert.Equal(info.PixelFormat, image.PixelFormat, "The identified pixel format");
            FuzzAssert.Equal(info.FrameCount, image.Frames.Count, "The identified frame count");

            FuzzAssert.Equal(info.MayHaveTransparency, info.ColorModel is ImageColorModel.Rgba or ImageColorModel.GrayscaleAlpha, "The alpha of the color model");
            FuzzAssert.True(info.MayHaveTransparency is true || IsOpaque(image), "A texture that cannot be transparent has transparent pixels");

            // The same file read from a stream
            using (var fromStream = Image.Load(new MemoryStream(input), new ImageDecodeOptions { Configuration = Ktx2Configuration }))
            {
                FuzzAssert.True(GetPixelBytes(fromStream).AsSpan().SequenceEqual(GetPixelBytes(image)), "A stream gives other pixels than a span");
            }

            ImageCollection collection;
            try
            {
                collection = ImageCollection.Load(input, Ktx2Configuration);
            }
            catch (ImageResourceLimitException)
            {
                return;
            }

            using (collection)
            {
                FuzzAssert.Equal(ImageCollectionKind.TextureSurfaces, collection.Kind, "The kind of the collection");
                FuzzAssert.Equal(info.CollectionEntryCount, collection.Count, "The identified number of entries");
                for (var i = 0; i < collection.Count && i < 16; i++)
                {
                    var entry = collection[i];
                    Image? decoded = null;
                    var result = Catch(() => decoded = entry.Decode());
                    using (decoded)
                    {
                        if (decoded is null)
                        {
                            FuzzAssert.True(result.Exception is InvalidImageContentException or ImageResourceLimitException, "An entry fails with an unexpected exception: " + result.Exception);
                            continue;
                        }

                        FuzzAssert.Equal(entry.Size, decoded.Size, "The size of an entry");
                        FuzzAssert.Equal(entry.PixelFormat, decoded.PixelFormat, "The pixel format of an entry");
                        FuzzAssert.Equal(info.ColorModel, entry.ColorModel, "The color model of an entry");
                        FuzzAssert.Equal(info.MayHaveTransparency, entry.MayHaveTransparency, "The transparency of an entry");
                        if (i == 0 && !image.IsAnimated)
                        {
                            FuzzAssert.True(GetPixelBytes(decoded).AsSpan().SequenceEqual(GetPixelBytes(image)), "The first entry is not the image of a load");
                        }
                    }
                }
            }
        }
        finally
        {
            image?.Dispose();
        }
    }

    private static bool IsOpaque(Image image)
    {
        if (!PixelFormats.HasAlpha(image.PixelFormat))
            return true;

        using var floats = image.CloneAs<RgbaFloat>();
        var pixels = new RgbaFloat[image.Width * image.Height];
        foreach (var frame in floats.Frames)
        {
            frame.CopyPixelDataTo(pixels);
            if (Array.Exists(pixels, pixel => pixel.A != 1))
                return false;
        }

        return true;
    }

    private static byte[] GetPixelBytes(Image image)
    {
        var length = image.Width * image.Height * PixelFormats.GetBytesPerPixel(image.PixelFormat);
        var bytes = new byte[length * image.Frames.Count];
        for (var i = 0; i < image.Frames.Count; i++)
        {
            image.Frames[i].CopyPixelBytesTo(bytes.AsSpan(i * length, length));
        }

        return bytes;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetKtx2Seeds()
    {
        var assembly = typeof(ImagingFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Seeds/ktx2/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            yield return (name["Seeds/ktx2/".Length..^".ktx2".Length], buffer.ToArray());
        }
    }

    /// <summary>
    /// An ASTC block of any bits and footprint: the vectorized decoder gives the texels or the exception of the scalar one,
    /// and writes nothing between the rows.
    /// </summary>
    [FuzzTarget("imaging-astc-blocks")]
    [FuzzSeedSource(nameof(GetAstcBlockSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void AstcBlockTarget(byte selector, ReadOnlySpan<byte> data)
    {
        // A byte of footprint and profile, then the 16 bytes of the block
        var (blockWidth, blockHeight) = AstcFootprints[(selector & 0x3F) % AstcFootprints.Length];
        var profile = (AstcProfile)(selector >> 6);
        var block = new byte[16];
        data[..Math.Min(data.Length, block.Length)].CopyTo(block);
        var stride = (blockWidth * 8) + 3;
        var expected = new byte[blockHeight * stride];
        var actual = new byte[blockHeight * stride];
        expected.AsSpan().Fill(0xA5);
        actual.AsSpan().Fill(0xA5);
        var expectedError = DecodeBlock(expected, AstcBlockDecoder.DecodeScalar);
        var actualError = DecodeBlock(actual, AstcBlockDecoder.Decode);
        FuzzAssert.Equal(expectedError, actualError, "The error of an ASTC block");
        FuzzAssert.True(expected.AsSpan().SequenceEqual(actual), "The texels of an ASTC block");

        string? DecodeBlock(byte[] texels, AstcDecoder decode)
        {
            try
            {
                decode(block, blockWidth, blockHeight, profile, texels, stride);
                return null;
            }
            catch (InvalidImageContentException exception)
            {
                return exception.Message;
            }
        }
    }

    private delegate void AstcDecoder(ReadOnlySpan<byte> block, int blockWidth, int blockHeight, AstcProfile profile, Span<byte> destination, int stride);

    private static IEnumerable<(string Name, byte[] Data)> GetAstcBlockSeeds()
    {
        // Blocks of the encoder: solid, gradient and two colors, opaque or not, in every footprint
        for (var footprint = 0; footprint < AstcFootprints.Length; footprint++)
        {
            var (width, height) = AstcFootprints[footprint];
            for (var content = 0; content < 4; content++)
            {
                var texels = new byte[width * height * 4];
                for (var i = 0; i < width * height; i++)
                {
                    var (x, y) = (i % width, i / width);
                    var pixel = texels.AsSpan(i * 4, 4);
                    pixel[0] = (byte)(content == 0 ? 40 : content == 1 ? x * 20 : x < y ? 250 : 10);
                    pixel[1] = (byte)(content == 0 ? 90 : content == 1 ? y * 20 : x < y ? 20 : 200);
                    pixel[2] = (byte)(content == 3 ? (x * y * 37) & 0xFF : 60);
                    pixel[3] = (byte)(content == 2 ? 255 - (x * 15) : 255);
                }

                var profile = content % 2 == 0 ? AstcProfile.Srgb : AstcProfile.Linear;
                yield return ($"{width}x{height}-{content}", [(byte)(footprint | ((int)profile << 6)), .. Encode(BlockKind.Astc, texels, width, height, srgb: profile == AstcProfile.Srgb, thorough: content == 3)]);
            }
        }

        yield return ("void-extent", [0, 0xFC, 0xFD, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x34, 0x12, 0x78, 0x56, 0xBC, 0x9A, 0xFF, 0xFF]);
        yield return ("reserved", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
    }
}
