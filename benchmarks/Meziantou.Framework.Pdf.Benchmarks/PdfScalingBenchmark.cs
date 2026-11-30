using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// The operations whose time must stay proportional to the size of the document: appending pages one by one, and comparing
/// pages of elements of the same style, in the same order, in another order, or moved.
/// </summary>
[MemoryDiagnoser]
public class PdfScalingBenchmark
{
    private PdfPageElements _elements = null!;
    private PdfPageElements _same = null!;
    private PdfPageElements _reversed = null!;
    private PdfPageElements _moved = null!;

    [Params(8_000, 32_000)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _elements = Create(Enumerable.Range(0, Count), 0);
        _same = Create(Enumerable.Range(0, Count), 0);
        _reversed = Create(Enumerable.Range(0, Count).Reverse(), 0);
        _moved = Create(Enumerable.Range(0, Count), 1000);
    }

    [Benchmark]
    public int AppendPages()
    {
        var document = new PdfDocument();
        for (var i = 0; i < Count; i++)
        {
            document.Pages.Add(PdfSize.A4);
        }

        return document.Pages.Count;
    }

    [Benchmark]
    public bool CompareSameOrder() => PdfDocumentComparer.Compare(_elements, _same).HasChanges;

    [Benchmark]
    public bool CompareReversed() => PdfDocumentComparer.Compare(_elements, _reversed).HasChanges;

    [Benchmark]
    public bool CompareMoved() => PdfDocumentComparer.Compare(_elements, _moved).HasChanges;

    private static PdfPageElements Create(IEnumerable<int> indexes, double offset)
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var builder = page.CreateContentBuilder();
        foreach (var index in indexes)
        {
            builder.Rectangle(offset + (index % 200 * 2), index / 200 * 2, 1, 1).Fill();
        }

        return PdfPageElements.Create(page);
    }
}
