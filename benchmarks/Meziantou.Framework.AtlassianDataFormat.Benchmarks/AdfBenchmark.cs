using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.AtlassianDataFormat.Benchmarks;

/// <summary>Parses a generated document of about 1 MB of JSON, and converts it to Markdown.</summary>
[MemoryDiagnoser]
public class AdfBenchmark
{
    private string _json = "";
    private AdfDocument _document = new();

    [GlobalSetup]
    public void Setup()
    {
        _json = BenchmarkDocument.CreateJson(targetLength: 1024 * 1024);
        _document = AdfDocument.Parse(_json);
    }

    [Benchmark]
    public AdfDocument Parse() => AdfDocument.Parse(_json);

    [Benchmark]
    public string ConvertToMarkdown() => AdfToMarkdown.Convert(_document);
}
