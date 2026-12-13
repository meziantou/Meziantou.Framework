using System.Globalization;
using System.Text.Json;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.JsonPath.Benchmarks;

/// <summary>
/// Enumerates the properties of documents whose names do not repeat: an object of 20,000 distinct names, and a document
/// of 5 properties. They are the worst cases of the sharing of the names, which <see cref="DescendantSegmentBenchmark"/> benefits from.
/// </summary>
[MemoryDiagnoser]
public class PropertyNameBenchmark
{
    private static readonly global::Meziantou.Framework.Json.JsonPath Name = global::Meziantou.Framework.Json.JsonPath.Parse("$..b");
    private static readonly global::Meziantou.Framework.Json.JsonPath Wildcard = global::Meziantou.Framework.Json.JsonPath.Parse("$..*");

    private JsonDocument _distinctNames = null!;
    private JsonDocument _small = null!;

    [GlobalSetup]
    public void Setup()
    {
        _distinctNames = JsonDocument.Parse("{" + string.Join(',', Enumerable.Range(0, 20_000).Select(i => string.Create(CultureInfo.InvariantCulture, $"\"key-{i:x}-{i * 7919}\":{i}"))) + "}");
        _small = JsonDocument.Parse("""{"a":1,"name":{"b":2,"c":3},"d":4}""");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _distinctNames.Dispose();
        _small.Dispose();
    }

    [Benchmark]
    public int JsonElement_DistinctNames_Name() => Name.Evaluate(_distinctNames).Count;

    [Benchmark]
    public int JsonElement_DistinctNames_Wildcard() => Wildcard.Evaluate(_distinctNames).Count;

    [Benchmark]
    public int JsonElement_Small_Name() => Name.Evaluate(_small).Count;

    [Benchmark]
    public int JsonElement_Small_Wildcard() => Wildcard.Evaluate(_small).Count;
}
