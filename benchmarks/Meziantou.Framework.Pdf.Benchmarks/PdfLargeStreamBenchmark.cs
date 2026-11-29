#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// Opens and saves a document with a large stream of data that does not compress (the data of an image or of a font):
/// a save copies the data, and hashes it for the file identifier.
/// </summary>
[MemoryDiagnoser]
public class PdfLargeStreamBenchmark
{
    private byte[] _data = [];

    [Params(1, 8)]
    public int Megabytes { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4);
        var payload = new byte[Megabytes << 20];
        new Random(42).NextBytes(payload);
        document.Trailer[PdfName.Create("Payload")] = document.Objects.Add(new PdfStream(new PdfDictionary(), payload));
        _data = document.ToByteArray();
    }

    [Benchmark]
    public long Save()
    {
        using var stream = new MemoryStream(_data.Length + 4096);
        PdfDocument.Open(_data).Save(stream);
        return stream.Length;
    }

    [Benchmark]
    public long SaveLinearized()
    {
        using var stream = new MemoryStream(_data.Length + 4096);
        PdfDocument.Open(_data).Save(stream, new PdfSaveOptions { Linearize = true });
        return stream.Length;
    }
}
