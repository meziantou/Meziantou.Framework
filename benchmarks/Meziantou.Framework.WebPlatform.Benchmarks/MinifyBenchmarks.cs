using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;

namespace Meziantou.Framework.WebPlatform.Benchmarks;

/// <summary>
/// Minifies a document with <see cref="HtmlMinifyFormatter"/>, which computes the styles of the elements to remove the
/// collapsible whitespace: deeply nested elements (whose cost must stay linear in the depth) and a real page.
/// </summary>
[MemoryDiagnoser]
public class MinifyBenchmarks
{
    private Document _document = null!;

    [Params("nested-10000", "nested-50000", "wikipedia-styled")]
    public string Document { get; set; } = "nested-10000";

    [GlobalSetup]
    public void Setup()
    {
        var html = Document.StartsWith("nested-", StringComparison.Ordinal)
            ? string.Concat(Enumerable.Repeat("<div>", int.Parse(Document["nested-".Length..], System.Globalization.CultureInfo.InvariantCulture)))
            : BenchmarkData.Get(Document);
        _document = HtmlDocumentParser.ParseDocument(html);
    }

    [Benchmark]
    public string Minify() => _document.ToHtml(new HtmlMinifyFormatter());
}
