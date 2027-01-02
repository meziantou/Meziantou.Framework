using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// JPEG XR: the files, the codestreams in a container that is always valid, so that the mutations reach the headers of the
/// planes and the entropy coding, and the outputs of the encoder.
/// </summary>
public static partial class ImagingFuzzTargets
{
    // The tags of the container with their type, the start of the GUIDs of the pixel formats, and the codestream: its signature,
    // its versions and its flags, the start codes of the index table and of the packets, and the escape codes of the lengths
    private static byte[][] JpegXrTokens =>
    FuzzDictionary.Binary([
        "II¼\u0001", "WMPHOTO\0", "\u0011", "\u0001¼\u0001\u0000\u0010\u0000\u0000\u0000", "\u0002¼\u0004\u0000\u0001\u0000\u0000\u0000", "\u0080¼\u0004\u0000\u0001\u0000\u0000\u0000",
        "\u0081¼\u0004\u0000\u0001\u0000\u0000\u0000", "À¼\u0004\u0000\u0001\u0000\u0000\u0000", "Á¼\u0004\u0000\u0001\u0000\u0000\u0000", "Â¼\u0004\u0000\u0001\u0000\u0000\u0000",
        "Ã¼\u0004\u0000\u0001\u0000\u0000\u0000", "$ÃÝo\u0003NþK±\u0085=wv\u008DÉ", "\u0000\u0000\u0001", "\u0000\u0001", "û", "ü", "ý", "þ", "o", "ÿ",
    ]);

    // The pixel formats of the files that the codestream target assembles: the last byte of their GUID
    private static ReadOnlySpan<byte> JpegXrFileFormats => [0x05, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11, 0x12, 0x13, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x1B, 0x1C, 0x1F, 0x3A, 0x3B, 0x3D, 0x3E, 0x3F, 0x40, 0x41];

    private static ReadOnlySpan<byte> JpegXrGuidPrefix => [0x24, 0xC3, 0xDD, 0x6F, 0x03, 0x4E, 0xFE, 0x4B, 0xB1, 0x85, 0x3D, 0x77, 0x76, 0x8D, 0xC9];

    private static readonly PixelFormat[] JpegXrFormats =
    [
        PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.GrayHalf, PixelFormat.GrayFloat, PixelFormat.Rgb24, PixelFormat.Rgba32, PixelFormat.Bgra32,
        PixelFormat.Rgb48, PixelFormat.Rgba64, PixelFormat.RgbaHalf, PixelFormat.RgbaFloat, PixelFormat.Cmyk32, PixelFormat.Cmyk64,
    ];

    [FuzzTarget("imaging-jxr", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetJpegXrSeeds))]
    [FuzzDictionary(nameof(JpegXrTokens))]
    internal static void JpegXrDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.JpegXr]);

    [FuzzTarget("imaging-jxr-codestream", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetJpegXrCodestreamSeeds))]
    [FuzzDictionary(nameof(JpegXrTokens))]
    internal static void JpegXrCodestream(byte format, ReadOnlySpan<byte> data) => DecoderChecks.Check(CreateJpegXrFile(JpegXrFileFormats[format % JpegXrFileFormats.Length], data), [ImageFormat.JpegXr]);

    /// <summary>
    /// An image of any samples: the output is deterministic, a lossless one decodes to the samples of the image, except that the
    /// two zeros of a half-precision number are one, and a lossy one never changes the opacity and only decodes to finite numbers.
    /// The tiles only change how the coefficients are coded, never the decoded samples.
    /// </summary>
    [FuzzTarget("imaging-jxr-encoder")]
    [FuzzSeedSource(nameof(GetJpegXrEncoderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void JpegXrEncoderTarget(byte formatByte, byte options, byte quality, byte tiles, byte widthByte, byte heightByte, ReadOnlySpan<byte> data)
    {
        var format = JpegXrFormats[formatByte % JpegXrFormats.Length];
        var isSingle = format is PixelFormat.GrayFloat or PixelFormat.RgbaFloat;
        var isLossy = (options & 1) != 0 || isSingle;
        JpegXrEncoder CreateEncoder(int tileWidth, int tileHeight) => new()
        {
            MetadataHandling = MetadataHandling.Strip,
            Compression = isLossy ? JpegXrCompression.Lossy : JpegXrCompression.Lossless,
            Quality = 1 + (quality % 100),
            ChromaSubsampling = (JpegXrChromaSubsampling)(((options >> 1) & 3) % 3),
            Overlap = (JpegXrOverlap)((options >> 3) & 3),
            TileWidth = tileWidth,
            TileHeight = tileHeight,
        };

        var (width, height) = (1 + (widthByte % 70), 1 + (heightByte % 50));
        var pixels = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
        for (var i = 0; i < pixels.Length && !data.IsEmpty; i++)
        {
            // The bytes again, shifted each time, so that a short input still gives coefficients that vary
            pixels[i] = (byte)(data[i % data.Length] + (i / data.Length * (options >> 5)));
        }

        using var image = WrapJpegXrPixels(format, pixels, width, height);
        var encoder = CreateEncoder((tiles & 3) * 16, ((tiles >> 2) & 3) * 16);
        byte[] output;
        try
        {
            output = Save(image, encoder);
        }
        catch (UnsupportedImageFeatureException) when (isLossy && PixelFormats.IsFloatingPoint(format))
        {
            // The samples that are infinite or not numbers
            return;
        }

        FuzzAssert.True(Save(image, encoder).AsSpan().SequenceEqual(output), "The encoding is not deterministic");
        var decoded = DecodeJpegXr(output, format, width, height);
        FuzzAssert.True(DecodeJpegXr(Save(image, CreateEncoder(0, 0)), format, width, height).AsSpan().SequenceEqual(decoded), "The tiles change the decoded samples");
        var componentSize = PixelFormats.GetBitsPerComponent(format) / 8;
        var componentCount = PixelFormats.GetComponentCount(format);
        var hasAlpha = PixelFormats.HasAlpha(format);
        for (var i = 0; i < pixels.Length; i += componentSize)
        {
            if (isLossy && PixelFormats.IsFloatingPoint(format))
            {
                var isFinite = componentSize == 2 ? Half.IsFinite(BinaryPrimitives.ReadHalfLittleEndian(decoded.AsSpan(i))) : float.IsFinite(BinaryPrimitives.ReadSingleLittleEndian(decoded.AsSpan(i)));
                FuzzAssert.True(isFinite, "A lossy sample is infinite or is not a number");
            }

            if (isLossy && (!hasAlpha || i / componentSize % componentCount != componentCount - 1))
                continue;

            var expected = pixels.AsSpan(i, componentSize);
            var actual = decoded.AsSpan(i, componentSize);
            if (expected.SequenceEqual(actual) || isSingle || (componentSize == 2 && PixelFormats.IsFloatingPoint(format) && BinaryPrimitives.ReadUInt16LittleEndian(expected) == 0x8000 && BinaryPrimitives.ReadUInt16LittleEndian(actual) == 0))
                continue;

            FuzzAssert.True(condition: false, $"The component {i / componentSize} of the {format} image of {width}x{height} is {Convert.ToHexString(actual)} instead of {Convert.ToHexString(expected)}");
        }
    }

    private static Image WrapJpegXrPixels(PixelFormat format, byte[] pixels, int width, int height) => format switch
    {
        PixelFormat.Gray8 => Image.WrapMemory<Gray8>(pixels, width, height),
        PixelFormat.Gray16 => Image.WrapMemory<Gray16>(pixels, width, height),
        PixelFormat.GrayHalf => Image.WrapMemory<GrayHalf>(pixels, width, height),
        PixelFormat.GrayFloat => Image.WrapMemory<GrayFloat>(pixels, width, height),
        PixelFormat.Rgb24 => Image.WrapMemory<Rgb24>(pixels, width, height),
        PixelFormat.Rgba32 => Image.WrapMemory<Rgba32>(pixels, width, height),
        PixelFormat.Bgra32 => Image.WrapMemory<Bgra32>(pixels, width, height),
        PixelFormat.Rgb48 => Image.WrapMemory<Rgb48>(pixels, width, height),
        PixelFormat.Rgba64 => Image.WrapMemory<Rgba64>(pixels, width, height),
        PixelFormat.RgbaHalf => Image.WrapMemory<RgbaHalf>(pixels, width, height),
        PixelFormat.RgbaFloat => Image.WrapMemory<RgbaFloat>(pixels, width, height),
        PixelFormat.Cmyk32 => Image.WrapMemory<Cmyk32>(pixels, width, height),
        _ => Image.WrapMemory<Cmyk64>(pixels, width, height),
    };

    private static byte[] DecodeJpegXr(byte[] data, PixelFormat format, int width, int height)
    {
        using Image image = format switch
        {
            PixelFormat.Bgra32 => Image.Load<Bgra32>(data),
            PixelFormat.Cmyk32 => Image.Load<Cmyk32>(data),
            PixelFormat.Cmyk64 => Image.Load<Cmyk64>(data),
            _ => Image.Load(data),
        };
        FuzzAssert.Equal(format, image.PixelFormat, "The decoded pixel format");
        FuzzAssert.Equal(new Size(width, height), image.Size, "The decoded size");
        var pixels = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
        image.Frames[0].CopyPixelBytesTo(pixels);
        return pixels;
    }

    /// <summary>Puts a codestream in a file that gives its size, with the size of the image that its header gives.</summary>
    private static byte[] CreateJpegXrFile(byte format, ReadOnlySpan<byte> codestream)
    {
        const int EntryCount = 5;
        const int GuidOffset = 10 + (EntryCount * 12) + 4;
        const int CodestreamOffset = GuidOffset + 16;
        var (width, height) = (1u, 1u);
        if (codestream.Length >= 20)
        {
            (width, height) = (codestream[10] & 0x80) != 0
                ? (BinaryPrimitives.ReadUInt16BigEndian(codestream[12..]) + 1u, BinaryPrimitives.ReadUInt16BigEndian(codestream[14..]) + 1u)
                : (BinaryPrimitives.ReadUInt32BigEndian(codestream[12..]) + 1u, BinaryPrimitives.ReadUInt32BigEndian(codestream[16..]) + 1u);
        }

        var file = new byte[CodestreamOffset + codestream.Length];
        byte[] start = [0x49, 0x49, 0xBC, 0x01, 8, 0, 0, 0, EntryCount, 0];
        start.CopyTo(file, 0);
        var position = start.Length;
        AddEntry(0xBC01, 1, 16, GuidOffset);
        AddEntry(0xBC80, 4, 1, width);
        AddEntry(0xBC81, 4, 1, height);
        AddEntry(0xBCC0, 4, 1, CodestreamOffset);
        AddEntry(0xBCC1, 4, 1, (uint)codestream.Length);
        JpegXrGuidPrefix.CopyTo(file.AsSpan(GuidOffset));
        file[GuidOffset + 15] = format;
        codestream.CopyTo(file.AsSpan(CodestreamOffset));
        return file;

        void AddEntry(ushort tag, ushort type, uint count, uint value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(position), tag);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(position + 2), type);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(position + 4), count);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(position + 8), value);
            position += 12;
        }
    }

    /// <summary>
    /// Files of each pixel format that the encoder writes, lossless and not, with each overlap, subsampling and layout of tiles,
    /// then the golden corpus: files of jxrlib and malformed ones.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetJpegXrSeeds()
    {
        var index = 0;
        foreach (var format in JpegXrFormats)
        {
            foreach (var compression in new[] { JpegXrCompression.Lossless, JpegXrCompression.Lossy })
            {
                if (compression == JpegXrCompression.Lossless && format is PixelFormat.GrayFloat or PixelFormat.RgbaFloat)
                    continue;

                var encoder = new JpegXrEncoder
                {
                    Compression = compression,
                    Quality = 20 + (index * 17 % 80),
                    Overlap = (JpegXrOverlap)(1 + (index % 3)),
                    ChromaSubsampling = (JpegXrChromaSubsampling)(index / 2 % 3),
                    TileWidth = index % 4 == 1 ? 16 : 0,
                    TileHeight = index % 5 == 2 ? 16 : 0,
                };
                index++;
                using var image = CreateJpegXrSeedImage(format, 18 + (index % 7), 17 + (index % 4));
                yield return ($"{format}-{compression}", Save(image, encoder));
            }
        }

        // The files with six tiles are longer than the inputs of the target
        foreach (var (name, file) in GetEmbeddedSeeds("Seeds/decoders/jxr/").Where(seed => seed.Data.Length < 8 * 1024))
        {
            yield return ("corpus-" + name, file);
        }
    }

    private static Image CreateJpegXrSeedImage(PixelFormat format, int width, int height)
    {
        // A gradient with an edge; the samples of the floating-point formats are between 0 and 1
        var size = PixelFormats.GetBitsPerComponent(format) / 8;
        var pixels = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
        for (var i = 0; i < pixels.Length; i += size)
        {
            var x = i / PixelFormats.GetBytesPerPixel(format) % width;
            var value = (byte)((x * 7) + (i / 50) + (x > width / 2 ? 90 : 0));
            if (!PixelFormats.IsFloatingPoint(format))
            {
                pixels.AsSpan(i, size).Fill(value);
            }
            else if (size == 2)
            {
                BinaryPrimitives.WriteHalfLittleEndian(pixels.AsSpan(i), (Half)(value / 255f));
            }
            else
            {
                BinaryPrimitives.WriteSingleLittleEndian(pixels.AsSpan(i), value / 255f);
            }
        }

        return WrapJpegXrPixels(format, pixels, width, height);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXrCodestreamSeeds()
    {
        foreach (var (name, file) in GetJpegXrSeeds())
        {
            // The last byte of the GUID of the file, then its first codestream
            var codestream = file.AsSpan().IndexOf("WMPHOTO"u8);
            var prefix = file.AsSpan().IndexOf(JpegXrGuidPrefix);
            if (codestream >= 0 && prefix >= 0 && JpegXrFileFormats.IndexOf(file[prefix + 15]) is var index and >= 0)
            {
                yield return (name, [(byte)index, .. file.AsSpan(codestream)]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXrEncoderSeeds()
    {
        // The cases of the unit tests: each pixel format, lossless then lossy, with every overlap, subsampling and layout of tiles
        byte[] samples = [0, 40, 80, 60, 160, 52, 240, 17, 59, 51, 143, 185, 227, 13, 77, 61, 205, 33, 99, 48, 231, 7];
        for (var i = 0; i < JpegXrFormats.Length; i++)
        {
            yield return ($"{JpegXrFormats[i]}-lossless", [(byte)i, (byte)((i % 4 << 3) | (i % 8 << 5)), 0, (byte)i, (byte)(i * 5), (byte)(i * 3), .. samples]);
            yield return ($"{JpegXrFormats[i]}-lossy", [(byte)i, (byte)(1 | (i % 3 << 1) | (i % 4 << 3) | (i % 8 << 5)), (byte)(i * 8), (byte)(i * 3), (byte)(60 - i), (byte)(20 + i), .. samples]);
        }
    }
}
