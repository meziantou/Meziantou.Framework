using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Language.Css;
using Meziantou.Framework.Language.Ini;
using Meziantou.Framework.Language.Json;
using Meziantou.Framework.Language.Toml;
using Meziantou.Framework.Language.Xml;

namespace Meziantou.Framework.Language.Benchmarks;

/// <summary>
/// Writes parsed documents of about 200 KB back to text. The documents are indented and commented, so most tokens
/// carry a list of trivia rather than a single trivium.
/// </summary>
[MemoryDiagnoser]
public class ToFullStringBenchmarks
{
    private SyntaxNode _toml = null!;
    private SyntaxNode _css = null!;
    private SyntaxNode _ini = null!;
    private SyntaxNode _json = null!;
    private SyntaxNode _xml = null!;

    [GlobalSetup]
    public void Setup()
    {
        _toml = Parse(BenchmarkCorpus.CreateToml(count: 700), text => TomlSyntaxTree.ParseText(text).GetRoot());
        _css = Parse(BenchmarkCorpus.CreateCss(count: 560), text => CssSyntaxTree.ParseText(text).GetRoot());
        _ini = Parse(BenchmarkCorpus.CreateIni(count: 1200), text => IniSyntaxTree.ParseText(text).GetRoot());
        _json = Parse(BenchmarkCorpus.CreateJson(count: 650), text => JsonSyntaxTree.ParseText(text).GetRoot());
        _xml = Parse(BenchmarkCorpus.CreateXml(count: 690), text => XmlSyntaxTree.ParseText(text).GetRoot());
    }

    [Benchmark]
    public string Toml() => _toml.ToFullString();

    [Benchmark]
    public string Css() => _css.ToFullString();

    [Benchmark]
    public string Ini() => _ini.ToFullString();

    [Benchmark]
    public string Json() => _json.ToFullString();

    [Benchmark]
    public string Xml() => _xml.ToFullString();

    private static SyntaxNode Parse(string text, Func<string, SyntaxNode> parse)
    {
        var root = parse(text);

        // The documents are valid and round-trip, so the benchmarks measure the common path
        if (root.GetDiagnostics().Any() || root.ToFullString() != text)
            throw new InvalidOperationException("A document of the corpus has diagnostics or does not round-trip");

        return root;
    }
}
