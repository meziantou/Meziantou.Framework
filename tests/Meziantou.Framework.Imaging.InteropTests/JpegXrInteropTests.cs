using System.Buffers.Binary;
using System.Globalization;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.ExternalTools;

#pragma warning disable CA5394 // The samples must be the same each time the tests run

namespace Meziantou.Framework.Imaging.InteropTests;

/// <summary>
/// JPEG XR with the pinned reference implementation, jxrlib (<c>JxrEncApp</c>, <c>JxrDecApp</c>):
/// <list type="bullet">
/// <item><description>the lossless output of the encoder decodes to exactly the source samples in <c>JxrDecApp</c>, and the lossy one to exactly the samples of the library, whatever the options are;</description></item>
/// <item><description>the files of <c>JxrEncApp</c>, whose options are drawn at random from a seed, decode to the same samples in the library and in <c>JxrDecApp</c>, the source ones when they are lossless.</description></item>
/// </list>
/// The tools do not read the CMYK files: their TIFF writer stores the wrong number of samples.
/// </summary>
public sealed class JpegXrInteropTests
{
    private static readonly (int Width, int Height)[] Sizes = [(1, 1), (3, 2), (16, 16), (17, 33), (37, 21), (67, 50), (130, 75)];

    public static TheoryData<PixelFormat> EncoderFormats =>
    [
        PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.GrayHalf, PixelFormat.GrayFloat, PixelFormat.Rgb24, PixelFormat.Rgb48,
        PixelFormat.Bgra32, PixelFormat.Rgba64, PixelFormat.RgbaHalf, PixelFormat.RgbaFloat,
    ];

    public static TheoryData<JxrSampleFormat> DecoderFormats => [.. Enum.GetValues<JxrSampleFormat>()];

    [Theory]
    [MemberData(nameof(EncoderFormats))]
    public async Task OutputDecodesAlikeInJxrlib(PixelFormat format)
    {
        var tool = await RequiredTools.JxrAsync();
        var toolFormat = Enum.Parse<JxrSampleFormat>(format.ToString());
        var directory = InteropSettings.GetArtifactsDirectory(nameof(OutputDecodesAlikeInJxrlib));
        var index = 0;
        foreach (var compression in new[] { JpegXrCompression.Lossless, JpegXrCompression.Lossy })
        {
            if (compression == JpegXrCompression.Lossless && format is PixelFormat.GrayFloat or PixelFormat.RgbaFloat)
                continue;

            foreach (var overlap in new[] { JpegXrOverlap.None, JpegXrOverlap.OneLevel, JpegXrOverlap.TwoLevels })
            {
                foreach (var (tileWidth, tileHeight) in new[] { (0, 0), (16, 0), (32, 48) })
                {
                    index++;
                    var (width, height) = Sizes[index % Sizes.Length];
                    var encoder = new JpegXrEncoder
                    {
                        Compression = compression,
                        Quality = new[] { 1, 30, 75, 90, 100 }[index % 5],
                        ChromaSubsampling = (JpegXrChromaSubsampling)(index % 3),
                        Overlap = overlap,
                        TileWidth = tileWidth,
                        TileHeight = tileHeight,
                        MetadataHandling = MetadataHandling.Strip,
                    };
                    var source = CreateSamples(toolFormat, width, height, index);
                    var path = directory / string.Create(CultureInfo.InvariantCulture, $"{format}-{index}.jxr");
                    using (var image = Wrap(format, source, width, height))
                    {
                        await image.SaveAsync(path, encoder, XunitCancellationToken);
                    }

                    var expected = compression == JpegXrCompression.Lossless ? source : Decode(await File.ReadAllBytesAsync(path, XunitCancellationToken), format);
                    var decoded = await tool.DecodeAsync(path, toolFormat, width, height, XunitCancellationToken);
                    Assert.True(expected.AsSpan().SequenceEqual(decoded), $"{path}: jxrlib {JxrTool.Version} decodes different samples ({width}x{height}, {compression}, {encoder.ChromaSubsampling}, quality {encoder.Quality}, {overlap}, tiles of {tileWidth}x{tileHeight}).");
                    File.Delete(path);
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(DecoderFormats))]
    public async Task FilesOfJxrlibDecodeAlike(JxrSampleFormat toolFormat)
    {
        var tool = await RequiredTools.JxrAsync();
        var directory = InteropSettings.GetArtifactsDirectory(nameof(FilesOfJxrlibDecodeAlike));
        var (sampleCount, bits) = JxrTool.GetLayout(toolFormat);
        var random = new Random((int)toolFormat);
        for (var i = 0; i < 24; i++)
        {
            // The tool reads 12 bytes of masks in each 32-bit bitmap, more than the ones of the smallest image
            var (width, height) = Sizes[random.Next(toolFormat == JxrSampleFormat.Bgra32 ? 1 : 0, Sizes.Length)];
            var isLossless = i % 3 == 0 && toolFormat is not (JxrSampleFormat.GrayFloat or JxrSampleFormat.RgbaFloat);
            List<string> options = [];
            if (!isLossless)
            {
                // The tool only subsamples the chroma of 8-bit colors
                options.AddRange(["-q", new[] { "3", "20", "60", "150" }[random.Next(4)], "-d", sampleCount > 1 && bits > 8 ? "3" : random.Next(1, 4).ToString(CultureInfo.InvariantCulture)]);
            }

            // It fails for narrow images whose chroma is subsampled, with two overlap levels
            options.AddRange(["-l", random.Next(width > 32 ? 3 : 2).ToString(CultureInfo.InvariantCulture)]);
            if (random.Next(2) == 0)
            {
                options.Add("-f");
            }

            if (width > 48 && height > 32 && random.Next(2) == 0)
            {
                options.AddRange(["-V", "1", "2", "-H", "1"]);
            }

            if (sampleCount == 4)
            {
                // The alpha in another codestream, or an alpha plane, which the tool rounds differently when it is lossy
                options.AddRange(["-a", isLossless && random.Next(2) == 0 ? "3" : "2"]);
            }

            var source = CreateSamples(toolFormat, width, height, i);
            var path = directory / string.Create(CultureInfo.InvariantCulture, $"{toolFormat}-{i}.jxr");
            await tool.EncodeAsync(toolFormat, source, width, height, path, options, XunitCancellationToken);
            var expected = isLossless ? source : await tool.DecodeAsync(path, toolFormat, width, height, XunitCancellationToken);
            var decoded = Decode(await File.ReadAllBytesAsync(path, XunitCancellationToken), toolFormat switch
            {
                JxrSampleFormat.RgbHalf => PixelFormat.RgbaHalf,
                JxrSampleFormat.GrayFixed16 => PixelFormat.GrayFloat,
                JxrSampleFormat.RgbFixed16 => PixelFormat.RgbaFloat,
                _ => Enum.Parse<PixelFormat>(toolFormat.ToString()),
            });
            if (toolFormat == JxrSampleFormat.RgbHalf)
            {
                // The library gives the colors an opaque alpha
                decoded = [.. decoded.Where((_, position) => position % 8 < 6)];
            }

            else if (toolFormat is JxrSampleFormat.GrayFixed16 or JxrSampleFormat.RgbFixed16)
            {
                // The library gives the value of the 2.13 fixed-point samples, and an opaque alpha to the colors
                var floats = decoded;
                expected = [.. Enumerable.Range(0, expected.Length / 2).SelectMany(index => BitConverter.GetBytes(BinaryPrimitives.ReadInt16LittleEndian(expected.AsSpan(index * 2)) / 8192f))];
                decoded = sampleCount == 1 ? floats : [.. floats.Where((_, position) => position % 16 < 12)];
            }

            Assert.True(expected.AsSpan().SequenceEqual(decoded), $"{path}: the samples are not those of {(isLossless ? "the source" : "jxrlib " + JxrTool.Version)} ({width}x{height}, {string.Join(' ', options)}).");
            File.Delete(path);
        }
    }

    private static byte[] CreateSamples(JxrSampleFormat format, int width, int height, int seed)
    {
        // A wave with some noise, or noise alone
        var (count, bits) = JxrTool.GetLayout(format);
        var isFloat = format is JxrSampleFormat.GrayHalf or JxrSampleFormat.RgbHalf or JxrSampleFormat.RgbaHalf;
        var random = new Random(seed);
        var samples = new byte[width * height * count * bits / 8];
        for (var i = 0; i < width * height * count; i++)
        {
            var (x, y, c) = (i / count % width, i / count / width, i % count);
            var value = seed % 4 == 0 ? random.NextDouble() : Math.Clamp(0.5 + (0.4 * Math.Sin((x * 0.13 * (c + 1)) + (y * 0.07))) + (random.NextDouble() * 0.05 * (seed % 4)), 0, 1);
            switch (bits)
            {
                case 8:
                    samples[i] = (byte)(value * 255.99);
                    break;
                case 32:
                    BinaryPrimitives.WriteSingleLittleEndian(samples.AsSpan(i * 4), (float)((value - 0.1) * 4));
                    break;
                default:
                    // The negative zero becomes a zero in the format
                    BinaryPrimitives.WriteUInt16LittleEndian(samples.AsSpan(i * 2), isFloat ? BitConverter.HalfToUInt16Bits((Half)((value - 0.2) * 8) + Half.Zero) : (ushort)(value * 65535.9));
                    break;
            }
        }

        return samples;
    }

    private static Image Wrap(PixelFormat format, byte[] samples, int width, int height) => format switch
    {
        PixelFormat.Gray8 => Image.WrapMemory<Gray8>(samples, width, height),
        PixelFormat.Gray16 => Image.WrapMemory<Gray16>(samples, width, height),
        PixelFormat.GrayHalf => Image.WrapMemory<GrayHalf>(samples, width, height),
        PixelFormat.GrayFloat => Image.WrapMemory<GrayFloat>(samples, width, height),
        PixelFormat.Rgb24 => Image.WrapMemory<Rgb24>(samples, width, height),
        PixelFormat.Rgb48 => Image.WrapMemory<Rgb48>(samples, width, height),
        PixelFormat.Bgra32 => Image.WrapMemory<Bgra32>(samples, width, height),
        PixelFormat.Rgba64 => Image.WrapMemory<Rgba64>(samples, width, height),
        PixelFormat.RgbaHalf => Image.WrapMemory<RgbaHalf>(samples, width, height),
        _ => Image.WrapMemory<RgbaFloat>(samples, width, height),
    };

    private static byte[] Decode(byte[] file, PixelFormat format)
    {
        using var image = format == PixelFormat.Bgra32 ? Image.Load<Bgra32>(file) : Image.Load(file);
        Assert.Equal(format, image.PixelFormat);
        var samples = new byte[image.Width * image.Height * PixelFormats.GetBytesPerPixel(format)];
        image.Frames[0].CopyPixelBytesTo(samples);
        return samples;
    }
}
