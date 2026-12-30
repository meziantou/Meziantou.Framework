using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Barcodes.Benchmarks;

/// <summary>Reads the symbols of <see cref="EncodingBenchmarks"/> from their modules.</summary>
[MemoryDiagnoser]
[SuppressMessage("Performance", "CA1814:Prefer jagged arrays over multidimensional", Justification = "The type that the decoder reads")]
public class DecodingBenchmarks
{
    private static readonly EncodingBenchmarks Symbols = new();

    private readonly bool[,] _numeric = GetModules(Symbols.QRCode_Numeric());
    private readonly bool[,] _url = GetModules(Symbols.QRCode_Url());
    private readonly bool[,] _alphanumeric = GetModules(Symbols.QRCode_Alphanumeric());
    private readonly bool[,] _kanji = GetModules(Symbols.QRCode_Kanji());
    private readonly bool[,] _utf8 = GetModules(Symbols.QRCode_Utf8());
    private readonly bool[,] _utf8Eci = GetModules(Symbols.QRCode_Utf8Eci());
    private readonly bool[,] _longText = GetModules(Symbols.QRCode_LongText());
    private readonly bool[,] _largestNumeric = GetModules(Symbols.QRCode_LargestNumeric());
    private readonly bool[,] _damaged = Damage(GetModules(Symbols.QRCode_HighErrorCorrection()));
    private readonly bool[,] _microQR = GetModules(Symbols.MicroQR());
    private readonly bool[,] _rmqr = GetModules(Symbols.RMQR());

    [Benchmark]
    public QRCodeDecodeResult Numeric() => QRCodeDecoder.Decode(_numeric);

    [Benchmark]
    public QRCodeDecodeResult Url() => QRCodeDecoder.Decode(_url);

    [Benchmark]
    public QRCodeDecodeResult Alphanumeric() => QRCodeDecoder.Decode(_alphanumeric);

    [Benchmark]
    public QRCodeDecodeResult Kanji() => QRCodeDecoder.Decode(_kanji);

    [Benchmark]
    public QRCodeDecodeResult Utf8() => QRCodeDecoder.Decode(_utf8);

    [Benchmark]
    public QRCodeDecodeResult Utf8Eci() => QRCodeDecoder.Decode(_utf8Eci);

    [Benchmark]
    public QRCodeDecodeResult LongText() => QRCodeDecoder.Decode(_longText);

    [Benchmark]
    public QRCodeDecodeResult LargestNumeric() => QRCodeDecoder.Decode(_largestNumeric);

    // Every block has errors
    [Benchmark]
    public QRCodeDecodeResult Damaged() => QRCodeDecoder.Decode(_damaged);

    [Benchmark]
    public QRCodeDecodeResult MicroQR() => QRCodeDecoder.Decode(_microQR);

    [Benchmark]
    public QRCodeDecodeResult RMQR() => QRCodeDecoder.Decode(_rmqr);

    private static bool[,] GetModules(QRCode qrCode)
    {
        var modules = new bool[qrCode.Height, qrCode.Width];
        for (var row = 0; row < qrCode.Height; row++)
        {
            for (var column = 0; column < qrCode.Width; column++)
            {
                modules[row, column] = qrCode[row, column];
            }
        }

        return modules;
    }

    // Flips modules spread over the symbol, away from the finder patterns and the format information
    private static bool[,] Damage(bool[,] modules)
    {
        var size = modules.GetLength(0);
        for (var row = 9; row < size - 9; row += 7)
        {
            for (var column = 9 + (row % 5); column < size - 9; column += 11)
            {
                modules[row, column] = !modules[row, column];
            }
        }

        return modules;
    }
}
