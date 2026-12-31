using System.Text;
using BenchmarkDotNet.Attributes;
using static Meziantou.Framework.Toml.Benchmarks.BenchmarkModels;

namespace Meziantou.Framework.Toml.Benchmarks;

/// <summary>
/// Serializes and deserializes a list of tables that have the same few keys, with descriptions of different kinds, with reflection-based and
/// generated metadata.
/// </summary>
[MemoryDiagnoser]
public class ServerListBenchmarks
{
    private static readonly TomlSerializerOptions Options = new() { PropertyNamingPolicy = TomlNamingPolicy.CamelCase };
    private string _toml = null!;
    private byte[] _utf8 = null!;
    private BenchmarkServerList _servers = null!;

    [Params("1", "1000", "200-non-ascii", "200-escapes", "200-new-lines", "200-empty", "200-null")]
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
            "200-new-lines" => (200, """first line\nsecond line\r\nthird line"""),
            "200-empty" => (200, ""),
            "200-null" => (200, "null"),
            _ => throw new InvalidOperationException("Unknown document"),
        };
        _toml = BenchmarkCorpus.CreateServers(count, description);
        _utf8 = Encoding.UTF8.GetBytes(_toml);
        _servers = TomlSerializer.Deserialize<BenchmarkServerList>(_utf8, Options)!;
        if (TomlSerializer.Deserialize<BenchmarkServerList>(_toml, Options)?.Servers?.Count != count || TomlSerializer.Deserialize(_toml, BenchmarkTomlContext.Default.BenchmarkServerList)?.Servers?.Count != count)
        {
            throw new InvalidOperationException("The document is not mapped to the model");
        }
    }

    [Benchmark(Baseline = true)]
    public object? Deserialize() => TomlSerializer.Deserialize<BenchmarkServerList>(_toml, Options);

    [Benchmark]
    public object? Deserialize_SourceGenerated() => TomlSerializer.Deserialize(_toml, BenchmarkTomlContext.Default.BenchmarkServerList);

    [Benchmark]
    public object? Deserialize_Utf8() => TomlSerializer.Deserialize<BenchmarkServerList>(_utf8, Options);

    [Benchmark]
    public object? Deserialize_Utf8_SourceGenerated() => TomlSerializer.Deserialize(_utf8, BenchmarkTomlContext.Default.BenchmarkServerList);

    [Benchmark]
    public string Serialize() => TomlSerializer.Serialize(_servers, Options);

    [Benchmark]
    public string Serialize_SourceGenerated() => TomlSerializer.Serialize(_servers, BenchmarkTomlContext.Default.BenchmarkServerList);
}
