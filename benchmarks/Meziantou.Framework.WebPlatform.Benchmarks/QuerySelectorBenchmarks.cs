using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Benchmarks;

[MemoryDiagnoser]
public class QuerySelectorBenchmarks
{
    private Document _document = null!;

    [Params("a", "div.mw-parser-output p a[href^='/wiki/']", "#content", "li:nth-child(2n+1) > a", "div:has(> table)")]
    public string Selector { get; set; } = "a";

    [GlobalSetup]
    public void Setup() => _document = HtmlDocumentParser.ParseDocument(BenchmarkData.Get("wikipedia"));

    [Benchmark]
    public int Meziantou() => _document.QuerySelectorAll(Selector).Count;
}

/// <summary>
/// Runs selectors nested in each other on small documents (25 elements, nested or siblings), and on deeper ones. Each level tries the
/// ancestors or the previous siblings again, unless their results are shared by the elements of the query.
/// </summary>
[MemoryDiagnoser]
public class NestedSelectorBenchmarks
{
    private const string Descendants = "Descendants";
    private const string Siblings = "Siblings";
    private const string NearestAncestor = "NearestAncestor";
    private const string NoMatch = "NoMatch";

    private Document _document = null!;
    private string _selector = "";

    [Params("not", "is")]
    public string PseudoClass { get; set; } = "not";

    [ParamsSource(nameof(Cases))]
    public (string Name, int Levels) Case { get; set; } = (Descendants, 1);

    public static IEnumerable<(string Name, int Levels)> Cases =>
    [
        (Descendants, 1), (Descendants, 2), (Descendants, 4), (Descendants, 8),
        (Siblings, 2), (Siblings, 4), (Siblings, 8),
        (NearestAncestor, 8),
        (NoMatch, 4),
    ];

    [GlobalSetup]
    public void Setup()
    {
        var (name, levels) = Case;
        var count = name == NoMatch ? 200 : 25;
        var html = new StringBuilder("<!DOCTYPE html><html><head><title>Nested selectors</title></head><body>");
        for (var i = 0; i < count; i++)
        {
            // Only the last element matches, except when the nearest ancestor of each element does
            var isStart = name == NearestAncestor || (name != NoMatch && i == count - 1 - levels);
            html.Append(CultureInfo.InvariantCulture, $"<div data-index=\"{i}\" class=\"{(isStart ? "start" : "other")}\">");
            if (name == Siblings)
            {
                html.Append("</div>");
            }
        }

        _document = HtmlDocumentParser.ParseDocument(html.ToString());
        _selector = ".start";
        var combinator = name == Siblings ? " ~ " : " ";
        for (var i = 0; i < levels; i++)
        {
            _selector = PseudoClass == "not" ? $"div:not(:not({_selector}{combinator}div))" : $":is({_selector}{combinator}div)";
        }
    }

    [Benchmark]
    public int QuerySelectorAll() => _document.QuerySelectorAll(_selector).Count;
}
