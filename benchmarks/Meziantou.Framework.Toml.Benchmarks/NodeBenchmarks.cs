using System.Globalization;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Toml.Nodes;

namespace Meziantou.Framework.Toml.Benchmarks;

/// <summary>
/// Looks up every key of a <see cref="TomlTable"/>, which compares the keys until it is large enough to create a dictionary.
/// </summary>
[MemoryDiagnoser]
public class NodeBenchmarks
{
    private TomlTable _table = null!;
    private string[] _keys = null!;

    [Params(8, 12, 16, 32)]
    public int KeyCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        // Keys of a configuration file, looked up with strings that are not the instances stored in the table
        string[] names = ["name", "version", "downloads", "rating", "stable", "released", "authors", "description", "dependencies", "metadata", "license", "homepage", "repository", "keywords", "category", "score"];
        _table = [];
        _keys = new string[KeyCount];
        for (var i = 0; i < KeyCount; i++)
        {
            var key = i < names.Length ? names[i] : names[i % names.Length] + i.ToString(CultureInfo.InvariantCulture);
            _table[key] = i;
            _keys[i] = new string(key.AsSpan());
        }
    }

    [Benchmark]
    public int TomlTable_TryGetValue()
    {
        var found = 0;
        foreach (var key in _keys)
        {
            if (_table.TryGetValue(key, out _))
            {
                found++;
            }
        }

        return found;
    }
}
