using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Benchmarks.Infrastructure;
using Meziantou.Framework.Imaging.Benchmarks.Workloads;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>
/// JPEG XR decoding and encoding of a 1024x768 photo-like still: lossless, lossy (quality 90) with 4:4:4 and 4:2:0 chroma, and
/// half-precision RGBA, the format of the HDR screenshots of Windows. The files are those of the encoder of the library: one
/// tile, spatial order, one level of overlap filters.
/// </summary>
[Config(typeof(WorkloadConfig))]
public class JpegXrBenchmarks : IDisposable
{
    private static readonly JpegXrEncoder Lossless = new();
    private static readonly JpegXrEncoder Lossy = new() { Compression = JpegXrCompression.Lossy };
    private static readonly JpegXrEncoder Subsampled = new() { Compression = JpegXrCompression.Lossy, ChromaSubsampling = JpegXrChromaSubsampling.Ratio420 };
    private readonly MemoryStream _output = new();
    private Image<Rgb24> _photo = null!;
    private Image<RgbaHalf> _photoHalf = null!;
    private byte[] _lossless = null!;
    private byte[] _lossy = null!;
    private byte[] _subsampled = null!;
    private byte[] _half = null!;

    private static int Width => BenchmarkInputs.ServiceWidth;

    private static int Height => BenchmarkInputs.ServiceHeight;

    [GlobalSetup]
    public void Setup()
    {
        var source = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Rgb24>(BenchmarkPixels.Rgb24(Width, Height, seed: 5))).ToArray();
        _photo = Image.ImportPixelData<Rgb24>(source, Width, Height);
        var half = new RgbaHalf[source.Length];
        for (var i = 0; i < half.Length; i++)
        {
            half[i] = new RgbaHalf((Half)(source[i].R / 64f), (Half)(source[i].G / 64f), (Half)(source[i].B / 64f), Half.One);
        }

        _photoHalf = Image.ImportPixelData<RgbaHalf>(half, Width, Height);
        _lossless = Encode(_photo, Lossless);
        _lossy = Encode(_photo, Lossy);
        _subsampled = Encode(_photo, Subsampled);
        _half = Encode(_photoHalf, Lossless);

        // Untimed correctness gates: the inputs are what the workloads say
        WorkloadChecks.RequireLossless(_lossless, source);
        WorkloadChecks.RequirePsnr(_lossy, source, minimum: 35);
        WorkloadChecks.RequirePsnr(_subsampled, source, minimum: 25);
    }

    [Benchmark]
    [Workload("1024x768 lossless JPEG XR -> Rgb24")]
    public int DecodeLossless() => Decode(_lossless);

    [Benchmark]
    [Workload("1024x768 lossy JPEG XR (4:4:4, quality 90) -> Rgb24")]
    public int DecodeLossy() => Decode(_lossy);

    [Benchmark]
    [Workload("1024x768 lossy JPEG XR (4:2:0, quality 90) -> Rgb24")]
    public int DecodeSubsampled() => Decode(_subsampled);

    [Benchmark]
    [Workload("1024x768 lossless half-precision JPEG XR -> RgbaHalf")]
    public int DecodeHalf() => Decode(_half);

    [Benchmark]
    [Workload("1024x768 Rgb24 -> lossless JPEG XR")]
    public long EncodeLossless() => Save(_photo, Lossless);

    [Benchmark]
    [Workload("1024x768 Rgb24 -> lossy JPEG XR (4:4:4, quality 90)")]
    public long EncodeLossy() => Save(_photo, Lossy);

    [Benchmark]
    [Workload("1024x768 RgbaHalf -> lossless JPEG XR")]
    public long EncodeHalf() => Save(_photoHalf, Lossless);

    [GlobalCleanup]
    public void Dispose()
    {
        _photo?.Dispose();
        _photoHalf?.Dispose();
        _output.Dispose();
    }

    private static int Decode(byte[] data)
    {
        using var image = Image.Load(data);
        return image.Width;
    }

    private static byte[] Encode(Image image, JpegXrEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    private long Save(Image image, JpegXrEncoder encoder)
    {
        _output.SetLength(0);
        image.Save(_output, encoder);
        return _output.Length;
    }
}
