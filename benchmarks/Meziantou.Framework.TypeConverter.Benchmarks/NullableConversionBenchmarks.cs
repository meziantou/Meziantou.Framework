using System.Globalization;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.TypeConverter.Benchmarks;

[MemoryDiagnoser]
public class NullableConversionBenchmarks
{
    private static readonly object Int32Text = "12";
    private static readonly object EnumText = "Friday";

    [Benchmark(Baseline = true)]
    public int StringToInt32() => ConvertUtilities.ChangeType<int>(Int32Text, defaultValue: 0, CultureInfo.InvariantCulture);

    [Benchmark]
    public int? StringToNullableInt32() => ConvertUtilities.ChangeType<int?>(Int32Text, defaultValue: null, CultureInfo.InvariantCulture);

    [Benchmark]
    public DayOfWeek? StringToNullableEnum() => ConvertUtilities.ChangeType<DayOfWeek?>(EnumText, defaultValue: null, CultureInfo.InvariantCulture);

    [Benchmark]
    public object? StringToNullableInt32_NonGeneric() => ConvertUtilities.ChangeType(Int32Text, typeof(int?), defaultValue: null, CultureInfo.InvariantCulture);
}
