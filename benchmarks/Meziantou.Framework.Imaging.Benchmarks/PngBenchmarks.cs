using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Benchmarks.Infrastructure;
using Meziantou.Framework.Imaging.Benchmarks.Workloads;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>PNG decoding and encoding, in memory: a small icon-sized image, a large 8-bit image and a large 16-bit image.</summary>
[Config(typeof(WorkloadConfig))]
public class PngBenchmarks : IDisposable
{
    private readonly MemoryStream _output = new();
    private Image<Rgba32> _small = null!;
    private Image<Rgb24> _large8 = null!;
    private Image<Rgba64> _large16 = null!;
    private Image<Rgb24> _fewColors = null!;
    private Image<Bgra32> _bgra32 = null!;
    private Image<Rgb24> _sixteenColors = null!;
    private byte[] _colorKeyPng = null!;

    [GlobalSetup]
    public void Setup()
    {
        _small = Image.ImportPixelData<Rgba32>(BenchmarkInputs.SmallPngSource, 64, 64);
        _large8 = Image.ImportPixelData<Rgb24>(BenchmarkInputs.LargeRgb24Source, BenchmarkInputs.LargeWidth, BenchmarkInputs.LargeHeight);
        _large16 = Image.ImportPixelData<Rgba64>(BenchmarkInputs.LargeRgba64Source, BenchmarkInputs.Large16Width, BenchmarkInputs.Large16Height);
        _fewColors = Image.ImportPixelData<Rgb24>(BenchmarkInputs.IndexedRgb24Source, BenchmarkInputs.LargeWidth, BenchmarkInputs.LargeHeight);
        _bgra32 = _large8.CloneAs<Bgra32>();

        // 16 colors at most: the high bit of red and blue, the 2 high bits of green
        var sixteenColors = BenchmarkInputs.IndexedRgb24Source;
        for (var i = 0; i < sixteenColors.Length; i++)
        {
            var pixel = sixteenColors[i];
            sixteenColors[i] = new Rgb24((byte)(pixel.R & 0x80), (byte)(pixel.G & 0xC0), (byte)(pixel.B & 0x80));
        }

        _sixteenColors = Image.ImportPixelData<Rgb24>(sixteenColors, BenchmarkInputs.LargeWidth, BenchmarkInputs.LargeHeight);

        // The RGB source with one pixel in 7 of the transparent color of a tRNS chunk
        var colorKey = BenchmarkInputs.LargeRgb24Source;
        var expected = new Rgba32[colorKey.Length];
        for (var i = 0; i < colorKey.Length; i++)
        {
            if (i % 7 == 0)
            {
                colorKey[i] = new Rgb24(0x12, 0x34, 0x56);
            }

            var pixel = colorKey[i];
            expected[i] = new Rgba32(pixel.R, pixel.G, pixel.B, pixel is { R: 0x12, G: 0x34, B: 0x56 } ? (byte)0 : (byte)255);
        }

        _colorKeyPng = PngLayoutInput.Encode(unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(colorKey.AsSpan())), BenchmarkInputs.LargeWidth, BenchmarkInputs.LargeHeight, colorType: 2, bitDepth: 8, transparency: [0, 0x12, 0, 0x34, 0, 0x56]);
        WorkloadChecks.RequireLossless(_colorKeyPng, expected);

        // Untimed correctness gate: PNG is lossless, so decoding must give back the independent synthetic source exactly
        WorkloadChecks.RequireLossless(BenchmarkInputs.SmallPng, BenchmarkInputs.SmallPngSource);
        WorkloadChecks.RequireLossless(BenchmarkInputs.LargePng8, BenchmarkInputs.LargeRgb24Source);
        WorkloadChecks.RequireLossless(BenchmarkInputs.InterlacedPng8, BenchmarkInputs.LargeRgb24Source);
        WorkloadChecks.RequireLossless(BenchmarkInputs.LargePng16, BenchmarkInputs.LargeRgba64Source);
        WorkloadChecks.RequireLossless(BenchmarkInputs.PngGrayAlpha8, BenchmarkInputs.GrayAlpha8Pixels);
        WorkloadChecks.RequireLossless(BenchmarkInputs.PngRgb16, BenchmarkInputs.Rgb16Pixels);
        WorkloadChecks.RequireLossless(BenchmarkInputs.PngBilevel, BenchmarkInputs.LargeBilevelSource);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _small?.Dispose();
        _large8?.Dispose();
        _large16?.Dispose();
        _fewColors?.Dispose();
        _bgra32?.Dispose();
        _sixteenColors?.Dispose();
    }

    [Benchmark]
    [Workload("64x64 RGBA8 PNG -> Rgba32")]
    public int LoadSmall()
    {
        using var image = Image.Load<Rgba32>(BenchmarkInputs.SmallPng);
        return image.Width;
    }

    [Benchmark]
    [Workload("64x64 Rgba32 -> PNG (adaptive filters, optimal zlib)", ReturnsOutputBytes = true)]
    public long SaveSmall() => ImageWorkloads.Encode(_small, new PngEncoder(), _output);

    [Benchmark]
    [Workload("2048x1536 RGB8 PNG -> Rgb24")]
    public int LoadLarge8()
    {
        using var image = Image.Load<Rgb24>(BenchmarkInputs.LargePng8);
        return image.Width;
    }

    [Benchmark]
    [Workload("2048x1536 Rgb24 -> PNG (adaptive filters, optimal zlib)", ReturnsOutputBytes = true)]
    public long SaveLarge8() => ImageWorkloads.Encode(_large8, new PngEncoder(), _output);

    [Benchmark]
    [Workload("2048x1536 Rgb24 -> PNG (adaptive filters, fastest zlib)", ReturnsOutputBytes = true)]
    public long SaveLarge8Fastest() => ImageWorkloads.Encode(_large8, new PngEncoder { CompressionLevel = System.IO.Compression.CompressionLevel.Fastest }, _output);

    [Benchmark]
    [Workload("2048x1536 Rgb24 -> PNG, smallest of every layout and filter, then zlib levels (PngOptimization.MinimumSize)", ReturnsOutputBytes = true)]
    public long SaveLarge8MinimumSize() => ImageWorkloads.Encode(_large8, new PngEncoder { Optimization = PngOptimization.MinimumSize }, _output);

    [Benchmark]
    [Workload("1024x768 Rgba64 -> PNG in the narrowest exact layout (16-bit RGBA, PngOptimization.Layout)", ReturnsOutputBytes = true)]
    public long SaveLarge16Layout() => ImageWorkloads.Encode(_large16, new PngEncoder { Optimization = PngOptimization.Layout }, _output);

    [Benchmark]
    [Workload("2048x1536 Rgb24 of 256 colors -> PNG in the narrowest exact layout (palette found, PngOptimization.Layout)", ReturnsOutputBytes = true)]
    public long SaveFewColorsLayout() => ImageWorkloads.Encode(_fewColors, new PngEncoder { Optimization = PngOptimization.Layout }, _output);

    [Benchmark]
    [Workload("2048x1536 Bgra32 -> PNG (adaptive filters, fastest zlib)", ReturnsOutputBytes = true)]
    public long SaveBgra32Fastest() => ImageWorkloads.Encode(_bgra32, new PngEncoder { CompressionLevel = System.IO.Compression.CompressionLevel.Fastest }, _output);

    [Benchmark]
    [Workload("2048x1536 Rgb24 of 16 colors -> 4-bit indexed PNG (fastest zlib)", ReturnsOutputBytes = true)]
    public long SavePalette4BitFastest() => ImageWorkloads.Encode(_sixteenColors, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, CompressionLevel = System.IO.Compression.CompressionLevel.Fastest }, _output);

    [Benchmark]
    [Workload("2048x1536 RGB8 PNG with a tRNS color key -> Rgba32")]
    public int LoadRgbColorKey()
    {
        using var image = Image.Load<Rgba32>(_colorKeyPng);
        return image.Width;
    }

    [Benchmark]
    [Workload("2048x1536 RGB8 Adam7-interlaced PNG -> Rgb24")]
    public int LoadInterlaced8()
    {
        using var image = Image.Load<Rgb24>(BenchmarkInputs.InterlacedPng8);
        return image.Width;
    }

    [Benchmark]
    [Workload("2048x1536 Rgb24 -> Adam7-interlaced PNG (adaptive filters, fastest zlib)", ReturnsOutputBytes = true)]
    public long SaveInterlaced8() => ImageWorkloads.Encode(_large8, new PngEncoder { Interlaced = true, CompressionLevel = System.IO.Compression.CompressionLevel.Fastest }, _output);

    [Benchmark]
    [Workload("1024x768 RGBA16 PNG -> Rgba64")]
    public int LoadLarge16()
    {
        using var image = Image.Load<Rgba64>(BenchmarkInputs.LargePng16);
        return image.Width;
    }

    [Benchmark]
    [Workload("1024x768 gray+alpha 8-bit PNG -> Rgba32")]
    public int LoadGrayAlpha8()
    {
        using var image = Image.Load<Rgba32>(BenchmarkInputs.PngGrayAlpha8);
        return image.Width;
    }

    [Benchmark]
    [Workload("1024x768 RGB 16-bit PNG -> Rgba64")]
    public int LoadRgb16()
    {
        using var image = Image.Load<Rgba64>(BenchmarkInputs.PngRgb16);
        return image.Width;
    }

    [Benchmark]
    [Workload("2048x1536 gray 1-bit PNG (text page) -> Gray8")]
    public int LoadBilevel()
    {
        using var image = Image.Load<Gray8>(BenchmarkInputs.PngBilevel);
        return image.Width;
    }

    [Benchmark]
    [Workload("2048x1536 PNG 8-bit indexed (256 colors) -> Rgb24")]
    public int LoadIndexed8()
    {
        using var image = Image.Load<Rgb24>(BenchmarkInputs.PngIndexed8);
        return image.Width;
    }

    [Benchmark]
    [Workload("1024x768 Rgba64 -> PNG (adaptive filters, optimal zlib)", ReturnsOutputBytes = true)]
    public long SaveLarge16() => ImageWorkloads.Encode(_large16, new PngEncoder(), _output);

    public void Dispose()
    {
        Cleanup();
        _output.Dispose();
        GC.SuppressFinalize(this);
    }
}
