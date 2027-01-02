using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Barcodes;

namespace Meziantou.Framework.Barcodes.Benchmarks;

/// <summary>Finds and reads a QR code in an image of 800x640 pixels: a generated one, and a photograph, turned and with noise.</summary>
[MemoryDiagnoser]
public class ReadingBenchmarks : IDisposable
{
    private const int Width = 800;
    private const int Height = 640;

    private readonly QRCodeReadingOptions _options = new() { Types = [QRCodeType.Standard], MaximumResults = 1 };
    private readonly Image<Gray8> _generated = CreateImage(angle: 0, noise: 0);
    private readonly Image<Gray8> _photograph = CreateImage(angle: 0.3, noise: 30);

    [Benchmark]
    public IReadOnlyList<QRCodeImageResult> Generated() => Read(_generated);

    [Benchmark]
    public IReadOnlyList<QRCodeImageResult> Photograph() => Read(_photograph);

    public void Dispose()
    {
        _generated.Dispose();
        _photograph.Dispose();
        GC.SuppressFinalize(this);
    }

    private IReadOnlyList<QRCodeImageResult> Read(Image<Gray8> image)
    {
        var results = image.ReadQRCodes(_options);
        if (results.Count is not 1)
            throw new InvalidOperationException("The QR code is not read");

        return results;
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The noise of an image, the same one for each run")]
    private static Image<Gray8> CreateImage(double angle, int noise)
    {
        const double ModuleSize = 8;
        var qrCode = QRCode.Create("https://www.meziantou.net/reading-qr-codes.htm?lang=en");
        var random = new Random(42);
        var (sin, cos) = Math.SinCos(angle);
        var image = new Image<Gray8>(Width, Height);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var (dx, dy) = (x - (Width / 2), y - (Height / 2));
                var column = (int)Math.Floor((((dx * cos) + (dy * sin)) / ModuleSize) + (qrCode.Width / 2.0));
                var row = (int)Math.Floor((((dy * cos) - (dx * sin)) / ModuleSize) + (qrCode.Height / 2.0));
                var isDark = column >= 0 && row >= 0 && column < qrCode.Width && row < qrCode.Height && qrCode[row, column];
                image.Frames[0][x, y] = new Gray8((byte)((isDark ? 60 : 200) + random.Next(-noise, noise + 1)));
            }
        }

        return image;
    }
}
