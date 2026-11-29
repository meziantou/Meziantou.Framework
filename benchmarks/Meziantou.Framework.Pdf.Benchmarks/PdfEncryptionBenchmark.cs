using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>Opens and saves a document encrypted with AES-256: the passwords are hashed by the 64 rounds or more of revision 6.</summary>
[MemoryDiagnoser]
public class PdfEncryptionBenchmark
{
    private byte[] _data = [];

    [GlobalSetup]
    public void Setup() => _data = CreateDocument().ToByteArray();

    [Benchmark]
    public int Open() => PdfDocument.Open(_data, new PdfReadOptions { Password = "user" }).Pages.Count;

    [Benchmark]
    public int Save() => CreateDocument().ToByteArray().Length;

    private static PdfDocument CreateDocument()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawText("Secret text", PdfFont.GetStandardFont(PdfStandardFont.Helvetica), 24, 60, 700);
        document.Encryption = new PdfEncryption("user", "owner") { Algorithm = PdfEncryptionAlgorithm.AesWith256BitKey };
        return document;
    }
}
