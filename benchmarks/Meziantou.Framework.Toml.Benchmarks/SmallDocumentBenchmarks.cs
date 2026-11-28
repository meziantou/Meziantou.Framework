using System.Buffers;
using System.Text;
using BenchmarkDotNet.Attributes;
using static Meziantou.Framework.Toml.Benchmarks.BenchmarkModels;

namespace Meziantou.Framework.Toml.Benchmarks;

/// <summary>
/// Serializes and deserializes a document of a few keys, like most configuration files: the cost of each call matters more
/// than the cost of each value.
/// </summary>
[MemoryDiagnoser]
public class SmallDocumentBenchmarks
{
    private const string Toml = """
        host = "localhost"
        port = 8080
        timeout = 30.5
        tags = ["web", "api"]
        """;

    private static readonly TomlSerializerOptions Options = new() { PropertyNamingPolicy = TomlNamingPolicy.CamelCase };
    private readonly byte[] _utf8 = Encoding.UTF8.GetBytes(Toml);
    private readonly ArrayBufferWriter<byte> _bufferWriter = new(1024);
    private BenchmarkServer _server = null!;

    [GlobalSetup]
    public void Setup()
    {
        _server = TomlSerializer.Deserialize<BenchmarkServer>(_utf8, Options)!;
        if (_server is not { Port: 8080, Tags.Count: 2 })
        {
            throw new InvalidOperationException("The document is not mapped to the model");
        }
    }

    [Benchmark]
    public object? Deserialize() => TomlSerializer.Deserialize<BenchmarkServer>(_utf8, Options);

    [Benchmark]
    public object? Deserialize_SourceGenerated() => TomlSerializer.Deserialize(_utf8, BenchmarkTomlContext.Default.BenchmarkServer);

    [Benchmark]
    public int Serialize()
    {
        _bufferWriter.ResetWrittenCount();
        TomlSerializer.Serialize(_bufferWriter, _server, Options);
        return _bufferWriter.WrittenCount;
    }

    [Benchmark]
    public int Serialize_SourceGenerated()
    {
        _bufferWriter.ResetWrittenCount();
        TomlSerializer.Serialize(_bufferWriter, _server, BenchmarkTomlContext.Default.BenchmarkServer);
        return _bufferWriter.WrittenCount;
    }
}
