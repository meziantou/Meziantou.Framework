using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>Removes the unused resources of a document of 20 pages of text: each page has a font and a color space its content does not use.</summary>
[MemoryDiagnoser]
public class PdfOptimizerBenchmark
{
    private const int PageCount = 20;

    private static readonly PdfOptimizationOptions Options = new() { PruneUnusedResources = true, PruneUnreachableObjects = true };

    private byte[] _data = [];

    [GlobalSetup]
    public void Setup()
    {
        var document = PdfBenchmark.CreateDocument(PageCount);
        foreach (var page in document.Pages)
        {
            var resources = page.Resources ?? throw new InvalidOperationException("The page has no resources");
            var fonts = resources.Get<PdfDictionary>(PdfName.Create("Font")) ?? throw new InvalidOperationException("The page has no fonts");
            fonts[PdfName.Create("Unused")] = document.Objects.Add(new PdfDictionary
            {
                [PdfName.Create("Type")] = PdfName.Create("Font"),
                [PdfName.Create("Subtype")] = PdfName.Create("Type1"),
                [PdfName.Create("BaseFont")] = PdfName.Create("Courier"),
            });
            resources[PdfName.Create("ColorSpace")] = new PdfDictionary
            {
                [PdfName.Create("Unused")] = new PdfArray([PdfName.Create("CalGray"), new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(0.9505, 1, 1.089) }]),
            };
        }

        _data = document.ToByteArray();
    }

    [Benchmark]
    public int Optimize()
    {
        var plan = PdfOptimizer.CreatePlan(PdfDocument.Open(_data), Options);
        return PdfOptimizer.Apply(plan).Count;
    }
}
