using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Benchmarks.Infrastructure;
using Meziantou.Framework.Imaging.Benchmarks.Workloads;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>
/// DPX and Cineon decoding of a 4096x2160 (DCI 4K) opaque frame of 16-bit samples written with 10 and 12 bits, the depths of
/// film scans and digital intermediates. Both formats are uncompressed, so these numbers measure the unpacking of the
/// components, their scaling to 16-bit samples and the I/O path.
/// </summary>
[Config(typeof(WorkloadConfig))]
public class DpxBenchmarks
{
    private const int Width = 4096;
    private const int Height = 2160;

    private byte[] _dpx10 = null!;
    private byte[] _dpx10LittleEndian = null!;
    private byte[] _dpx12 = null!;
    private byte[] _cineon10 = null!;

    [GlobalSetup]
    public void Setup()
    {
        var pixels = BenchmarkPixels.Rgba64(Width, Height, seed: 5, alpha: false);
        using var image = Image.ImportPixelData<Rgba64>(pixels, Width, Height);
        _dpx10 = Save(image, new DpxEncoder { BitDepth = 10, AllowBitDepthReduction = true });
        _dpx10LittleEndian = Save(image, new DpxEncoder { BitDepth = 10, AllowBitDepthReduction = true, ByteOrder = DpxByteOrder.LittleEndian });
        _dpx12 = Save(image, new DpxEncoder { BitDepth = 12, AllowBitDepthReduction = true });
        _cineon10 = Save(image, new CineonEncoder { BitDepth = 10, AllowBitDepthReduction = true });
    }

    [Benchmark]
    [Workload("4096x2160 10-bit RGB DPX (filled, method A, big-endian) -> Rgba64")]
    public int DecodeDpx10Rgb()
    {
        using var image = Image.Load<Rgba64>(_dpx10);
        return image.Width;
    }

    [Benchmark]
    [Workload("4096x2160 10-bit RGB DPX (filled, method A, little-endian) -> Rgba64")]
    public int DecodeDpx10RgbLittleEndian()
    {
        using var image = Image.Load<Rgba64>(_dpx10LittleEndian);
        return image.Width;
    }

    [Benchmark]
    [Workload("4096x2160 12-bit RGB DPX (filled, method A) -> Rgba64")]
    public int DecodeDpx12Rgb()
    {
        using var image = Image.Load<Rgba64>(_dpx12);
        return image.Width;
    }

    [Benchmark]
    [Workload("4096x2160 10-bit RGB Cineon (packing 5) -> Rgba64")]
    public int DecodeCineon10Rgb()
    {
        using var image = Image.Load<Rgba64>(_cineon10);
        return image.Width;
    }

    private static byte[] Save(Image image, ImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }
}
