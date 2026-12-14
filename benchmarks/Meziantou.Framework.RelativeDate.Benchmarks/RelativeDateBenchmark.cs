using System.Globalization;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.RelativeDateBenchmarks;

[MemoryDiagnoser]
public class RelativeDateBenchmark
{
    private static readonly DateTimeOffset Now = new(2024, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly CultureInfo _french = CultureInfo.GetCultureInfo("fr-FR");
    private readonly RelativeDate _minutesAgo = RelativeDate.Get(Now.AddMinutes(-5), new FixedTimeProvider());
    private readonly RelativeDate _inManyDays = RelativeDate.Get(Now.AddDays(3), new FixedTimeProvider());

    [Benchmark]
    public string MinutesAgo_Invariant() => _minutesAgo.ToString(format: null, CultureInfo.InvariantCulture);

    [Benchmark]
    public string MinutesAgo_French() => _minutesAgo.ToString(format: null, _french);

    [Benchmark]
    public int AlternatingFormats()
    {
        return _minutesAgo.ToString(format: null, CultureInfo.InvariantCulture).Length
            + _inManyDays.ToString(format: null, _french).Length;
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
