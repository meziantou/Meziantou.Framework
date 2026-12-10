using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Yaml.Benchmarks;

/// <summary>Measures the serialization and deserialization of collections of value types, whose elements are read and written by a typed converter.</summary>
[MemoryDiagnoser]
public class CollectionBenchmarks
{
    private static readonly YamlSerializerOptions Options = new();

    private byte[] _integers = null!;
    private byte[] _numbers = null!;
    private byte[] _dictionary = null!;
    private Collection<DateTimeOffset> _dateTimeOffsets = null!;

    [Params(10_000)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _integers = Encoding.UTF8.GetBytes(YamlSerializer.Serialize(Enumerable.Range(0, Count).ToList(), Options));
        _numbers = Encoding.UTF8.GetBytes(YamlSerializer.Serialize(Enumerable.Range(0, Count).Select(i => i / 7.0).ToList(), Options));
        _dictionary = Encoding.UTF8.GetBytes(YamlSerializer.Serialize(Enumerable.Range(0, Count).ToDictionary(i => "key" + i.ToString(CultureInfo.InvariantCulture), i => i), Options));

        var start = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);
        _dateTimeOffsets = new Collection<DateTimeOffset>(Enumerable.Range(0, Count).Select(i => start.AddTicks(i * 1_234_567L)).ToList());
    }

    [Benchmark]
    public int DeserializeList() => YamlSerializer.Deserialize<List<int>>(_integers, Options)!.Count;

    [Benchmark]
    public int DeserializeArray() => YamlSerializer.Deserialize<int[]>(_integers, Options)!.Length;

    [Benchmark]
    public int DeserializeCollection() => YamlSerializer.Deserialize<Collection<double>>(_numbers, Options)!.Count;

    [Benchmark]
    public int DeserializeDictionary() => YamlSerializer.Deserialize<Dictionary<string, int>>(_dictionary, Options)!.Count;

    [Benchmark]
    public int SerializeDateTimeOffsets() => YamlSerializer.Serialize(_dateTimeOffsets, Options).Length;

    [Benchmark]
    public int SerializeDateTimeOffsetsToUtf8Bytes() => YamlSerializer.SerializeToUtf8Bytes(_dateTimeOffsets, Options).Length;
}
