using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Assertions.Benchmarks;

/// <summary>
/// Measures how <c>Assert.Equivalent</c> pairs the items of collections whose order does not matter, when a lookup of
/// equal items does not find them: numbers of different types, and objects whose only member is a collection. The time
/// must stay close to linear.
/// </summary>
[MemoryDiagnoser]
public class EquivalentUnorderedBenchmark
{
    private readonly EquivalentOptions _ignoreOrder = new() { IgnoreCollectionOrder = true };

    private HashSet<int> _expectedSet = null!;
    private HashSet<long> _actualSet = null!;
    private ItemHolder[] _expectedObjects = null!;
    private ItemHolder[] _actualObjects = null!;

    [Params(1_000, 8_000)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _expectedSet = [.. Enumerable.Range(0, Count)];
        _actualSet = [.. Enumerable.Range(0, Count).Reverse().Select(i => (long)i)];
        _expectedObjects = [.. Enumerable.Range(0, Count).Select(i => new ItemHolder { Items = [i] })];
        _actualObjects = [.. Enumerable.Range(0, Count).Reverse().Select(i => new ItemHolder { Items = [i] })];
    }

    [Benchmark]
    public void SetsOfDifferentNumericTypes() => Assert.Equivalent(_expectedSet, _actualSet);

    [Benchmark]
    public void ObjectsWithOnlyACollection() => Assert.Equivalent(_expectedObjects, _actualObjects, _ignoreOrder);

    private sealed class ItemHolder
    {
        public int[]? Items { get; set; }
    }
}
