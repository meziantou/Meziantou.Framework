using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// Redacts a document of 20 pages of text: one area on each page, or a word everywhere. The document is opened again for
/// each call, as a redaction changes it. Each line has a filled rectangle behind it, so that the areas are also cut out of paths.
/// </summary>
[MemoryDiagnoser]
public class PdfRedactionBenchmark
{
    private const int PageCount = 20;

    private byte[] _data = [];

    [GlobalSetup]
    public void Setup() => _data = PdfBenchmark.CreateDocument(PageCount).ToByteArray();

    [Benchmark]
    public int Redact()
    {
        var document = PdfDocument.Open(_data);
        var count = 0;
        foreach (var page in document.Pages)
        {
            count += page.Redact([new PdfRectangle(100, 400, 250, 460)]).RemovedGlyphCount;
        }

        return count;
    }

    [Benchmark]
    public int RedactText() => PdfDocument.Open(_data).RedactText("dolor").RemovedGlyphCount;
}
