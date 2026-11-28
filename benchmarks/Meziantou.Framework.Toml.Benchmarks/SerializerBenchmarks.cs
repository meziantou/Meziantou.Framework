using System.Buffers;
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Toml.Nodes;
using static Meziantou.Framework.Toml.Benchmarks.BenchmarkModels;

namespace Meziantou.Framework.Toml.Benchmarks;

/// <summary>
/// Serializes and deserializes the configuration of the benchmark corpus with reflection-based and generated metadata.
/// </summary>
[MemoryDiagnoser]
public class SerializerBenchmarks
{
    private string _toml = null!;
    private byte[] _utf8 = null!;
    private BenchmarkConfig _config = null!;
    private TomlTable _table = null!;
    private readonly ArrayBufferWriter<byte> _bufferWriter = new(256 * 1024);
    private static readonly TomlSerializerOptions Options = new() { PropertyNamingPolicy = TomlNamingPolicy.CamelCase };

    [GlobalSetup]
    public void Setup()
    {
        _toml = BenchmarkCorpus.CreateConfig(packageCount: 500);
        _utf8 = Encoding.UTF8.GetBytes(_toml);
        _config = TomlSerializer.Deserialize<BenchmarkConfig>(_toml, Options)!;
        _table = TomlTable.Parse(_toml);
        if (TomlSerializer.Deserialize<BenchmarkRecordConfig>(_utf8, Options)?.Packages is not { Count: 500 })
        {
            throw new InvalidOperationException("The corpus is not mapped to the record model");
        }

        if (_config.Packages is not { Count: 500 } || BenchmarkTomlContext.Default.BenchmarkConfig is null)
        {
            throw new InvalidOperationException("The corpus is not mapped to the model");
        }
    }

    [Benchmark(Baseline = true)]
    public object? Deserialize_String() => TomlSerializer.Deserialize<BenchmarkConfig>(_toml, Options);

    [Benchmark]
    public object? Deserialize_Utf8() => TomlSerializer.Deserialize<BenchmarkConfig>(_utf8, Options);

    [Benchmark]
    public object? Deserialize_Stream() => TomlSerializer.Deserialize<BenchmarkConfig>(new MemoryStream(_utf8, writable: false), Options);

    [Benchmark]
    public object? Deserialize_SourceGenerated() => TomlSerializer.Deserialize(_utf8, BenchmarkTomlContext.Default.BenchmarkConfig);

    [Benchmark]
    public object? Deserialize_Constructor() => TomlSerializer.Deserialize<BenchmarkRecordConfig>(_utf8, Options);

    [Benchmark]
    public object? Deserialize_Constructor_SourceGenerated() => TomlSerializer.Deserialize(_utf8, BenchmarkTomlContext.Default.BenchmarkRecordConfig);

    [Benchmark]
    public string Serialize_String() => TomlSerializer.Serialize(_config, Options);

    [Benchmark]
    public byte[] Serialize_Utf8() => TomlSerializer.SerializeToUtf8Bytes(_config, Options);

    [Benchmark]
    public byte[] Serialize_SourceGenerated() => TomlSerializer.SerializeToUtf8Bytes(_config, BenchmarkTomlContext.Default.BenchmarkConfig);

    // The output buffer is reused: no large array is allocated for the result
    [Benchmark]
    public int Serialize_BufferWriter()
    {
        _bufferWriter.ResetWrittenCount();
        TomlSerializer.Serialize(_bufferWriter, _config, Options);
        return _bufferWriter.WrittenCount;
    }

    [Benchmark]
    public int Serialize_BufferWriter_SourceGenerated()
    {
        _bufferWriter.ResetWrittenCount();
        TomlSerializer.Serialize(_bufferWriter, _config, BenchmarkTomlContext.Default.BenchmarkConfig);
        return _bufferWriter.WrittenCount;
    }

    [Benchmark]
    public string Serialize_TomlTable() => TomlSerializer.Serialize(_table);
}
