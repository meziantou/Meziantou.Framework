using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Barcodes.Benchmarks;

[MemoryDiagnoser]
public class EncodingBenchmarks
{
    private const string Url = "https://www.meziantou.net/";

    private static readonly string Text = string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog. 0123456789 ", 5));

    private const string Digits = "314159265358979332384626433832795028841971693993751058209749";

    private const string Utf8 = "Žluťoučký kůň úpěl ďábelské ódy — Žluťoučký kůň úpěl ďábelské ódy — Žluťoučk";

    private static readonly string LongText = string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog, then it sleeps. ", 20));

    private static readonly string LargestNumeric = string.Concat(Enumerable.Repeat(Digits, 119))[..7089];

    private static readonly string Kanji = string.Concat(Enumerable.Repeat("日本語漢字東京都大阪府京都市北海道", 6))[..90];

    private static readonly byte[] LargeBinary = CreateBinary(2000);

    // Version 2 (25x25)
    [Benchmark]
    public QRCode QRCode_Url() => QRCode.Create(Url, ErrorCorrectionLevel.M);

    // Version 12 (65x65): letters, digits and punctuation, so the segment optimizer has work to do
    [Benchmark]
    public QRCode QRCode_Text() => QRCode.Create(Text, ErrorCorrectionLevel.M);

    // Version 33 (149x149)
    [Benchmark]
    public QRCode QRCode_LargeBinary() => QRCode.Create(LargeBinary, ErrorCorrectionLevel.L);

    // Version 29 (133x133): a single byte segment
    [Benchmark]
    public QRCode QRCode_LongText() => QRCode.Create(LongText, ErrorCorrectionLevel.M);

    // Version 40 (177x177): the most digits that a symbol holds
    [Benchmark]
    public QRCode QRCode_LargestNumeric() => QRCode.Create(LargestNumeric, ErrorCorrectionLevel.L);

    // Version 3 (29x29): a byte segment, then a numeric one
    [Benchmark]
    public QRCode QRCode_Identifier() => QRCode.Create("order-" + Digits, ErrorCorrectionLevel.M);

    // Version 2 (25x25)
    [Benchmark]
    public QRCode QRCode_Numeric() => QRCode.Create(Digits, ErrorCorrectionLevel.M);

    // Version 3 (29x29)
    [Benchmark]
    public QRCode QRCode_Alphanumeric() => QRCode.Create("HELLO WORLD 1234 PRODUCT CODE ABC-42", ErrorCorrectionLevel.Q);

    // Version 8 (49x49)
    [Benchmark]
    public QRCode QRCode_Kanji() => QRCode.Create(Kanji, ErrorCorrectionLevel.M);

    // Version 6 (41x41): characters of 1 to 3 bytes in UTF-8
    [Benchmark]
    public QRCode QRCode_Utf8() => QRCode.Create(Utf8, ErrorCorrectionLevel.M);

    // Version 7 (45x45): the ECI designator of UTF-8 precedes the text
    [Benchmark]
    public QRCode QRCode_Utf8Eci() => QRCode.Create(Utf8, ErrorCorrectionLevel.M, new QRCodeOptions { EciAssignmentNumber = 26 });

    // The text of QRCode_Text with the highest error correction level
    [Benchmark]
    public QRCode QRCode_HighErrorCorrection() => QRCode.Create(Text, ErrorCorrectionLevel.H);

    [Benchmark]
    public QRCode MicroQR() => QRCode.CreateMicroQR("0123456789ABCDEF", ErrorCorrectionLevel.L);

    [Benchmark]
    public QRCode RMQR() => QRCode.CreateRMQR(Url, ErrorCorrectionLevel.M);

    [Benchmark]
    public Barcode2D DataMatrix() => Barcode2D.CreateDataMatrix(Text);

    [Benchmark]
    public Barcode2D Pdf417() => Barcode2D.CreatePdf417(Text);

    [Benchmark]
    public Barcode2D Aztec() => Barcode2D.CreateAztec(Text);

    [Benchmark]
    public Barcode Code128() => Barcode.CreateCode128("Meziantou.Framework.Barcodes 0123456789");

    [Benchmark]
    public Barcode Ean13() => Barcode.CreateEan13("590123412345");

    private static byte[] CreateBinary(int length)
    {
        // Deterministic bytes that spread over the whole range
        var result = new byte[length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = (byte)((i * 167) + (i >> 3));
        }

        return result;
    }
}
