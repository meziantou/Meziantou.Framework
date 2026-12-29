using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Benchmarks;

[MemoryDiagnoser]
public class XPathBenchmarks
{
    private Document _document = null!;
    private XPathExpression _expression = null!;

    [Params(1000, 8000, 16000)]
    public int NodeCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var html = "<!DOCTYPE html><ul>" + string.Concat(Enumerable.Repeat("<li>x</li>", NodeCount)) + "</ul>";
        _document = HtmlDocumentParser.ParseDocument(html);
        _expression = _document.CreateExpression("//li");
        _ = _expression.Evaluate(_document, XPathResult.FirstOrderedNodeType).SingleNodeValue;
        _ = _expression.Evaluate(_document, XPathResult.OrderedNodeSnapshotType).SnapshotLength;
    }

    [Benchmark]
    public Node? FirstOrderedNode() => _expression.Evaluate(_document, XPathResult.FirstOrderedNodeType).SingleNodeValue;

    [Benchmark]
    public uint OrderedSnapshot() => _expression.Evaluate(_document, XPathResult.OrderedNodeSnapshotType).SnapshotLength;
}

/// <summary>The expressions whose nodes are sorted or counted, in a wide document (a list of 1,000 items) and in deep ones (nested elements).</summary>
[MemoryDiagnoser]
public class XPathExpressionBenchmarks
{
    private const string Wide = "wide";
    private const string Page = "page";

    private Document _document = null!;
    private XPathExpression _expression = null!;

    [ParamsSource(nameof(Cases))]
    public (string Document, string Expression) Case { get; set; }

    public static IEnumerable<(string Document, string Expression)> Cases =>
    [
        (Wide, "/html/body/ul/li[position() mod 3 = 2]"),
        (Wide, "//li[@data-index='10']/following-sibling::li"),
        (Wide, "//b/.. | //li[@title]"),
        (Wide, "//li[count(preceding-sibling::li) < 10]"),
        (Wide, "//li[@data-index='42']"),
        (Wide, "//ul/li[last()]"),
        (Wide, "//li//b"),
        (Page, "//div//a"),
        ("100", "//div//div"),
        ("400", "//div//div"),
        ("400", "//div//@id/.."),
        ("400", "//div/ancestor::div"),
    ];

    [GlobalSetup]
    public void Setup()
    {
        _document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>" + Case.Document switch
        {
            Wide => "<ul>" + string.Concat(Enumerable.Range(0, 1000).Select(i => $"<li data-index={i} class=c{i % 90 + 10}{(i % 5 == 0 ? " title=t" : "")}>x {i}{(i % 7 == 0 ? "<b>y</b>" : "")}</li>")) + "</ul>",
            Page => string.Concat(Enumerable.Repeat(string.Concat(Enumerable.Repeat("<div><p><a href=x>y</a></p>", 8)) + string.Concat(Enumerable.Repeat("</div>", 8)), 40)),
            var depth => string.Concat(Enumerable.Repeat("<div>", int.Parse(depth, System.Globalization.CultureInfo.InvariantCulture) - 1)) + "<div id=a>",
        });
        _expression = _document.CreateExpression(Case.Expression);
    }

    [Benchmark]
    public uint OrderedSnapshot() => _expression.Evaluate(_document, XPathResult.OrderedNodeSnapshotType).SnapshotLength;
}
