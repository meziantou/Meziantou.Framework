using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Http.Recording.Benchmarks;

// The fingerprint is computed once per replayed request, and once per entry when the recordings are loaded
[MemoryDiagnoser]
public class ComputeFingerprintBenchmark
{
    private HttpRecordingEntry _entry = null!;

    [Params("NoQuery", "Query", "Body")]
    public string Request { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _entry = Request switch
        {
            "NoQuery" => new() { Method = "GET", RequestUri = "https://api.example.com/v1/users/42/orders", StatusCode = 200 },
            "Query" => new() { Method = "GET", RequestUri = "https://api.example.com/v1/search?q=meziantou&page=2&pageSize=50&sort=created&filter=active", StatusCode = 200 },
            "Body" => new() { Method = "POST", RequestUri = "https://api.example.com/v1/orders", StatusCode = 200, RequestBody = [.. Enumerable.Range(0, 512).Select(i => (byte)i)] },
            _ => throw new InvalidOperationException($"Unknown request '{Request}'"),
        };
    }

    [Benchmark]
    public string ComputeFingerprint() => DefaultHttpRequestMatcher.Instance.ComputeFingerprint(_entry);
}
