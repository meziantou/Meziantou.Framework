using System.Buffers.Binary;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Benchmarks.Infrastructure;
using Meziantou.Framework.Imaging.Benchmarks.Workloads;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>
/// Alpha-aware resizing of 1920x1080 sources with transparency (premultiplied filtering). Each
/// operation clones the source first so it can be repeated; <see cref="Clone"/> measures that copy alone.
/// </summary>
[Config(typeof(WorkloadConfig))]
public class ResizeBenchmarks
{
    private Image<Rgba32> _rgba32 = null!;
    private Image<Rgba64> _rgba64 = null!;
    private Image<Rgba32> _opaque32 = null!;
    private Image<Rgba64> _opaque64 = null!;
    private Image<Rgb24> _rgb24 = null!;
    private Image<Gray8> _gray8 = null!;
    private Image<Rgba32> _blocks = null!;
    private Image<Rgba32> _exif = null!;

    /// <summary>Gets or sets <see cref="ImageConfiguration.MaxDegreeOfParallelism"/> (1 is the default configuration).</summary>
    [Params(1, 2, 4)]
    public int Workers { get; set; } = 1;

    [GlobalSetup]
    public void Setup()
    {
        var configuration = new ImageConfiguration { MaxDegreeOfParallelism = Workers };
        _rgba32 = Image.ImportPixelData<Rgba32>(BenchmarkInputs.ResizeRgba32Source, BenchmarkInputs.ResizeWidth, BenchmarkInputs.ResizeHeight, configuration: configuration);
        _rgba64 = Image.ImportPixelData<Rgba64>(BenchmarkInputs.ResizeRgba64Source, BenchmarkInputs.ResizeWidth, BenchmarkInputs.ResizeHeight, configuration: configuration);
        _opaque32 = Image.ImportPixelData<Rgba32>(BenchmarkInputs.ResizeRgba32OpaqueSource, BenchmarkInputs.ResizeWidth, BenchmarkInputs.ResizeHeight, configuration: configuration);
        _opaque64 = Image.ImportPixelData<Rgba64>(BenchmarkInputs.ResizeRgba64OpaqueSource, BenchmarkInputs.ResizeWidth, BenchmarkInputs.ResizeHeight, configuration: configuration);
        var flatten = new PixelConversionOptions { BackgroundColor = new Rgba64(0, 0, 0, ushort.MaxValue) };
        _rgb24 = _rgba32.CloneAs<Rgb24>(flatten);
        _gray8 = _rgba32.CloneAs<Gray8>(flatten);
        _blocks = CreateTranslucentBlocks(384, 256, configuration);
        _exif = Image.ImportPixelData<Rgba32>(Enumerable.Repeat(new Rgba32(40, 90, 200, 255), 64 * 64).ToArray(), 64, 64, configuration: configuration);
        _exif.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(CreateLargeExif(16_000)));
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _rgba32?.Dispose();
        _rgba64?.Dispose();
        _opaque32?.Dispose();
        _opaque64?.Dispose();
        _rgb24?.Dispose();
        _gray8?.Dispose();
        _blocks?.Dispose();
        _exif?.Dispose();
    }

    [Benchmark(Baseline = true)]
    [Workload("1920x1080 Rgba32 clone only (no resize)")]
    public int Clone()
    {
        using var copy = _rgba32.Clone();
        return copy.Width;
    }

    [Benchmark]
    [Workload("1920x1080 -> 640x360 Rgba32 nearest neighbor")]
    public int Nearest() => Resize(_rgba32, ResamplingFilter.NearestNeighbor, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 Rgba32 bilinear")]
    public int Bilinear() => Resize(_rgba32, ResamplingFilter.Bilinear, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 Rgba32 Catmull-Rom")]
    public int CatmullRom() => Resize(_rgba32, ResamplingFilter.Bicubic, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 Rgba32 Lanczos3")]
    public int Lanczos3() => Resize(_rgba32, ResamplingFilter.Lanczos3, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 Rgba32 box (integer factor 3)")]
    public int Box() => Resize(_rgba32, ResamplingFilter.Box, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 Rgba32 Mitchell-Netravali")]
    public int MitchellNetravali() => Resize(_rgba32, ResamplingFilter.MitchellNetravali, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 Rgba32 Lanczos8")]
    public int Lanczos8() => Resize(_rgba32, ResamplingFilter.Lanczos8, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 opaque Rgba32 box (integer factor 3)")]
    public int BoxOpaque() => Resize(_opaque32, ResamplingFilter.Box, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 2880x1620 Rgba32 Mitchell-Netravali (upscale)")]
    public int MitchellNetravaliUpscale() => Resize(_rgba32, ResamplingFilter.MitchellNetravali, 2880, 1620);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 Rgba32 Catmull-Rom, linear sRGB")]
    public int CatmullRomLinear() => Resize(_rgba32, ResamplingFilter.Bicubic, 640, 360, ResizeWorkingSpace.LinearSrgb);

    [Benchmark]
    [Workload("1920x1080 -> 2880x1620 Rgba32 Catmull-Rom (upscale)")]
    public int CatmullRomUpscale() => Resize(_rgba32, ResamplingFilter.Bicubic, 2880, 1620);

    [Benchmark]
    [Workload("1920x1080 -> 2880x1620 Rgba32 nearest neighbor (upscale)")]
    public int NearestUpscale() => Resize(_rgba32, ResamplingFilter.NearestNeighbor, 2880, 1620);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 Rgba64 Catmull-Rom")]
    public int CatmullRom16() => Resize(_rgba64, ResamplingFilter.Bicubic, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 opaque Rgba32 Catmull-Rom")]
    public int CatmullRomOpaque() => Resize(_opaque32, ResamplingFilter.Bicubic, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 opaque Rgba32 Lanczos3")]
    public int Lanczos3Opaque() => Resize(_opaque32, ResamplingFilter.Lanczos3, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 2880x1620 opaque Rgba32 Catmull-Rom (upscale)")]
    public int CatmullRomUpscaleOpaque() => Resize(_opaque32, ResamplingFilter.Bicubic, 2880, 1620);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 opaque Rgba64 Catmull-Rom")]
    public int CatmullRom16Opaque() => Resize(_opaque64, ResamplingFilter.Bicubic, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 Rgb24 Catmull-Rom")]
    public int CatmullRomRgb24() => Resize(_rgb24, ResamplingFilter.Bicubic, 640, 360);

    [Benchmark]
    [Workload("1920x1080 -> 640x360 Gray8 Catmull-Rom")]
    public int CatmullRomGray8() => Resize(_gray8, ResamplingFilter.Bicubic, 640, 360);

    [Benchmark]
    [Workload("384x256 -> 768x512 Rgba32 bilinear, opacity by blocks (upscale)")]
    public int BilinearDoubleTranslucent() => Resize(_blocks, ResamplingFilter.Bilinear, 768, 512);

    [Benchmark]
    [Workload("384x256 -> 192x128 Rgba32 box, opacity by blocks")]
    public int BoxHalfTranslucent() => Resize(_blocks, ResamplingFilter.Box, 192, 128);

    [Benchmark]
    [Workload("64x64 -> 32x32 opaque Rgba32 box, EXIF block of 512 KB")]
    public int BoxHalfLargeExif() => Resize(_exif, ResamplingFilter.Box, 32, 32);

    /// <summary>Gradients with a fine texture, whose opacity goes from 0 to 252 by blocks of 8x8 pixels.</summary>
    private static Image<Rgba32> CreateTranslucentBlocks(int width, int height, ImageConfiguration configuration)
    {
        var pixels = new Rgba32[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var texture = ((x * 7) ^ (y * 13)) & 15;
                pixels[(y * width) + x] = new Rgba32((byte)((x * 239 / width) + texture), (byte)((y * 239 / height) + texture), (byte)(((x + y) * 239 / (width + height)) + texture), (byte)(((x / 8) + (y / 8)) % 5 * 63));
            }
        }

        return Image.ImportPixelData<Rgba32>(pixels, width, height, configuration: configuration);
    }

    /// <summary>An EXIF block whose first directory has <paramref name="count"/> values of 8 bytes, and whose thumbnail directory uses the same values.</summary>
    private static byte[] CreateLargeExif(int count)
    {
        const int HeaderSize = 8;
        const int EntrySize = 12;
        var directorySize = 2 + (count * EntrySize) + 4;
        var values = HeaderSize + (2 * directorySize);
        var data = new byte[values + (count * 8)];
        "II*\0"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), HeaderSize);
        for (var directory = 0; directory < 2; directory++)
        {
            var offset = HeaderSize + (directory * directorySize);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), (ushort)count);
            for (var i = 0; i < count; i++)
            {
                var entry = data.AsSpan(offset + 2 + (i * EntrySize), EntrySize);
                BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)(1000 + i));
                BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], 5);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], 1);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], (uint)(values + (i * 8)));
            }

            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset + directorySize - 4), directory is 0 ? (uint)(HeaderSize + directorySize) : 0);
        }

        return data;
    }

    private static int Resize(Image source, ResamplingFilter filter, int width, int height, ResizeWorkingSpace workingSpace = ResizeWorkingSpace.Encoded)
    {
        using var result = ImageWorkloads.ResizeCopy(source, new ResizeOptions(width, height) { Mode = ResizeMode.Stretch, Filter = filter, WorkingSpace = workingSpace, AllowUpscaling = true });
        return result.Width;
    }
}
