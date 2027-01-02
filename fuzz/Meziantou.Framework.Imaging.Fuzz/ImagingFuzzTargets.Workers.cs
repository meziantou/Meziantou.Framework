using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    private static byte[][] WorkersTokens => [.. HeifDecoderTokens, .. JpegXlDecoderTokens, .. OpenExrDecoderTokens];

    /// <summary>
    /// The files that several workers decode (<see cref="DecoderChecks.CheckWorkers"/>): the image must have at least 65,536
    /// pixels to be shared, which the seeds of the targets of the formats do not have.
    /// </summary>
    [FuzzTarget("imaging-workers", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetWorkersSeeds))]
    [FuzzDictionary(nameof(WorkersTokens))]
    internal static void WorkersTarget(ReadOnlySpan<byte> data) => DecoderChecks.CheckWorkers(data, [ImageFormat.Avif, ImageFormat.Heic, ImageFormat.JpegXl, ImageFormat.OpenExr]);

    private static IEnumerable<(string Name, byte[] Data)> GetWorkersSeeds()
    {
        using (var image = CreateWorkersSeedImage(300, 230))
        {
            yield return EncodeSeed("heic", image, new HeicEncoder());
            yield return EncodeSeed("jxl-lossy", image, new JpegXlEncoder { Quality = 90, Effort = 1 });
            yield return EncodeSeed("jxl-lossy-progressive", image, new JpegXlEncoder { Quality = 90, Effort = 1, Progressive = true });
            yield return EncodeSeed("jxl-lossless", image, new JpegXlEncoder { Effort = 1 });

            using var halves = image.CloneAs<RgbaHalf>();
            yield return EncodeSeed("exr-zip", halves, new OpenExrEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported });
            yield return EncodeSeed("exr-piz-tiles", halves, new OpenExrEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported, Compression = OpenExrCompression.Piz, Tiling = new OpenExrTiling { TileWidth = 64, TileHeight = 48 } });

            // 8-bit pixels without alpha are written as half samples, without an alpha channel
            using var opaque = image.CloneAs<Rgb24>();
            yield return EncodeSeed("exr-zip-rgb", opaque, new OpenExrEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported });
        }

        using (var shapes = CreateShapesSeedImage(300, 1000))
        {
            yield return EncodeSeed("jxl-patches", shapes, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Effort = 1 });
        }

        // Two LF groups of JPEG XL (2,048 pixels)
        using (var wide = CreateWorkersSeedImage(2100, 32))
        {
            yield return EncodeSeed("jxl-two-lf-groups", wide, new JpegXlEncoder { Quality = 90, Effort = 1 });
        }
    }

    // Flat blocks, some with a texture: a large image that is a small file
    private static Image<Rgba32> CreateWorkersSeedImage(int width, int height)
    {
        var pixels = new Rgba32[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var block = ((x / 32) * 5) + ((y / 32) * 3);
                var texture = block % 7 == 0 ? (x * 11) ^ (y * 7) : 0;
                pixels[(y * width) + x] = new Rgba32((byte)((block * 40) + (texture & 31)), (byte)(block * 25), (byte)(200 - (block * 9)), 255);
            }
        }

        return Image.ImportPixelData<Rgba32>(pixels, width, height);
    }
}
