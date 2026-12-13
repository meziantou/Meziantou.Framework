using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Uri.Benchmarks;

[MemoryDiagnoser]
public class QueryStringBenchmark
{
    private const string Url = "https://example.com/api/items?page=1&sort=name#top";
    private const string Query = "?page=1&sort=name&q=hello+world&filter=a%20b";

    private readonly Dictionary<string, string?> _parameters = new(StringComparer.Ordinal)
    {
        ["q"] = "hello world",
        ["filter"] = "active",
        ["limit"] = "50",
    };

    [Benchmark]
    public string AddQueryString_Single() => QueryStringUtilities.AddQueryString(Url, "q", "hello world");

    [Benchmark]
    public string AddQueryString_Dictionary() => QueryStringUtilities.AddQueryString(Url, _parameters);

    [Benchmark]
    public string AddOrReplaceQueryString() => QueryStringUtilities.AddOrReplaceQueryString(Url, "page", "2");

    [Benchmark]
    public QueryStringParameterCollection ParseQuery() => QueryStringUtilities.ParseQuery(Query);
}
