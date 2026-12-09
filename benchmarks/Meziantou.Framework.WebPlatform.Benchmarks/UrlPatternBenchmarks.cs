using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Benchmarks;

// A router: most components of a pattern are wildcards or fixed text, and a URL is tested against many patterns
[MemoryDiagnoser]
public class UrlPatternBenchmarks
{
    private const string Url = "https://example.com/users/123";

    private UrlPattern _pattern = null!;
    private UrlPattern[] _patterns = null!;

    [GlobalSetup]
    public void Setup()
    {
        _pattern = new UrlPattern("https://example.com/users/:id");

        // Only the last pattern matches the URL
        _patterns = new UrlPattern[20];
        for (var i = 0; i < _patterns.Length - 1; i++)
        {
            _patterns[i] = new UrlPattern($"https://example.com/route{i}/:id");
        }

        _patterns[^1] = new UrlPattern("https://example.com/users/:id");
    }

    [Benchmark]
    public bool Test() => _pattern.Test(Url);

    [Benchmark]
    public UrlPatternResult? Exec() => _pattern.Exec(Url);

    [Benchmark]
    public bool Router_Test()
    {
        foreach (var pattern in _patterns)
        {
            if (pattern.Test(Url))
                return true;
        }

        return false;
    }

    [Benchmark]
    public UrlPatternResult? Router_Exec()
    {
        foreach (var pattern in _patterns)
        {
            if (pattern.Exec(Url) is { } result)
                return result;
        }

        return null;
    }
}
