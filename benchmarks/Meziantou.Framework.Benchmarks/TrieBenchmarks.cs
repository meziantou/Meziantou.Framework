using System.Globalization;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Collections;

namespace Meziantou.Framework.Benchmarks;

/// <summary>Random hexadecimal keys: the first nodes of the trie have many children, and the other ones have a single child.</summary>
[MemoryDiagnoser]
public class TrieBenchmarks
{
    private string[] _keys = [];
    private string[] _searchedKeys = [];
    private string[] _prefixes = [];
    private Trie<int> _trie = new();

    [Params(1_000, 100_000)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
#pragma warning disable CA5394 // Do not use insecure randomness: the keys are the same for all the runs
        var random = new Random(42);
        _keys = Enumerable.Range(0, Count).Select(_ => random.NextInt64(1L << 48).ToString("x12", CultureInfo.InvariantCulture)).Distinct(StringComparer.Ordinal).ToArray();
        _searchedKeys = _keys.OrderBy(_ => random.Next()).Take(1_000).ToArray();
#pragma warning restore CA5394
        _prefixes = _searchedKeys.Take(100).Select(key => key[..3]).ToArray();
        _trie = Add();
    }

    [Benchmark]
    public Trie<int> Add()
    {
        var trie = new Trie<int>();
        foreach (var key in _keys)
        {
            trie.Add(key, key.Length);
        }

        return trie;
    }

    [Benchmark]
    public int TryGetValue()
    {
        var result = 0;
        foreach (var key in _searchedKeys)
        {
            if (_trie.TryGetValue(key, out var value))
            {
                result += value;
            }
        }

        return result;
    }

    [Benchmark]
    public int StartsWith()
    {
        var result = 0;
        foreach (var prefix in _prefixes)
        {
            foreach (var item in _trie.StartsWith(prefix))
            {
                result += item.Value;
            }
        }

        return result;
    }
}
