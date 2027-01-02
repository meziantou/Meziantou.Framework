using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The layers of JPEG XL images (<see cref="JpegXlLayeredImage"/>) and the animations written as the regions that change
/// (<see cref="JpegXlEncoder.OptimizeFrames"/>):
/// <list type="bullet">
/// <item><description><c>imaging-jxl-layers</c>: layers of any size, position, blend mode and name, written with any setting, are read back with their geometry, their names and, for lossless output, their samples; the image they make has the size of the canvas.</description></item>
/// <item><description><c>imaging-jxl-layers-load</c>: the layers of any input are read or rejected with the documented exceptions; layers that are read are written again losslessly and read back the same (a document round trip).</description></item>
/// <item><description><c>imaging-jxl-truncated</c>: the renderings of a file that ends early are intermediate, then the truncation is reported; a whole file has no rendering after its frame, which is the one an eager load gives.</description></item>
/// <item><description><c>imaging-jxl-optimized-animation</c>: an animation written as the regions that change decodes to its frames exactly.</description></item>
/// <item><description><c>imaging-jxl-groups</c>: a lossless image of several groups, progressive or not, decodes exactly, and its file does not depend on the number of workers.</description></item>
/// </list>
/// </summary>
public static partial class ImagingFuzzTargets
{
    // The bytes of the settings and of the layers, and the tokens of the codestream and of its frame headers.
    private static byte[][] JpegXlLayerTokens =>
    FuzzDictionary.Binary([
        .. Tokens, "ÿ\u000A", "\0\0\0\u000CJXL \r\n\u0087\n", "ftypjxl ", "jxlp", "jxll", "jxlc", "\u0080", "ÿ", "þ", "\u0081",
    ]);

    // Small images: a file that declares a large one fails at the limits instead of allocating
    private static readonly ImageConfiguration JpegXlLayerConfiguration = new()
    {
        Limits = new ImageResourceLimits { MaxEncodedBytes = 4 * 1024 * 1024, MaxFramePixels = 1 << 20, MaxTotalPixels = 1 << 22, MaxMetadataBytes = 1 << 20 },
    };

    private static readonly PixelFormat[] JpegXlLayerFormats = [PixelFormat.Rgba32, PixelFormat.Rgb24, PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.Rgba64, PixelFormat.Bgra32];

    /// <summary>
    /// Reads the settings (a byte of pixel format, a byte of effort with the progressive, lossy and quality bits, the width
    /// and the height of the canvas, a layer count), then for each layer its width, height, signed offsets, blend mode and
    /// name length, then the bytes of the pixels; writes the layers, reads them back and checks them.
    /// </summary>
    [FuzzTarget("imaging-jxl-layers")]
    [FuzzSeedSource(nameof(GetJpegXlLayersSeeds))]
    [FuzzDictionary(nameof(JpegXlLayerTokens))]
    internal static void JpegXlLayersTarget(ReadOnlySpan<byte> data)
    {
        var format = JpegXlLayerFormats[FuzzReader.ReadByte(ref data) % JpegXlLayerFormats.Length];
        var settings = FuzzReader.ReadByte(ref data);
        var lossy = (settings & 0x20) != 0;
        var encoder = new JpegXlEncoder
        {
            Effort = (settings & 0x0F) % 10,
            Progressive = (settings & 0x10) != 0,
            Compression = lossy ? JpegXlCompression.Lossy : JpegXlCompression.Lossless,
            Quality = (settings & 0x40) != 0 ? 95 : 40,
        };
        var width = 1 + (FuzzReader.ReadByte(ref data) % 40);
        var height = 1 + (FuzzReader.ReadByte(ref data) % 40);
        var count = 1 + (FuzzReader.ReadByte(ref data) % 3);
        using var document = new JpegXlLayeredImage(width, height, JpegXlLayerConfiguration);
        var layers = new (int Width, int Height, Point Offset, JpegXlBlendMode Mode, string? Name)[count];
        for (var i = 0; i < count; i++)
        {
            var layerWidth = 1 + (FuzzReader.ReadByte(ref data) % 48);
            var layerHeight = 1 + (FuzzReader.ReadByte(ref data) % 48);
            var offset = new Point((sbyte)FuzzReader.ReadByte(ref data) % 50, (sbyte)FuzzReader.ReadByte(ref data) % 50);
            var mode = (JpegXlBlendMode)(FuzzReader.ReadByte(ref data) % 5);
            var nameLength = FuzzReader.ReadByte(ref data) % 4;
            layers[i] = (layerWidth, layerHeight, offset, mode, nameLength == 0 ? null : new string((char)('a' + i), nameLength));
        }

        foreach (var layer in layers)
        {
            using var image = CreateLayerImage(format, layer.Width, layer.Height, data);
            document.AddLayer(image, layer.Offset, layer.Mode, layer.Name);
            data = data.Length > 1 ? data[1..] : data;
        }

        using var stream = new MemoryStream();
        document.Save(stream, encoder);
        var encoded = stream.ToArray();
        using var decoded = JpegXlLayeredImage.Load(encoded, JpegXlLayerConfiguration);
        FuzzAssert.Equal(document.Size, decoded.Size, "The size of the canvas");
        FuzzAssert.Equal(count, decoded.Layers.Count, "The number of layers");
        for (var i = 0; i < count; i++)
        {
            var (expected, actual) = (document.Layers[i], decoded.Layers[i]);
            FuzzAssert.Equal((expected.Offset, expected.BlendMode, expected.Name, expected.Image.Size), (actual.Offset, actual.BlendMode, actual.Name, actual.Image.Size), $"The description of layer {i}");
            if (!lossy)
            {
                FuzzAssert.True(GetRgba64Bytes(expected.Image).AsSpan().SequenceEqual(GetRgba64Bytes(actual.Image)), $"The samples of the lossless layer {i}");
            }
        }

        using var composite = Image.Load(encoded, new ImageDecodeOptions { Configuration = JpegXlLayerConfiguration });
        FuzzAssert.Equal((document.Size, 1), (composite.Size, composite.Frames.Count), "The image the layers make");
    }

    /// <summary>Reads the layers of any input; the layers that are read are written again losslessly and read back the same.</summary>
    [FuzzTarget("imaging-jxl-layers-load", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetJpegXlLayersLoadSeeds))]
    [FuzzDictionary(nameof(JpegXlLayerTokens))]
    internal static void JpegXlLayersLoadTarget(ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        JpegXlLayeredImage? document = null;
        try
        {
            try
            {
                document = JpegXlLayeredImage.Load(input, JpegXlLayerConfiguration);
            }
            catch (Exception exception) when (IsDocumented(exception))
            {
                return;
            }

            FuzzAssert.True(document.Layers.Count > 0, "A layered image has a layer");
            if (document.Layers.Any(layer => PixelFormats.IsFloatingPoint(layer.Image.PixelFormat)))
                return;

            using var stream = new MemoryStream();
            document.Save(stream, new JpegXlEncoder { Effort = input.Length % 4, MetadataHandling = MetadataHandling.Strip });
            using var decoded = JpegXlLayeredImage.Load(stream.ToArray(), JpegXlLayerConfiguration);
            FuzzAssert.Equal((document.Size, document.Layers.Count), (decoded.Size, decoded.Layers.Count), "The canvas and the layers written again");
            for (var i = 0; i < document.Layers.Count; i++)
            {
                var (expected, actual) = (document.Layers[i], decoded.Layers[i]);
                FuzzAssert.Equal((expected.Offset, expected.BlendMode, expected.Name, expected.Image.Size), (actual.Offset, actual.BlendMode, actual.Name, actual.Image.Size), $"The description of layer {i} written again");
                FuzzAssert.True(GetRgba64Bytes(expected.Image).AsSpan().SequenceEqual(GetRgba64Bytes(actual.Image)), $"The samples of layer {i} written again");
            }
        }
        finally
        {
            document?.Dispose();
        }
    }

    /// <summary>
    /// Reads the length that is kept (two bytes, a fraction of the file), then a file: the renderings of its first frame are
    /// read up to the frame or to an error.
    /// </summary>
    [FuzzTarget("imaging-jxl-truncated", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetJpegXlTruncatedSeeds))]
    [FuzzDictionary(nameof(JpegXlLayerTokens))]
    internal static void JpegXlTruncatedTarget(byte fractionByte1, byte fractionByte2, ReadOnlySpan<byte> data)
    {
        var fraction = (fractionByte1 << 8) | fractionByte2;
        var input = data[..(int)((long)data.Length * fraction / ushort.MaxValue)].ToArray();
        if (Image.DetectFormat(input) != ImageFormat.JpegXl)
            return;

        var conversion = new PixelConversionOptions { DiscardIncompatibleColorProfile = true, OutOfRangeSamples = OutOfRangeSampleHandling.Clip };
        byte[]? frame = null;
        try
        {
            using var reader = Image.OpenReader<Rgba64>(new MemoryStream(input), new ImageReaderOptions { Configuration = JpegXlLayerConfiguration, Conversion = conversion });
            using var image = new Image<Rgba64>(reader.Info.Width, reader.Info.Height);
            var passes = 0;
            while (reader.ReadFrameRefinementInto(image) is { } refinement)
            {
                FuzzAssert.Equal(reader.Info.Size, image.Size, "The size of a rendering");
                FuzzAssert.True(refinement.CompletedPasses >= passes, "A rendering has the passes of the one before");
                passes = refinement.CompletedPasses;
                if (refinement.IsFinal)
                {
                    frame = GetFrameBytes(image, 0);
                    break;
                }
            }
        }
        catch (Exception exception) when (IsDocumented(exception))
        {
        }

        if (frame is null)
            return;

        try
        {
            using var eager = Image.Load<Rgba64>(input, new ImageDecodeOptions { Configuration = JpegXlLayerConfiguration, Conversion = conversion });
            FuzzAssert.True(GetFrameBytes(eager, 0).AsSpan().SequenceEqual(frame), "The frame that follows the renderings");
        }
        catch (Exception exception) when (IsDocumented(exception))
        {
            // What follows the first frame is invalid
        }
    }

    /// <summary>Writes the frames of an image (<see cref="CreateImage"/>, integer pixel formats) as the regions that change, and decodes them exactly.</summary>
    [FuzzTarget("imaging-jxl-optimized-animation")]
    [FuzzSeedSource(nameof(GetJpegXlOptimizedAnimationSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void JpegXlOptimizedAnimationTarget(byte effort, ReadOnlySpan<byte> data)
    {
        using var image = CreateImage(ref data, maxSide: 24);
        if (PixelFormats.IsFloatingPoint(image.PixelFormat) || image.PixelFormat == PixelFormat.Bgr565)
            return;

        image.RemovePosterFrame();
        foreach (var frame in image.Frames)
        {
            frame.Metadata.Duration = new FrameDuration(1, 10);
        }

        using var stream = new MemoryStream();
        image.Save(stream, new JpegXlEncoder { OptimizeFrames = true, Effort = effort % 10, Progressive = (effort & 0x10) != 0 });
        using var decoded = Image.Load(stream.ToArray());
        FuzzAssert.Equal((image.Size, image.Frames.Count), (decoded.Size, decoded.Frames.Count), "The size and the frames of the animation");
        using var expected = image.CloneAs<Rgba64>(new PixelConversionOptions { DiscardIncompatibleColorProfile = true });
        using var actual = decoded.CloneAs<Rgba64>(new PixelConversionOptions { DiscardIncompatibleColorProfile = true });
        for (var i = 0; i < image.Frames.Count; i++)
        {
            FuzzAssert.True(GetFrameBytes(expected, i).AsSpan().SequenceEqual(GetFrameBytes(actual, i)), $"The samples of frame {i}");
        }
    }

    /// <summary>
    /// Reads the settings (a byte of pixel format, a byte of effort with the progressive bit, two bytes for each side), then the
    /// bytes of the pixels, which are repeated: writes an image larger than a group without loss, with one worker and with
    /// several, and decodes it.
    /// </summary>
    [FuzzTarget("imaging-jxl-groups")]
    [FuzzSeedSource(nameof(GetJpegXlGroupsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void JpegXlGroupsTarget(ReadOnlySpan<byte> data)
    {
        // At most 160,000 pixels: a side longer than a group, and an image that several workers share (65,536 pixels)
        const int MaxPixels = 160_000;
        var format = JpegXlLayerFormats[FuzzReader.ReadByte(ref data) % JpegXlLayerFormats.Length];
        var settings = FuzzReader.ReadByte(ref data);
        var width = 1 + (((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data)) % 2100);
        var height = 1 + (((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data)) % Math.Min(2100, MaxPixels / width));
        var encoder = new JpegXlEncoder { Effort = (settings & 0x0F) % 6, Progressive = (settings & 0x10) != 0 };
        byte[]? file = null;
        foreach (var workers in (ReadOnlySpan<int>)[1, 4])
        {
            using var image = CreateLayerImage(format, width, height, data, new ImageConfiguration { MaxDegreeOfParallelism = workers });
            using var stream = new MemoryStream();
            image.Save(stream, encoder);
            var encoded = stream.ToArray();
            FuzzAssert.True(file is null || file.AsSpan().SequenceEqual(encoded), "The file written by several workers is the one of one worker");
            file = encoded;
        }

        using var source = CreateLayerImage(format, width, height, data);
        using var decoded = Image.Load(file);
        FuzzAssert.Equal(source.Size, decoded.Size, "The size of the image");
        FuzzAssert.True(GetRgba64Bytes(source).AsSpan().SequenceEqual(GetRgba64Bytes(decoded)), "The samples of the image");
    }

    /// <summary>
    /// Reads the settings (a byte of effort with the progressive, gray and quality bits, the width and the height, a count of
    /// changes), then the changes (a position in two bytes and the bits that change), then the bytes of the pixels, which are
    /// repeated: writes a lossy image of more than two rows of groups, whose rows are stored while its groups are decoded, and
    /// checks that they are the ones of the whole frame, which the layers keep; then changes the file, which has the same
    /// pixels or the same error with one worker and with several.
    /// </summary>
    [FuzzTarget("imaging-jxl-lossy-rows")]
    [FuzzSeedSource(nameof(GetJpegXlLossyRowsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void JpegXlLossyRowsTarget(ReadOnlySpan<byte> data)
    {
        var settings = FuzzReader.ReadByte(ref data);
        var width = 257 + FuzzReader.ReadByte(ref data);

        // The rows are stored while the groups are decoded when at least 131,072 pixels are after the second row of groups
        var height = 512 + (131_072 / width) - 8 + FuzzReader.ReadByte(ref data);
        Span<(int Position, byte Bits)> changes = stackalloc (int, byte)[FuzzReader.ReadByte(ref data) % 4];
        foreach (ref var change in changes)
        {
            change = ((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data));
        }

        byte[] file;
        using (var image = CreateLayerImage((settings & 0x20) != 0 ? PixelFormat.Gray8 : PixelFormat.Rgb24, width, height, data))
        using (var stream = new MemoryStream())
        {
            image.Save(stream, new JpegXlEncoder
            {
                Compression = JpegXlCompression.Lossy,
                Effort = 1 + ((settings & 0x0F) % 4),
                Progressive = (settings & 0x10) != 0,
                Quality = (settings & 0x40) != 0 ? 95 : 40,
            });
            file = stream.ToArray();
        }

        using (var layers = JpegXlLayeredImage.Load(file))
        using (var decoded = Image.Load(file))
        {
            FuzzAssert.True(GetFrameBytes(layers.Layers[0].Image, 0).AsSpan().SequenceEqual(GetFrameBytes(decoded, 0)), "The rows are the ones of the whole frame");
        }

        foreach (var (position, bits) in changes)
        {
            file[(int)((long)position * file.Length / 65536)] ^= bits;
        }

        var expected = DecodeWithWorkers(file, 1);
        var actual = DecodeWithWorkers(file, 4);
        FuzzAssert.Equal(expected.Error, actual.Error, "The error of several workers is the one of one worker");
        FuzzAssert.True(expected.Pixels.AsSpan().SequenceEqual(actual.Pixels), "The pixels of several workers are the ones of one worker");

        static (string? Error, byte[] Pixels) DecodeWithWorkers(byte[] file, int workers)
        {
            try
            {
                using var image = Image.Load(file, new ImageDecodeOptions
                {
                    Configuration = new ImageConfiguration
                    {
                        MaxDegreeOfParallelism = workers,
                        Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 64 * 1024 * 1024 },
                    },
                });
                return (null, GetFrameBytes(image, 0));
            }
            catch (ImageException exception)
            {
                return (exception.GetType().Name + ": " + exception.Message, []);
            }
        }
    }

    /// <summary>
    /// The input is the settings (the effort, whether the file is progressive and the samples have 16 bits, how the values are
    /// laid out), the size of the image on 4 bytes, then the alpha samples, which are repeated: writes a lossy image with this
    /// alpha channel, with one worker and with several, and checks that the two files are the same and that the alpha channel
    /// is the one of the image.
    /// </summary>
    [FuzzTarget("imaging-jxl-lossy-alpha")]
    [FuzzSeedSource(nameof(GetJpegXlLossyAlphaSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void JpegXlLossyAlphaTarget(ReadOnlySpan<byte> data)
    {
        var settings = FuzzReader.ReadByte(ref data);
        var width = 1 + (((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data)) % 600);
        var height = 1 + (((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data)) % 600);
        var layout = settings >> 6;
        var is16Bits = (settings & 0x20) != 0;
        var alpha = new ushort[width * height];
        for (var i = 0; i < alpha.Length && !data.IsEmpty; i++)
        {
            var x = i % width;
            var y = i / width;

            // The values one after the other, in runs, in squares beside groups of one value, or the sum of a row and a column
            var value = layout switch
            {
                0 => data[i % data.Length],
                1 => data[(i / 37) % data.Length],
                2 => x < 256 ? data[((x / 16) + (y / 16 * 5)) % data.Length] : data[0],
                _ => data[x % data.Length] + data[y % data.Length],
            };
            alpha[i] = is16Bits ? (ushort)((value * 257) + (layout == 3 ? x : 0)) : (ushort)((value & 0xFF) * 257);
        }

        var expected = Encode(1);
        FuzzAssert.True(expected.AsSpan().SequenceEqual(Encode(4)), "The file of several workers is the one of one worker");
        using var decoded = Image.Load<Rgba64>(expected);
        var pixels = new Rgba64[alpha.Length];
        decoded.Frames[0].CopyPixelDataTo(pixels);
        for (var i = 0; i < alpha.Length; i++)
        {
            FuzzAssert.True(pixels[i].A == alpha[i], "The alpha channel is exact");
        }

        byte[] Encode(int workers)
        {
            var source = new Rgba64[alpha.Length];
            for (var i = 0; i < source.Length; i++)
            {
                source[i] = new Rgba64(20000, 30000, 40000, alpha[i]);
            }

            var configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers };
            using var wide = Image.ImportPixelData<Rgba64>(source, width, height, configuration: configuration);
            using var narrow = is16Bits ? null : wide.CloneAs<Rgba32>();
            using var stream = new MemoryStream();
            ((Image?)narrow ?? wide).Save(stream, new JpegXlEncoder
            {
                Compression = JpegXlCompression.Lossy,
                Effort = (settings & 0x0F) % 10,
                Progressive = (settings & 0x10) != 0,
            });
            return stream.ToArray();
        }
    }

    /// <summary>
    /// The input is the settings (the effort, whether the file is progressive, the quality), the pixel format, the size of the
    /// image on 4 bytes, the colors of the page and of a panel, then shapes (a size, a color, the coverage of their pixels) and
    /// the places where they are drawn: the lossy encoder stores the shapes that are on plain backgrounds once, as patches.
    /// Checks that the file does not depend on the workers, that it is read with the default limits, that the rows are the ones
    /// of the whole frame, that the alpha channel is exact and that no shape is missing or misplaced.
    /// </summary>
    [FuzzTarget("imaging-jxl-lossy-patches")]
    [FuzzSeedSource(nameof(GetJpegXlLossyPatchesSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void JpegXlLossyPatchesTarget(ReadOnlySpan<byte> data)
    {
        var settings = FuzzReader.ReadByte(ref data);
        var format = JpegXlLayerFormats[FuzzReader.ReadByte(ref data) % JpegXlLayerFormats.Length];
        var width = 1 + (((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data)) % 700);
        var height = 1 + (((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data)) % 700);
        var pixels = CreateShapes(width, height, data);
        var quality = (settings >> 5) switch { 0 => 10, 1 => 30, 2 => 50, 3 => 60, 4 => 75, 5 => 90, 6 => 97, _ => 100 };

        var file = Encode(1);
        FuzzAssert.True(file.AsSpan().SequenceEqual(Encode(4)), "The file of several workers is the one of one worker");
        using var source = Create(1);
        using var decoded = Image.Load(file);
        FuzzAssert.Equal((source.Size, 1), (decoded.Size, decoded.Frames.Count), "The size and the frames of the image");
        using (var layers = JpegXlLayeredImage.Load(file))
        {
            FuzzAssert.True(GetFrameBytes(layers.Layers[0].Image, 0).AsSpan().SequenceEqual(GetFrameBytes(decoded, 0)), "The rows are the ones of the whole frame");
        }

        var expected = GetPixels(source);
        var actual = GetPixels(decoded);
        var sums = new double[((width + 7) / 8) * ((height + 7) / 8)];
        for (var i = 0; i < expected.Length; i++)
        {
            FuzzAssert.True(expected[i].A == actual[i].A, "The alpha channel is exact");
            sums[(i / width / 8 * ((width + 7) / 8)) + (i % width / 8)] += GetLuma(expected[i]) - GetLuma(actual[i]);
        }

        // The mean of a block of 8x8 pixels: what a missing shape changes
        if (quality >= 50)
        {
            foreach (var sum in sums)
            {
                FuzzAssert.True(Math.Abs(sum) <= 64 * 32, $"The mean luma of a block of 8x8 pixels differs by {sum / 64:F1} of 255");
            }
        }

        static Rgba64[] GetPixels(Image image)
        {
            using var converted = image.CloneAs<Rgba64>(new PixelConversionOptions { DiscardIncompatibleColorProfile = true });
            var result = new Rgba64[image.Width * image.Height];
            converted.Frames[0].CopyPixelDataTo(result);
            return result;
        }

        static double GetLuma(Rgba64 pixel) => ((pixel.R * 0.3) + (pixel.G * 0.6) + (pixel.B * 0.1)) / 257;

        Image Create(int workers)
        {
            using var image = Image.ImportPixelData<Rgba32>(pixels, width, height, configuration: new ImageConfiguration { MaxDegreeOfParallelism = workers });
            var flatten = new PixelConversionOptions { BackgroundColor = new Rgba64(65535, 65535, 65535, 65535) };
            return format switch
            {
                PixelFormat.Rgb24 => image.CloneAs<Rgb24>(flatten),
                PixelFormat.Gray8 => image.CloneAs<Gray8>(flatten),
                PixelFormat.Gray16 => image.CloneAs<Gray16>(flatten),
                PixelFormat.Rgba64 => image.CloneAs<Rgba64>(),
                PixelFormat.Bgra32 => image.CloneAs<Bgra32>(),
                _ => image.Clone(),
            };
        }

        byte[] Encode(int workers)
        {
            using var image = Create(workers);
            using var stream = new MemoryStream();
            image.Save(stream, new JpegXlEncoder
            {
                Compression = JpegXlCompression.Lossy,
                Effort = (settings & 0x0F) % 10,
                Progressive = (settings & 0x10) != 0,
                Quality = quality,
            });
            return stream.ToArray();
        }
    }

    // A page and a panel of plain colors, and shapes drawn again and again: a count of shapes, then for each its size, its
    // color and its coverage (repeated), then the places, in two bytes, a third one being the shape and the step to the next copies
    private static Rgba32[] CreateShapes(int width, int height, ReadOnlySpan<byte> data)
    {
        var pixels = new Rgba32[width * height];
        var page = ReadColor(ref data);
        var panel = ReadColor(ref data);
        var panelWidth = FuzzReader.ReadByte(ref data) * width / 255;
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = i % width < panelWidth ? panel : page;
        }

        var shapes = new (int Width, int Height, Rgba32 Color, byte[] Coverage)[1 + (FuzzReader.ReadByte(ref data) % 8)];
        for (var i = 0; i < shapes.Length; i++)
        {
            var shapeWidth = 1 + (FuzzReader.ReadByte(ref data) % 40);
            var shapeHeight = 1 + (FuzzReader.ReadByte(ref data) % 40);
            var color = ReadColor(ref data);
            var length = Math.Min(FuzzReader.ReadByte(ref data) % 64, data.Length);
            var coverage = data[..length].ToArray();
            data = data[length..];
            shapes[i] = (shapeWidth, shapeHeight, color, coverage.Length == 0 ? [255] : coverage);
        }

        for (var places = 0; places < 256 && !data.IsEmpty; places++)
        {
            var left = FuzzReader.ReadByte(ref data) * width / 256;
            var top = FuzzReader.ReadByte(ref data) * height / 256;
            var repeat = FuzzReader.ReadByte(ref data);
            var shape = shapes[(repeat & 7) % shapes.Length];
            for (var copy = 0; copy <= repeat >> 4; copy++)
            {
                for (var y = 0; y < shape.Height && top + y < height; y++)
                {
                    for (var x = 0; x < shape.Width && left + x < width; x++)
                    {
                        var coverage = shape.Coverage[((y * shape.Width) + x) % shape.Coverage.Length];
                        ref var pixel = ref pixels[((top + y) * width) + left + x];
                        pixel = new Rgba32(Mix(pixel.R, shape.Color.R, coverage), Mix(pixel.G, shape.Color.G, coverage), Mix(pixel.B, shape.Color.B, coverage), Mix(pixel.A, shape.Color.A, coverage));
                    }
                }

                left += shape.Width + 1 + ((repeat >> 3) & 1);
            }
        }

        return pixels;

        static byte Mix(byte from, byte to, byte coverage) => (byte)(((from * (255 - coverage)) + (to * coverage) + 127) / 255);

        static Rgba32 ReadColor(ref ReadOnlySpan<byte> data)
        {
            var (red, green, blue, alpha) = (FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data));
            return new Rgba32(red, green, blue, alpha < 128 ? (byte)255 : alpha);
        }
    }

    private static Image CreateLayerImage(PixelFormat format, int width, int height, ReadOnlySpan<byte> pixels, ImageConfiguration? configuration = null) => format switch
    {
        PixelFormat.Rgba32 => Create<Rgba32>(pixels, width, height, configuration),
        PixelFormat.Rgb24 => Create<Rgb24>(pixels, width, height, configuration),
        PixelFormat.Gray8 => Create<Gray8>(pixels, width, height, configuration),
        PixelFormat.Gray16 => Create<Gray16>(pixels, width, height, configuration),
        PixelFormat.Rgba64 => Create<Rgba64>(pixels, width, height, configuration),
        PixelFormat.Bgra32 => Create<Bgra32>(pixels, width, height, configuration),
        _ => throw new InvalidOperationException("The format is not listed."),
    };

    /// <summary>Gets the samples of an image as 16-bit RGBA, for a comparison: a gray profile is dropped from the copy.</summary>
    private static byte[] GetRgba64Bytes(Image image)
    {
        using var converted = image.CloneAs<Rgba64>(new PixelConversionOptions { DiscardIncompatibleColorProfile = true });
        return GetFrameBytes(converted, 0);
    }

    private static byte[] GetFrameBytes(Image image, int frame)
    {
        var bytes = new byte[image.Width * image.Height * PixelFormats.GetBytesPerPixel(image.PixelFormat)];
        image.Frames[frame].CopyPixelBytesTo(bytes);
        return bytes;
    }

    /// <summary>Lossy files whose shapes are patches: one group, then several ones whose rows are stored while they are decoded.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlPatchesSeeds()
    {
        foreach (var (name, width, height) in new[] { ("patches", 150, 120), ("patches-rows", 300, 1000) })
        {
            using var image = CreateShapesSeedImage(width, height);
            yield return EncodeSeed(name, image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Effort = 1 });
        }
    }

    private static Image<Rgb24> CreateShapesSeedImage(int width, int height)
    {
        var (_, data) = GetJpegXlLossyPatchesSeeds().First();
        using var image = Image.ImportPixelData<Rgba32>(CreateShapes(width, height, data.AsSpan(6)), width, height);
        return image.CloneAs<Rgb24>();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlLossyPatchesSeeds()
    {
        // Black letters on a white page, with a gray panel; white letters on a dark page; translucent ones; several groups
        byte[] page = [255, 255, 255, 0, 240, 240, 245, 0, 60];
        byte[] dark = [30, 30, 30, 0, 50, 60, 80, 0, 120];
        byte[] letters = [2, 5, 8, 20, 20, 20, 0, 11, 255, 255, 0, 0, 255, 130, 0, 0, 255, 90, 255, 7, 9, 200, 30, 40, 0, 7, 255, 0, 0, 255, 40, 255, 0, 30, 16, 60, 120, 220, 0, 0];
        byte[] places = [5, 10, 0xF0, 5, 30, 0xF1, 90, 30, 0xF0, 100, 60, 0xF1, 20, 90, 0xF8, 120, 100, 0x12, 10, 150, 0xF9, 130, 150, 0x52, 5, 200, 0xF0, 100, 220, 0xF1];
        yield return ("page", [0x45, 1, 0, 199, 0, 149, .. page, .. letters, .. places]);
        yield return ("dark-fast", [0x81, 0, 0, 180, 0, 160, .. dark, .. letters, .. places]);
        yield return ("gray", [0xA5, 2, 0, 255, 0, 120, .. page, .. letters, .. places]);
        yield return ("gray16-progressive", [0x53, 3, 0, 200, 0, 140, .. page, .. letters, .. places]);
        yield return ("translucent", [0x65, 4, 0, 199, 0, 149, 255, 255, 255, 200, 20, 30, 40, 150, 99, .. letters, .. places]);
        yield return ("groups", [0xC7, 5, 1, 90, 1, 44, .. page, .. letters, .. places]);
        yield return ("solid-overlaps", [0x49, 1, 0, 190, 0, 190, .. page, 1, 39, 39, 250, 200, 0, 0, 0, 25, 25, 0, 90, 200, 0, 0, 10, 10, 0x31, 20, 20, 0x30, 120, 60, 0x21, 200, 200, 0xF1]);
        yield return ("dots", [0x22, 0, 0, 200, 0, 200, .. page, 0, 30, 30, 0, 0, 0, 0, 2, 255, 0, .. places]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlLayersSeeds()
    {
        // The cases of the unit tests: layers at negative offsets and beyond the canvas with every mode and names, progressive
        // and lossy layers, gray and 16-bit layers
        yield return ("every-mode", [0, 0x05, 30, 20, 4, 30, 20, 0, 0, 0, 3, 40, 30, 0xF6, 0xFB, 2, 1, 29, 27, 6, 2, 1, 0, 7, 3, 29, 19, 4, 2, 10, 200, 30, 0, 255, 128]);
        yield return ("progressive", [1, 0x10, 14, 9, 2, 14, 9, 0, 0, 0, 0, 30, 2, 0xB0, 3, 2, 3, 1, 2, 3, 4, 5, 6, 7]);
        yield return ("lossy", [0, 0x65, 12, 8, 2, 12, 8, 0, 0, 0, 2, 9, 7, 0xF9, 5, 2, 1, 90, 180, 45, 255, 0, 17]);
        yield return ("gray16-add", [3, 0x03, 4, 4, 2, 4, 4, 0, 0, 0, 0, 2, 2, 1, 1, 1, 0, 100, 0, 200, 3]);
        yield return ("bgra-multiply", [5, 0x07, 6, 6, 2, 6, 6, 0, 0, 0, 0, 3, 3, 2, 2, 4, 1, 10, 20, 30, 255, 128, 64]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlLayersLoadSeeds()
    {
        // The layered files of the cases of the unit tests, then the JPEG XL files of the golden corpus
        foreach (var seed in GetJpegXlLayersSeeds())
        {
            byte[] file;
            try
            {
                file = EncodeLayersSeed(seed.Data);
            }
            catch (Exception exception) when (IsDocumented(exception))
            {
                continue;
            }

            yield return ("layers-" + seed.Name, file);
        }

        var assembly = typeof(ImagingFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Seeds/jxl/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name["Seeds/jxl/".Length..], memory.ToArray());
        }
    }

    /// <summary>Writes the layers that an input of <see cref="JpegXlLayersTarget"/> describes, without checking them.</summary>
    private static byte[] EncodeLayersSeed(ReadOnlySpan<byte> data)
    {
        var format = JpegXlLayerFormats[FuzzReader.ReadByte(ref data) % JpegXlLayerFormats.Length];
        var settings = FuzzReader.ReadByte(ref data);
        var width = 1 + (FuzzReader.ReadByte(ref data) % 40);
        var height = 1 + (FuzzReader.ReadByte(ref data) % 40);
        var count = 1 + (FuzzReader.ReadByte(ref data) % 3);
        using var document = new JpegXlLayeredImage(width, height);
        var layers = new (int Width, int Height, Point Offset, JpegXlBlendMode Mode)[count];
        for (var i = 0; i < count; i++)
        {
            layers[i] = (1 + (FuzzReader.ReadByte(ref data) % 48), 1 + (FuzzReader.ReadByte(ref data) % 48), new Point((sbyte)FuzzReader.ReadByte(ref data) % 50, (sbyte)FuzzReader.ReadByte(ref data) % 50), (JpegXlBlendMode)(FuzzReader.ReadByte(ref data) % 5));
            _ = FuzzReader.ReadByte(ref data);
        }

        foreach (var layer in layers)
        {
            using var image = CreateLayerImage(format, layer.Width, layer.Height, data);
            document.AddLayer(image, layer.Offset, layer.Mode, "layer");
        }

        using var stream = new MemoryStream();
        document.Save(stream, new JpegXlEncoder { Compression = (settings & 0x20) != 0 ? JpegXlCompression.Lossy : JpegXlCompression.Lossless, Progressive = (settings & 0x10) != 0 });
        return stream.ToArray();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlTruncatedSeeds()
    {
        // The JPEG XL files of the golden corpus, whole and cut in three places
        foreach (var seed in GetJpegXlLayersLoadSeeds())
        {
            yield return (seed.Name, [0xFF, 0xFF, .. seed.Data]);
            yield return (seed.Name + "-start", [0x20, 0, .. seed.Data]);
            yield return (seed.Name + "-middle", [0x80, 0, .. seed.Data]);
            yield return (seed.Name + "-end", [0xF0, 0, .. seed.Data]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlGroupsSeeds()
    {
        // The sizes of the unit tests: sides next to the ones of a group and of an LF group, and lines
        yield return ("rgb-300x260-progressive", [1, 0x11, 0x01, 0x2B, 0x01, 0x03, 10, 200, 30, 90, 60, 7, 45]);
        yield return ("rgba-513x257-progressive", [0, 0x14, 0x02, 0x00, 0x01, 0x00, 1, 2, 3, 255, 90, 0, 40, 128]);
        yield return ("gray16-2100x70-progressive", [3, 0x10, 0x08, 0x33, 0x00, 0x45, 0, 1, 255, 255, 128, 0, 9]);
        yield return ("rgb-1x512-progressive", [1, 0x12, 0x00, 0x00, 0x01, 0xFF, 5, 80, 160, 3, 7]);
        yield return ("rgba64-400x300", [4, 0x05, 0x01, 0x8F, 0x01, 0x2B, 1, 2, 3, 4, 5, 6, 7, 8, 250]);
        yield return ("gray-600x200", [2, 0x03, 0x02, 0x57, 0x00, 0xC7, 0, 10, 20, 200, 90]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlLossyRowsSeeds()
    {
        // The cases of the unit tests: heights next to the smallest one and to a row of groups, whole and damaged files
        yield return ("rgb-300", [0x00, 43, 86, 0, 10, 200, 30, 90, 60, 7, 45]);
        yield return ("rgb-300-progressive", [0x51, 43, 94, 0, 10, 200, 30, 90, 60, 7, 45, 128, 0, 77]);
        yield return ("gray-512", [0x22, 255, 8, 0, 0, 10, 20, 200, 90]);
        yield return ("rgb-257-too-small", [0x40, 0, 0, 0, 1, 2, 3, 250, 40, 128]);
        yield return ("rgb-400-damaged-group", [0x43, 143, 20, 1, 0xA0, 0x00, 0x55, 5, 80, 160, 3, 7, 91]);
        yield return ("rgb-400-damaged-groups", [0x03, 143, 200, 3, 0x40, 0x00, 0x55, 0x90, 0x00, 0x0F, 0xF0, 0x00, 0x81, 5, 80, 160, 3, 7, 91]);
        yield return ("gray-300-damaged-start", [0x30, 43, 40, 2, 0x02, 0x00, 0x10, 0x80, 0x00, 0x01, 60, 61, 62, 180, 7]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlLossyAlphaSeeds()
    {
        // The cases of the unit tests: constant, binary, smooth, repeated and unpredictable alpha channels, in one group and in
        // several, with 8 and 16 bits
        yield return ("one-pixel", [0x05, 0, 0, 0, 0, 128]);
        yield return ("opaque-300x270", [0x05, 1, 43, 1, 13, 255]);
        yield return ("transparent-progressive", [0x15, 1, 43, 1, 13]);
        yield return ("binary-runs", [0x45, 0, 99, 0, 99, 0, 255, 255, 0, 0, 0, 255]);
        yield return ("binary-squares-groups", [0x97, 1, 43, 1, 13, 0, 255, 255, 0, 0, 0, 255]);
        yield return ("squares-flat-group", [0x89, 1, 43, 1, 13, 26, 128, 122, 90, 54, 33, 26, 26, 101, 77, 65, 26, 45, 119]);
        yield return ("ramps", [0xC5, 1, 43, 1, 13, 0, 1, 2, 3, 5, 8, 13, 21, 34, 55, 89]);
        yield return ("ramps-16", [0xE9, 0, 255, 0, 255, 0, 1, 2, 3, 5, 8, 13, 21, 34, 55, 89]);
        yield return ("repeated-16", [0x23, 1, 43, 0, 40, 0, 10, 40, 90, 160, 250, 160, 90, 40, 10, 0, 0, 0]);
        yield return ("noise", [0x04, 0, 70, 0, 70, 226, 38, 172, 91, 7, 200, 133, 54, 19, 240, 101, 66, 178, 12, 251, 83, 149, 30, 215, 120]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlOptimizedAnimationSeeds()
    {
        // The cases of the unit tests: animations of three frames that differ, in the pixel formats the encoder stores and in
        // the ones it widens, progressive or not
        yield return ("rgba", [5, 0, 20, 16, 2, 10, 20, 30, 255, 40, 50, 60, 0]);
        yield return ("rgb-progressive", [0x13, 1, 12, 9, 2, 1, 2, 3, 200, 100, 50]);
        yield return ("gray16", [7, 3, 23, 5, 2, 0, 1, 255, 255, 128, 0]);
        yield return ("la16", [2, 5, 6, 6, 2, 10, 255, 20, 0]);
        yield return ("rgba64-single-frame", [9, 4, 3, 3, 0, 1, 2, 3, 4, 5, 6, 7, 8]);
    }
}
