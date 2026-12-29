using BenchmarkDotNet.Attributes;
using static Meziantou.Framework.Toml.Benchmarks.BenchmarkModels;

namespace Meziantou.Framework.Toml.Benchmarks;

/// <summary>
/// Deserializes a list of tables that have the same few keys, with descriptions of different kinds, with reflection-based and
/// generated metadata.
/// </summary>
[MemoryDiagnoser]
public class ServerListBenchmarks
{
    private static readonly TomlSerializerOptions Options = new() { PropertyNamingPolicy = TomlNamingPolicy.CamelCase };
    private string _toml = null!;

    [Params("1", "1000", "200-non-ascii", "200-escapes", "200-empty")]
    public string Document { get; set; } = null!;

    [GlobalSetup]
    public void Setup()
    {
        var (count, description) = Document switch
        {
            "1" => (1, "The main server"),
            "1000" => (1000, "The main server"),
            "200-non-ascii" => (200, "Serveur dédié à Montréal, 日本語"),
            "200-escapes" => (200, """A \"quoted\" text\twith \\ escapes"""),
            "200-empty" => (200, ""),
            _ => throw new InvalidOperationException("Unknown document"),
        };
        _toml = BenchmarkCorpus.CreateServers(count, description);
        if (TomlSerializer.Deserialize<BenchmarkServerList>(_toml, Options)?.Servers?.Count != count || TomlSerializer.Deserialize(_toml, BenchmarkTomlContext.Default.BenchmarkServerList)?.Servers?.Count != count)
        {
            throw new InvalidOperationException("The document is not mapped to the model");
        }
    }

    [Benchmark(Baseline = true)]
    public object? Deserialize() => TomlSerializer.Deserialize<BenchmarkServerList>(_toml, Options);

    [Benchmark]
    public object? Deserialize_SourceGenerated() => TomlSerializer.Deserialize(_toml, BenchmarkTomlContext.Default.BenchmarkServerList);
}
