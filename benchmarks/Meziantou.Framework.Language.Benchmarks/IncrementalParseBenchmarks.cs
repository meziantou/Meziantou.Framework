using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Language.Css;
using Meziantou.Framework.Language.Json;

namespace Meziantou.Framework.Language.Benchmarks;

/// <summary>
/// Changes one character in the middle of a document of about 1 MB, as an editor does for each key, and compares it with
/// parsing the whole document.
/// </summary>
[MemoryDiagnoser]
public class IncrementalParseBenchmarks
{
    private JsonSyntaxTree _json = null!;
    private CssSyntaxTree _css = null!;
    private TextChange _jsonChange;
    private TextChange _cssChange;

    [GlobalSetup]
    public void Setup()
    {
        var json = BenchmarkCorpus.CreateJson(count: 4000);
        _json = JsonSyntaxTree.ParseText(json);
        _jsonChange = new TextChange(new TextSpan(json.IndexOf("item-2000", StringComparison.Ordinal), 1), "I");

        var css = BenchmarkCorpus.CreateCss(count: 2000);
        _css = CssSyntaxTree.ParseText(css);
        _cssChange = new TextChange(new TextSpan(css.IndexOf("background-1000", StringComparison.Ordinal), 1), "B");
    }

    [Benchmark]
    public int JsonFullParse() => JsonSyntaxTree.ParseText(_json.GetText().WithChanges([_jsonChange])).GetRoot().FullSpan.Length;

    [Benchmark]
    public int JsonEdit() => _json.WithChanges(_jsonChange).GetRoot().FullSpan.Length;

    [Benchmark]
    public int CssFullParse() => CssSyntaxTree.ParseText(_css.GetText().WithChanges([_cssChange])).GetRoot().FullSpan.Length;

    [Benchmark]
    public int CssEdit() => _css.WithChanges(_cssChange).GetRoot().FullSpan.Length;
}
