using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.SnapshotTesting.Imaging.Fuzz;

/// <summary>
/// An image file is decoded twice, and one byte of the pixels of a frame of the second copy is changed. The exact comparison
/// of <see cref="ImageComparer"/>, which compares the rows in place, reports the same first different frame as a reference
/// that copies the pixels of every frame and compares them one by one, with 8-bit, 16-bit and floating-point samples.
/// </summary>
public static class SnapshotTestingImagingFuzzTargets
{
    // A larger image only makes an input slower: the comparison does not depend on the size
    private const long MaxPixels = 1 << 20;

    private const int NoIndex = int.MinValue;

    private static readonly PixelConversionOptions ConversionOptions = new() { DiscardIncompatibleColorProfile = true };

    private static readonly byte[][] Tokens =
    FuzzDictionary.Binary([
        "\u0089PNG\r\n\u001A\n", "IHDR", "IDAT", "IEND", "PLTE", "tRNS", "acTL", "fcTL", "fdAT", "iCCP",
        "GIF87a", "GIF89a", "NETSCAPE2.0", "!ù", ",", ";",
        "ÿØÿà", "ÿØÿÛ", "ÿÄ", "ÿÚ", "ÿÙ",
        "BM", "II*\0", "MM\0*", "qoif", "RIFF", "WEBPVP8L", "WEBPVP8 ", "WEBPVP8X",
        "v/1\u0001\u0002\0\0\0", "#?RADIANCE\n", "DDS ", "\u00ABKTX 20\u00BB\r\n\u001A\n", "P6\n", "P7\n", "8BPS",
        FuzzDictionary.Bytes(0, 0, 1, 0), FuzzDictionary.Bytes(0, 0, 2, 0),
        FuzzDictionary.Bytes(0), FuzzDictionary.Bytes(0xFF), FuzzDictionary.Bytes(0x80),
    ]);

    /// <summary>
    /// The input is a byte to XOR into the pixels (0 changes nothing), the position of the changed byte (4 bytes, big-endian:
    /// the frame is the position modulo the frame count), then the image file.
    /// </summary>
    [FuzzTarget("snapshot-image-comparer")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Compare(byte mask, ReadOnlySpan<byte> data)
    {
        var position = 0u;
        for (var i = 0; i < 4; i++)
        {
            position = position << 8 | FuzzReader.ReadByte(ref data);
        }

        var bytes = data.ToArray();
        DecodedSnapshot expected;
        try
        {
            // The size is read from the headers first: decoding a large image would spend the time of the input before the
            // comparison runs
            if (CountPixels(bytes) > MaxPixels)
                return;

            expected = DecodedSnapshot.Load(bytes);
        }
        catch (Exception ex) when (ex is ImageException or NotSupportedException)
        {
            return;
        }

        using (expected)
        {
            if (expected.Frames.Sum(static frame => (long)frame.Width * frame.Height) > MaxPixels)
                return;

            using var actual = DecodedSnapshot.Load(bytes);
            FuzzAssert.Equal(expected.Frames.Count, actual.Frames.Count, "Decoding the same file twice gives the same frames.");
            ChangeByte(actual, position, mask);

            Check<Rgba32>(expected, actual, mask);
            Check<Rgba64>(expected, actual, mask);
            Check<RgbaFloat>(expected, actual, mask);
        }
    }

    /// <summary>
    /// A PNM file has the same images when other bytes, such as padding, follow the last one. The input is the number of images
    /// (1 to 4), 3 bytes per image (its variant, its width and its height), the pixels of the images, then the other bytes.
    /// </summary>
    [FuzzTarget("snapshot-pnm-trailing-data")]
    [FuzzSeedSource(nameof(GetPnmSeeds))]
    [FuzzDictionary(nameof(PnmTokens))]
    internal static void ReadPnmFollowedByOtherBytes(ReadOnlySpan<byte> data)
    {
        var count = (FuzzReader.ReadByte(ref data) % 4) + 1;
        var headers = new (byte Variant, int Width, int Height)[count];
        for (var i = 0; i < count; i++)
        {
            headers[i] = (FuzzReader.ReadByte(ref data), (FuzzReader.ReadByte(ref data) % 16) + 1, (FuzzReader.ReadByte(ref data) % 16) + 1);
        }

        var file = new List<byte>();
        foreach (var (variant, width, height) in headers)
        {
            var (header, rowLength) = (variant % 5) switch
            {
                0 => ($"P4\n{width} {height}\n", (width + 7) / 8),
                1 => ($"P5\n{width} {height}\n255\n", width),
                2 => ($"P5\n{width} {height}\n65535\n", width * 2),
                3 => ($"P6 # comment\n{width} {height} 255\n", width * 3),
                _ => ($"P7\nWIDTH {width}\nHEIGHT {height}\nDEPTH 4\nMAXVAL 255\nTUPLTYPE RGB_ALPHA\nENDHDR\n", width * 4),
            };
            file.AddRange(Encoding.ASCII.GetBytes(header));
            for (var i = 0; i < rowLength * height; i++)
            {
                file.Add(FuzzReader.ReadByte(ref data));
            }

            // The white space between two images is optional
            if (variant >= 128)
            {
                file.Add((byte)'\n');
            }
        }

        var otherBytes = data.TrimStart(" \t\n\r\v\f"u8);
        if (otherBytes.StartsWith("P"u8))
            return;

        using var expected = DecodedSnapshot.Load([.. file]);
        using var actual = DecodedSnapshot.Load([.. file, .. data]);
        FuzzAssert.Equal(count, expected.Frames.Count, "Every image is decoded.");
        FuzzAssert.Equal(count, actual.Frames.Count, "The bytes after the images do not change the number of images.");
        FuzzAssert.Equal(-1, ReferenceIndexOfDifferentFrame<Rgba64>(expected, actual), "The bytes after the images do not change the pixels.");
    }

    private static readonly byte[][] PnmTokens = FuzzDictionary.Binary(["P1\n", "P2\n", "P4\n", "P5\n", "P6\n", "P7\n", "\n", "#", "\0\0\0\0", "ENDHDR\n"]);

    private static IEnumerable<(string Name, byte[] Data)> GetPnmSeeds()
    {
        yield return ("no-other-bytes", [0, 1, 1, 1, .. "abcd"u8]);
        yield return ("padding", [0, 1, 1, 1, .. "abcd\0\0"u8]);
        yield return ("text", [0, 3, 0, 0, .. "abcXYZ"u8]);
        yield return ("two-images", [1, 129, 1, 1, 4, 0, 0, .. "abcdefgh\0\0"u8]);
        yield return ("every-variant", [3, 0, 8, 1, 2, 0, 0, 131, 0, 0, 4, 0, 0, .. "abcdefghijklm\n\0"u8]);
        yield return ("another-image", [0, 1, 1, 1, .. "abcdP5\n1 1\n255\n"u8]);
    }

    /// <summary>Gets the number of pixels of every frame without decoding them, the way <see cref="DecodedSnapshot.Load(byte[])"/> splits the file.</summary>
    /// <exception cref="ImageException">The headers cannot be read.</exception>
    /// <exception cref="NotSupportedException">The library cannot read the file.</exception>
    private static long CountPixels(byte[] bytes)
    {
        var format = Image.DetectFormat(bytes.AsSpan(0, Math.Min(bytes.Length, Image.FormatDetectionPrefixLength)));
        if (DecodedSnapshot.IsCollection(format))
        {
            try
            {
                using var collection = ImageCollection.Load(bytes);
                var pixels = 0L;
                foreach (var entry in collection.Entries)
                {
                    pixels += (long)entry.Size.Width * entry.Size.Height;
                }

                return pixels;
            }
            catch (InvalidImageContentException) when (format is ImageFormat.Pnm)
            {
                // The images can be followed by other bytes, which the collection rejects. A pixel has at least one bit.
                return bytes.Length * 8L;
            }
        }

        var info = Image.Identify(bytes);
        return (long)info.Width * info.Height * Math.Max(1, info.FrameCount ?? 1);
    }

    private static void Check<TPixel>(DecodedSnapshot expected, DecodedSnapshot actual, byte mask)
        where TPixel : unmanaged, IEquatable<TPixel>
    {
        // The comparison under test runs first: if it disposed an image it shares with its source, the reference throws
        var index = Run(expected, actual, ImageComparer.IndexOfDifferentFrame<TPixel>);
        var referenceIndex = Run(expected, actual, ReferenceIndexOfDifferentFrame<TPixel>);
        FuzzAssert.True(index == referenceIndex, $"{typeof(TPixel).Name}: the in-place comparison gives {index} but the reference gives {referenceIndex}.");
        FuzzAssert.True(mask is not 0 || index is -1 or NoIndex, $"{typeof(TPixel).Name}: the frame {index} differs, but no pixel was changed.");
    }

    /// <summary>Gets the index of the first different frame, or <see cref="NoIndex"/> when the pixels cannot be converted.</summary>
    private static int Run(DecodedSnapshot expected, DecodedSnapshot actual, Func<DecodedSnapshot, DecodedSnapshot, int> indexOfDifferentFrame)
    {
        try
        {
            return indexOfDifferentFrame(expected, actual);
        }
        catch (UnsupportedImageFeatureException)
        {
            // Floating-point samples that are not numbers or out of the range of the target pixels
            return NoIndex;
        }
    }

    /// <summary>The comparison before the rows were compared in place: every image is converted, and every frame is copied.</summary>
    private static int ReferenceIndexOfDifferentFrame<TPixel>(DecodedSnapshot expected, DecodedSnapshot actual)
        where TPixel : unmanaged, IEquatable<TPixel>
    {
        var expectedImages = new List<Image<TPixel>>();
        var actualImages = new List<Image<TPixel>>();
        try
        {
            // A conversion that throws leaves the images converted before it in the lists, which the finally block disposes
            foreach (var image in expected.Images)
            {
                expectedImages.Add(image.CloneAs<TPixel>(ConversionOptions));
            }

            foreach (var image in actual.Images)
            {
                actualImages.Add(image.CloneAs<TPixel>(ConversionOptions));
            }

            var expectedFrames = GetFrames(expectedImages);
            var actualFrames = GetFrames(actualImages);
            for (var i = 0; i < expectedFrames.Count; i++)
            {
                var expectedFrame = expectedFrames[i];
                var actualFrame = actualFrames[i];
                var expectedData = new TPixel[checked(expectedFrame.Width * expectedFrame.Height)];
                var actualData = new TPixel[expectedData.Length];
                expectedFrame.CopyPixelDataTo(expectedData);
                actualFrame.CopyPixelDataTo(actualData);
                for (var j = 0; j < expectedData.Length; j++)
                {
                    if (!NormalizeTransparentPixel(expectedData[j]).Equals(NormalizeTransparentPixel(actualData[j])))
                        return i;
                }
            }

            return -1;
        }
        finally
        {
            foreach (var image in expectedImages.Concat(actualImages))
            {
                image.Dispose();
            }
        }
    }

    private static List<ImageFrame<TPixel>> GetFrames<TPixel>(List<Image<TPixel>> images)
        where TPixel : unmanaged
    {
        var frames = new List<ImageFrame<TPixel>>();
        foreach (var image in images)
        {
            foreach (var frame in image.Frames)
            {
                frames.Add((ImageFrame<TPixel>)frame);
            }
        }

        return frames;
    }

    private static TPixel NormalizeTransparentPixel<TPixel>(TPixel pixel)
        where TPixel : unmanaged
    {
        return pixel switch
        {
            Rgba32 { A: 0 } => default,
            Rgba64 { A: 0 } => default,
            RgbaFloat { A: 0 } => default,
            _ => pixel,
        };
    }

    private static void ChangeByte(DecodedSnapshot snapshot, uint position, byte mask)
    {
        var frames = snapshot.Frames;
        var frame = frames[(int)(position % (uint)frames.Count)];
        frame.ProcessPixelBytes((Offset: position / (uint)frames.Count, Mask: mask), static (pixels, state) =>
        {
            var length = (long)pixels.RowLength * pixels.Height;
            if (length is 0)
                return;

            var offset = state.Offset % length;
            pixels.GetRowSpan((int)(offset / pixels.RowLength))[(int)(offset % pixels.RowLength)] ^= state.Mask;
        });
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        var assembly = typeof(SnapshotTestingImagingFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Seeds/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var file = buffer.ToArray();
            var seedName = name["Seeds/".Length..].Replace('.', '-');
            yield return CreateSeed(seedName + "-unchanged", mask: 0, position: 0, file);
            yield return CreateSeed(seedName + "-first-byte", mask: 1, position: 0, file);
            yield return CreateSeed(seedName + "-last-frame", mask: 0x80, position: 0x00FF_FFFF, file);
        }

        // A transparent pixel at (0, 0): changing the color it hides keeps the images equal, changing its alpha does not
        using (var transparent = new Image<Rgba32>(4, 3, new Rgba32(1, 2, 3)))
        {
            transparent.Frames[0][0, 0] = new Rgba32(10, 20, 30, 0);
            var file = Encode(transparent, new PngEncoder());
            yield return CreateSeed("transparent-hidden-color", mask: 0x40, position: 0, file);
            yield return CreateSeed("transparent-alpha", mask: 1, position: 3, file);
        }

        using (var sixteenBit = new Image<Rgba64>(3, 2, new Rgba64(0x1234, 0x5678, 0x9ABC, 0xFFFF)))
        {
            yield return CreateSeed("rgba64-low-byte", mask: 1, position: 40, Encode(sixteenBit, new PngEncoder()));
        }

        using (var floats = new Image<RgbaFloat>(3, 2, new RgbaFloat(1.5f, 0.25f, 1e-6f, 1)))
        {
            var file = Encode(floats, new TiffEncoder());
            yield return CreateSeed("floats-low-byte", mask: 1, position: 40, file);
            yield return CreateSeed("floats-high-byte", mask: 0x80, position: 43, file);
        }

        using (var rgb = new Image<Rgb24>(3, 2, new Rgb24(4, 5, 6)))
        {
            yield return CreateSeed("rgb24-last-byte", mask: 1, position: 17, Encode(rgb, new BmpEncoder()));
        }

        // Samples outside [0, 1]: the change of a bit of the mantissa is only visible with floating-point pixels
        using (var highDynamicRange = new Image<RgbaFloat>(3, 2, new RgbaFloat(2, -1, 0.5f, 1)))
        {
            yield return CreateSeed("exr-unchanged", mask: 0, position: 0, Encode(highDynamicRange, new OpenExrEncoder()));
            yield return CreateSeed("exr-low-byte", mask: 1, position: 16, Encode(highDynamicRange, new OpenExrEncoder()));
            yield return CreateSeed("ktx2-low-byte", mask: 1, position: 16, Encode(highDynamicRange, new Ktx2Encoder()));
            yield return CreateSeed("dds-high-byte", mask: 0x40, position: 3, Encode(highDynamicRange, new DdsEncoder()));
        }

        using (var hdr = new Image<RgbaFloat>(3, 2, new RgbaFloat(2, 4, 0.5f, 1)))
        {
            yield return CreateSeed("hdr-low-byte", mask: 1, position: 4, Encode(hdr, new RadianceEncoder()));
        }

        using (var rgb = new Image<Rgb24>(3, 2, new Rgb24(4, 5, 6)))
        {
            var file = Encode(rgb, new PnmEncoder());
            yield return CreateSeed("pnm-second-image", mask: 1, position: 1, [.. file, .. file]);
            yield return CreateSeed("pnm-padding", mask: 1, position: 1, [.. file, .. file, 0, 0]);
        }

        using (var animation = new Image<Rgba32>(2, 2, new Rgba32(7, 8, 9)))
        {
            animation.Frames[0].Metadata.Duration = FrameDuration.FromMilliseconds(100);
            animation.AppendFrame().Metadata.Duration = FrameDuration.FromMilliseconds(100);
            animation.AppendFrame().Metadata.Duration = FrameDuration.FromMilliseconds(100);
            var file = Encode(animation, new PngEncoder());
            yield return CreateSeed("animation-last-frame", mask: 0x20, position: 2, file);
            yield return CreateSeed("animation-first-frame", mask: 0x20, position: 3, file);
        }
    }

    private static (string Name, byte[] Data) CreateSeed(string name, byte mask, uint position, byte[] file)
        => new(name, (byte[])[mask, (byte)(position >> 24), (byte)(position >> 16), (byte)(position >> 8), (byte)position, .. file]);

    private static byte[] Encode(Image image, ImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }
}
