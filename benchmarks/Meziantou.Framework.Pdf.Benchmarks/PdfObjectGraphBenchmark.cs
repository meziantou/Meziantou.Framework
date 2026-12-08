using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// The operations that walk every object of a document: an optimization plan and the resources a redaction retains. Every
/// page holds the node of the page tree (<c>/Parent</c>), the same font, graphics state and form: each of these objects has
/// as many holders as the document has pages.
/// </summary>
[MemoryDiagnoser]
public class PdfObjectGraphBenchmark
{
    private PdfDocument _document = null!;
    private PdfRedactionResult _redaction = null!;

    [Params(10_000)]
    public int PageCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var data = CreateDocument(PageCount);
        _document = PdfDocument.Open(data);

        // The form is shared by every page: the redaction replaces it on the first page only, so every other page retains it
        var redacted = PdfDocument.Open(data);
        _redaction = redacted.Pages[0].Redact([new PdfRectangle(0, 0, 595, 842)]);
    }

    [Benchmark]
    public int CreateOptimizationPlan()
    {
        var plan = PdfOptimizer.CreatePlan(_document, new PdfOptimizationOptions { PruneUnusedResources = true, CompressStreams = true });
        return plan.Actions.Count;
    }

    [Benchmark]
    public int FindRetainedResources() => _redaction.FindRetainedResources().Count;

    private static byte[] CreateDocument(int pageCount)
    {
        var document = new PdfDocument();
        var font = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var graphicsState = new PdfExtGState { FillAlpha = 0.5 };
        var form = document.CreateForm(new PdfRectangle(0, 0, 200, 50));
        form.CreateContentBuilder().DrawText("Header", font, 12, 10, 20);
        for (var i = 0; i < pageCount; i++)
        {
            var page = document.Pages.Add(PdfSize.A4);
            page.CreateContentBuilder()
                .DrawForm(form)
                .SetGraphicsState(graphicsState)
                .DrawText("Page " + i.ToString(System.Globalization.CultureInfo.InvariantCulture), font, 10, 40, 800);
        }

        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }
}
