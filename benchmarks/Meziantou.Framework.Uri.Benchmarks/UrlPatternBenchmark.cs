using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Uri.Benchmarks;

// A router: most components of a pattern are wildcards or fixed text, and a URL is tested against many patterns
[MemoryDiagnoser]
public class UrlPatternBenchmark
{
    private const string Url = "https://example.com/users/123";

    private UrlPattern _pattern = null!;
    private UrlPatternCollection _collection = null!;

    [GlobalSetup]
    public void Setup()
    {
        _pattern = UrlPattern.Create("https://example.com/users/:id");

        // Only the last pattern matches the URL
        _collection = [];
        for (var i = 0; i < 19; i++)
        {
            _collection.Add(UrlPattern.Create($"https://example.com/route{i}/:id"));
        }

        _collection.Add(UrlPattern.Create("https://example.com/users/:id"));
    }

    [Benchmark]
    public bool IsMatch() => _pattern.IsMatch(Url);

    [Benchmark]
    public UrlPatternResult? Match() => _pattern.Match(Url);

    [Benchmark]
    public bool Collection_IsMatch() => _collection.IsMatch(Url);

    [Benchmark]
    public UrlPatternResult? Collection_Match() => _collection.Match(Url);
}
