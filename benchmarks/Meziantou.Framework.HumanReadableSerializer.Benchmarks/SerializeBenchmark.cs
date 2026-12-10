using BenchmarkDotNet.Attributes;
using Meziantou.Framework.HumanReadable;

namespace Meziantou.Framework.HumanReadableSerializer.Benchmarks;

[MemoryDiagnoser]
public class SerializeBenchmark
{
    private IReadOnlyList<BenchmarkData.Order> _orders = [];
    private IReadOnlyList<BenchmarkData.Order> _singleOrder = [];
    private IReadOnlyList<string> _strings = [];
    private IReadOnlyList<BenchmarkData.Measurement> _measurements = [];
    private IReadOnlyList<BenchmarkData.DateValues> _dates = [];
    private Dictionary<string, int> _dictionary = [];
    private string _multilineText = "";
    private readonly HumanReadableSerializerOptions _showInvisibleCharactersOptions = new() { ShowInvisibleCharactersInValues = true };

    [GlobalSetup]
    public void Setup()
    {
        _orders = BenchmarkData.CreateOrders(100);
        _singleOrder = BenchmarkData.CreateOrders(1);
        _strings = BenchmarkData.CreateStrings(1000);
        _measurements = BenchmarkData.CreateMeasurements(1000);
        _dates = BenchmarkData.CreateDates(1000);
        _dictionary = BenchmarkData.CreateDictionary(1000);
        _multilineText = BenchmarkData.CreateMultilineText(1000);
    }

    [Benchmark]
    public string Orders() => HumanReadable.HumanReadableSerializer.Serialize(_orders);

    /// <summary>A new options instance has empty caches, as in a snapshot test that configures the serializer.</summary>
    [Benchmark]
    public string Order_NewOptions() => HumanReadable.HumanReadableSerializer.Serialize(_singleOrder, new HumanReadableSerializerOptions());

    [Benchmark]
    public string Strings() => HumanReadable.HumanReadableSerializer.Serialize(_strings);

    [Benchmark]
    public string Measurements() => HumanReadable.HumanReadableSerializer.Serialize(_measurements);

    [Benchmark]
    public string Dates() => HumanReadable.HumanReadableSerializer.Serialize(_dates);

    [Benchmark]
    public string Dictionary() => HumanReadable.HumanReadableSerializer.Serialize(_dictionary);

    [Benchmark]
    public string MultilineText() => HumanReadable.HumanReadableSerializer.Serialize(_multilineText);

    [Benchmark]
    public string Strings_ShowInvisibleCharacters() => HumanReadable.HumanReadableSerializer.Serialize(_strings, _showInvisibleCharactersOptions);

    [Benchmark]
    public string MultilineText_ShowInvisibleCharacters() => HumanReadable.HumanReadableSerializer.Serialize(_multilineText, _showInvisibleCharactersOptions);
}
