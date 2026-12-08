using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Barcodes.Benchmarks;

[MemoryDiagnoser]
public class EncodingBenchmarks
{
    private const string Url = "https://www.meziantou.net/";

    private static readonly string Text = string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog. 0123456789 ", 5));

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
