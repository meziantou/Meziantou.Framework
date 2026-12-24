using System.Runtime.Versioning;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Win32.Benchmarks;

/// <summary>Gets the type of extensions that are not in the cache, when the cache is full.</summary>
[MemoryDiagnoser]
[SupportedOSPlatform("windows10.0.17763")]
public class PerceivedTypeBenchmarks
{
    private const int LookupsPerThread = 1000;

    // More than the number of extensions that the cache holds
    private const int CachedExtensionCount = 5000;

    private string[] _extensions = null!;

    [Params(1, 8)]
    public int Threads { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        for (var i = 0; i < CachedExtensionCount; i++)
        {
            _ = Perceived.GetPerceivedType(string.Create(CultureInfo.InvariantCulture, $".cached{i}"));
        }

        _extensions = [.. Enumerable.Range(0, LookupsPerThread).Select(i => string.Create(CultureInfo.InvariantCulture, $".missing{i}"))];
    }

    /// <summary>Every thread does the same number of lookups, so the time is the same for any number of threads when they do not block each other.</summary>
    [Benchmark(OperationsPerInvoke = LookupsPerThread)]
    public void MissWithAFullCache()
    {
        var threads = new Thread[Threads];
        for (var i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(() =>
            {
                foreach (var extension in _extensions)
                {
                    _ = Perceived.GetPerceivedType(extension);
                }
            });
            threads[i].Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }
    }
}
