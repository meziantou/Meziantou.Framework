using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// Decodes images compressed with <c>FlateDecode</c> (no predictor) to RGBA pixels: a DeviceRGB image of 2000 x 1500
/// pixels, the same image with a gray soft mask of the same size, and a small image (200 x 150) whose soft mask has
/// 2000 x 1500 samples, where the decoding of the mask is most of the work.
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded benchmark data.")]
public class PdfRgbImageDecodeBenchmark
{
    private const int Width = 2000;
    private const int Height = 1500;

    private PdfImageOccurrence _image = null!;
    private PdfImageOccurrence _softMasked = null!;
    private PdfImageOccurrence _largeSoftMask = null!;

    [Params(4, 8)]
    public int BitsPerComponent { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(42);
        var maxValue = (1 << BitsPerComponent) - 1;

        // Gradients with some noise: a component per sample, in the order R, G, B
        var samples = Pack(Width * 3, Height, (x, y) => ((x / 3) + (x % 3 * y) + random.Next(0, 2)) & maxValue);
        var smallSamples = Pack(Width / 10 * 3, Height / 10, (x, y) => (x + y) & maxValue);
        var alpha = Pack(Width, Height, (x, y) => (x + y) & maxValue);

        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(Width, Height));
        var mask = document.Objects.Add(new PdfStream(CreateDictionary("DeviceGray", Width, Height), alpha));
        var image = new PdfStream(CreateDictionary("DeviceRGB", Width, Height), samples);
        var softMasked = new PdfStream(CreateDictionary("DeviceRGB", Width, Height), samples);
        softMasked.Dictionary[PdfName.Create("SMask")] = mask;
        var largeSoftMask = new PdfStream(CreateDictionary("DeviceRGB", Width / 10, Height / 10), smallSamples);
        largeSoftMask.Dictionary[PdfName.Create("SMask")] = mask;
        page.CreateContentBuilder().AppendRawContent("2000 0 0 1500 0 0 cm /Im1 Do /Im2 Do /Im3 Do"u8);
        page.Dictionary[PdfName.Create("Resources")] = new PdfDictionary
        {
            [PdfName.Create("XObject")] = new PdfDictionary
            {
                [PdfName.Create("Im1")] = document.Objects.Add(image),
                [PdfName.Create("Im2")] = document.Objects.Add(softMasked),
                [PdfName.Create("Im3")] = document.Objects.Add(largeSoftMask),
            },
        };

        var images = PdfDocument.Open(document.ToByteArray()).Pages[0].GetImages();
        _image = images.Single(image => image.Name == "Im1");
        _softMasked = images.Single(image => image.Name == "Im2");
        _largeSoftMask = images.Single(image => image.Name == "Im3");

        byte[] Pack(int samplesPerRow, int rows, Func<int, int, int> getSample)
        {
            var rowBytes = ((samplesPerRow * BitsPerComponent) + 7) / 8;
            var data = new byte[rowBytes * rows];
            for (var y = 0; y < rows; y++)
            {
                for (var x = 0; x < samplesPerRow; x++)
                {
                    var bit = x * BitsPerComponent;
                    data[(y * rowBytes) + (bit >> 3)] |= (byte)(getSample(x, y) << (8 - BitsPerComponent - (bit & 7)));
                }
            }

            return data;
        }
    }

    [Benchmark]
    public int Decode()
    {
        using var image = _image.Decode()!;
        return image.Width;
    }

    [Benchmark]
    public int DecodeSoftMasked()
    {
        using var image = _softMasked.Decode()!;
        return image.Width;
    }

    [Benchmark]
    public int DecodeLargeSoftMask()
    {
        using var image = _largeSoftMask.Decode()!;
        return image.Width;
    }

    private PdfDictionary CreateDictionary(string colorSpace, int width, int height) => new()
    {
        [PdfName.Create("Type")] = PdfName.Create("XObject"),
        [PdfName.Create("Subtype")] = PdfName.Create("Image"),
        [PdfName.Create("Width")] = PdfInteger.Get(width),
        [PdfName.Create("Height")] = PdfInteger.Get(height),
        [PdfName.Create("BitsPerComponent")] = PdfInteger.Get(BitsPerComponent),
        [PdfName.Create("ColorSpace")] = PdfName.Create(colorSpace),
    };
}
