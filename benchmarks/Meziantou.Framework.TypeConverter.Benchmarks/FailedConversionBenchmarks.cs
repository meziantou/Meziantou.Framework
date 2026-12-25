using System.Globalization;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.TypeConverter.Benchmarks;

[MemoryDiagnoser]
public class FailedConversionBenchmarks
{
    private static readonly object BooleanText = "true";
    private static readonly object InvalidText = "abc";
    private static readonly object OverflowingInt64 = 5_000_000_000L;
    private static readonly object Int32Text = "42";
    private static readonly object GuidText = "00000000-0000-0000-0000-000000000001";
    private static readonly object HashHexText = "#FF";
    private static readonly object DoubleText = "1.5";

    [Benchmark]
    public bool BooleanTextToBoolean() => ConvertUtilities.ChangeType<bool>(BooleanText, defaultValue: false, CultureInfo.InvariantCulture);

    [Benchmark]
    public int InvalidTextToInt32() => ConvertUtilities.ChangeType<int>(InvalidText, defaultValue: 0, CultureInfo.InvariantCulture);

    [Benchmark]
    public Guid InvalidTextToGuid() => ConvertUtilities.ChangeType<Guid>(InvalidText, defaultValue: default, CultureInfo.InvariantCulture);

    [Benchmark]
    public DateTime InvalidTextToDateTime() => ConvertUtilities.ChangeType<DateTime>(InvalidText, defaultValue: default, CultureInfo.InvariantCulture);

    [Benchmark]
    public DateTimeOffset InvalidTextToDateTimeOffset() => ConvertUtilities.ChangeType<DateTimeOffset>(InvalidText, defaultValue: default, CultureInfo.InvariantCulture);

    [Benchmark]
    public TimeSpan InvalidTextToTimeSpan() => ConvertUtilities.ChangeType<TimeSpan>(InvalidText, defaultValue: default, CultureInfo.InvariantCulture);

    [Benchmark]
    public DayOfWeek InvalidTextToEnum() => ConvertUtilities.ChangeType<DayOfWeek>(InvalidText, defaultValue: default, CultureInfo.InvariantCulture);

    [Benchmark]
    public bool InvalidTextToBoolean() => ConvertUtilities.ChangeType<bool>(InvalidText, defaultValue: false, CultureInfo.InvariantCulture);

    [Benchmark]
    public char InvalidTextToChar() => ConvertUtilities.ChangeType<char>(InvalidText, defaultValue: default, CultureInfo.InvariantCulture);

    [Benchmark]
    public Guid TextToGuid() => ConvertUtilities.ChangeType<Guid>(GuidText, defaultValue: default, CultureInfo.InvariantCulture);

    [Benchmark]
    public int OverflowingInt64ToInt32() => ConvertUtilities.ChangeType<int>(OverflowingInt64, defaultValue: 0, CultureInfo.InvariantCulture);

    [Benchmark]
    public int TextToInt32() => ConvertUtilities.ChangeType<int>(Int32Text, defaultValue: 0, CultureInfo.InvariantCulture);

    [Benchmark]
    public int HashHexTextToInt32() => ConvertUtilities.ChangeType<int>(HashHexText, defaultValue: 0, CultureInfo.InvariantCulture);

    [Benchmark]
    public double TextToDouble() => ConvertUtilities.ChangeType<double>(DoubleText, defaultValue: 0, CultureInfo.InvariantCulture);
}
