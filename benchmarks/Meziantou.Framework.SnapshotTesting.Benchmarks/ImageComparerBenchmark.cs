using System.IO.Compression;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.SnapshotTesting.Imaging;

namespace Meziantou.Framework.SnapshotTesting.Benchmarks;

/// <summary>
/// Measures <see cref="ImageComparer"/> on two snapshots whose bytes differ but whose pixels are equal: the same image
/// encoded with two PNG compression levels, as after an encoder change. Both images are decoded and every pixel is compared.
/// </summary>
[MemoryDiagnoser]
public class ImageComparerBenchmark
{
    private const int Width = 1920;
    private const int Height = 1080;

    private SnapshotData _expected = null!;
    private SnapshotData _actual = null!;

    /// <summary>Whether the image has an alpha channel: an RGBA PNG decodes to <see cref="Rgba32"/> pixels, an RGB one to <see cref="Rgb24"/>.</summary>
    [Params(true, false)]
    public bool HasAlpha { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        using var image = new Image<Rgba32>(Width, Height);
        image.Frames[0].ProcessPixelRows(HasAlpha, static (pixels, hasAlpha) =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                var row = pixels.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    // A gradient with noise, so the compression levels give different files; some transparent pixels
                    var noise = (int)(((uint)x * 73856093u ^ (uint)y * 19349663u) >> 29);
                    var alpha = hasAlpha && (x + y) % 97 == 0 ? (byte)0 : (byte)255;
                    row[x] = new Rgba32((byte)(x + noise), (byte)(y + noise), (byte)((x ^ y) + noise), alpha);
                }
            }
        });

        using var converted = HasAlpha ? null : image.CloneAs<Rgb24>();
        var source = (Image?)converted ?? image;
        _expected = new SnapshotData("png", Encode(source, new PngEncoder { CompressionLevel = CompressionLevel.Optimal }));
        _actual = new SnapshotData("png", Encode(source, new PngEncoder { CompressionLevel = CompressionLevel.Fastest }));
        if (_expected.Data.AsSpan().SequenceEqual(_actual.Data))
            throw new InvalidOperationException("The two compression levels must give different files.");

        if (!new ImageComparer().Equals(_expected, _actual))
            throw new InvalidOperationException("The two files must have the same pixels.");
    }

    [Benchmark]
    public bool Equals_SamePixelsDifferentBytes() => new ImageComparer().Equals(_expected, _actual);

    private static byte[] Encode(Image image, ImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }
}
