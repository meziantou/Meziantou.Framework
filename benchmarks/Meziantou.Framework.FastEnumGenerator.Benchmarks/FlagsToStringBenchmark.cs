using BenchmarkDotNet.Attributes;
using Meziantou.Framework.FastEnumGenerator.Benchmarks.Generated;

namespace Meziantou.Framework.FastEnumGenerator.Benchmarks;

/// <summary>Formats a value that has several flags, and that is not a declared member.</summary>
[MemoryDiagnoser]
public class FlagsToStringBenchmark
{
    private EightFlagsEnum _value;

    [Params(2, 3, 8)]
    public int FlagCount { get; set; }

    [GlobalSetup]
    public void Setup() => _value = (EightFlagsEnum)((1 << FlagCount) - 1);

    [Benchmark(Baseline = true)]
    public string EnumToString() => _value.ToString();

    [Benchmark]
    public string ToStringFast() => _value.ToStringFast();
}
