using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Benchmarks.Infrastructure;
using Meziantou.Framework.Imaging.Benchmarks.Workloads;
using Meziantou.Framework.Imaging.TestHarness.Dng;

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>
/// DNG rendering of uncompressed 16-bit color filter arrays of 3000x2000 samples (6 megapixels), whose patterns go from the
/// one of most cameras to a sparse one: the colors missing at a sample are averaged over the smallest window that holds
/// them, so their cost depends on the pattern.
/// </summary>
[Config(typeof(WorkloadConfig))]
public class DngBenchmarks
{
    private const int Width = 3000;
    private const int Height = 2000;

    private byte[] _bayer = null!;
    private byte[] _sixBySix = null!;
    private byte[] _sparse = null!;

    [GlobalSetup]
    public void Setup()
    {
        _bayer = Create(2, 2, [0, 1, 1, 2]);
        _sixBySix = Create(6, 6,
        [
            1, 2, 1, 1, 0, 1,
            0, 1, 0, 2, 1, 2,
            1, 2, 1, 1, 0, 1,
            1, 0, 1, 1, 2, 1,
            2, 1, 2, 0, 1, 0,
            1, 0, 1, 1, 2, 1,
        ]);

        // Green but for one red and one blue sample per period
        var sparse = new byte[16 * 16];
        Array.Fill(sparse, (byte)1);
        sparse[0] = 0;
        sparse[(8 * 16) + 8] = 2;
        _sparse = Create(16, 16, sparse);
    }

    [Benchmark]
    [Workload("3000x2000 DNG, 2x2 Bayer pattern -> RgbaFloat")]
    public int DecodeBayer() => Decode(_bayer);

    [Benchmark]
    [Workload("3000x2000 DNG, 6x6 pattern (X-Trans kind) -> RgbaFloat")]
    public int DecodeSixBySix() => Decode(_sixBySix);

    [Benchmark]
    [Workload("3000x2000 DNG, sparse 16x16 pattern -> RgbaFloat")]
    public int DecodeSparse() => Decode(_sparse);

    private static int Decode(byte[] data)
    {
        using var image = Image.Load<RgbaFloat>(data);
        return image.Width;
    }

    private static byte[] Create(int rows, int columns, byte[] pattern)
    {
        var pixels = BenchmarkPixels.Rgb24(Width, Height, seed: 31);
        var samples = new double[Width * Height];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = pixels[i * 3] * 257;
        }

        return new DngFileBuilder { Width = Width, Height = Height, Samples = samples, CfaRows = rows, CfaColumns = columns, CfaPattern = pattern }.Build();
    }
}
