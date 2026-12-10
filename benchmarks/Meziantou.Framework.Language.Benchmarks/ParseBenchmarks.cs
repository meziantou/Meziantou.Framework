using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Language.Css;
using Meziantou.Framework.Language.Ini;
using Meziantou.Framework.Language.Json;
using Meziantou.Framework.Language.Toml;
using Meziantou.Framework.Language.Xml;

namespace Meziantou.Framework.Language.Benchmarks;

/// <summary>
/// Parses documents of about 100 KB into a full-fidelity syntax tree. Most of the cost is the lexer and the green nodes
/// it creates for each token and each piece of trivia.
/// </summary>
[MemoryDiagnoser]
public class ParseBenchmarks
{
    private readonly string _json = BenchmarkCorpus.CreateJson();
    private readonly string _css = BenchmarkCorpus.CreateCss();
    private readonly string _ini = BenchmarkCorpus.CreateIni();
    private readonly string _xml = BenchmarkCorpus.CreateXml();
    private readonly string _toml = BenchmarkCorpus.CreateTomlLockFile();

    [GlobalSetup]
    public void Setup()
    {
        // The documents are valid, so the benchmarks measure the common path rather than error recovery
        if (!JsonSyntaxTree.ParseText(_json).GetDiagnostics().IsEmpty ||
            !CssSyntaxTree.ParseText(_css).GetDiagnostics().IsEmpty ||
            !IniSyntaxTree.ParseText(_ini).GetDiagnostics().IsEmpty ||
            !XmlSyntaxTree.ParseText(_xml).GetDiagnostics().IsEmpty ||
            !TomlSyntaxTree.ParseText(_toml).GetDiagnostics().IsEmpty)
        {
            throw new InvalidOperationException("A document of the corpus has diagnostics");
        }
    }

    [Benchmark]
    public int Json() => JsonSyntaxTree.ParseText(_json).GetRoot().FullSpan.Length;

    [Benchmark]
    public int Css() => CssSyntaxTree.ParseText(_css).GetRoot().FullSpan.Length;

    [Benchmark]
    public int Ini() => IniSyntaxTree.ParseText(_ini).GetRoot().FullSpan.Length;

    [Benchmark]
    public int Xml() => XmlSyntaxTree.ParseText(_xml).GetRoot().FullSpan.Length;

    [Benchmark]
    public int Toml() => TomlSyntaxTree.ParseText(_toml).GetRoot().FullSpan.Length;
}
