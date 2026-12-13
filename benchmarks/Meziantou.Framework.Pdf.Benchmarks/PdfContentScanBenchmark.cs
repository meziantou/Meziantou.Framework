using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// Operations that read the whole content of the pages for a few names: the check of the color spaces of a PDF/A document
/// when it is saved, and the search of the images of the pages.
/// </summary>
[MemoryDiagnoser]
public class PdfContentScanBenchmark
{
    private const int PageCount = 20;
    private const string Words = "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat.";

    private static readonly string Paragraphs = string.Join('\n', Enumerable.Repeat(Words + " " + Words + " " + Words, 4));

    private byte[] _archive = [];
    private PdfDocument _images = null!;

    [GlobalSetup]
    public void Setup()
    {
        var font = PdfFont.Load(PdfEmbeddedFontBenchmark.ReadFont("NotoSans"));
        var archive = new PdfDocument { PdfAConformance = PdfAConformance.PdfA2B };
        for (var i = 0; i < PageCount; i++)
        {
            archive.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawTextBox(Paragraphs, font, 10, new PdfRectangle(40, 40, 555, 800));
        }

        _archive = archive.ToByteArray();

        // Small images between the lines of text, as the icons of a report
        var images = PdfBenchmark.CreateDocument(PageCount);
        using var pixels = new Image<Rgba32>(16, 16);
        var icon = PdfImage.FromImage(pixels);
        foreach (var page in images.Pages)
        {
            var builder = page.CreateContentBuilder();
            for (var i = 0; i < 40; i++)
            {
                builder.DrawImage(icon, 20.5, 780 - (i * 18.25), 12.5, 12.5);
            }
        }

        _images = PdfDocument.Open(images.ToByteArray());
    }

    [Benchmark]
    public int SavePdfA2B()
    {
        // The conformance is not read from the file: without it, nothing is checked
        var document = PdfDocument.Open(_archive);
        document.PdfAConformance = PdfAConformance.PdfA2B;
        return document.ToByteArray().Length;
    }

    [Benchmark]
    public int GetImages()
    {
        var count = 0;
        foreach (var page in _images.Pages)
        {
            count += page.GetImages().Count;
        }

        return count;
    }
}
