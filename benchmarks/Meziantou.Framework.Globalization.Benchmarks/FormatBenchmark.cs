using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Globalization;

namespace Meziantou.Framework.GlobalizationBenchmarks;

/// <summary>The formatting of a value with a formatter kept in a field. The digits of "ar-EG" are not the ASCII digits.</summary>
[MemoryDiagnoser]
public class FormatBenchmark
{
    private static readonly DateTimeOffset Date = new(2026, 1, 3, 13, 5, 0, TimeSpan.Zero);
    private static readonly string[] Items = [.. Enumerable.Range(0, 1000).Select(i => "item" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))];

    private DateTimeFormatter _date = null!;
    private UnitFormatter _unit = null!;
    private CompactNumberFormatter _compactNumber = null!;
    private RelativeTimeFormatter _relativeTime = null!;
    private DurationFormatter _duration = null!;
    private ListFormatter _list = null!;

    [Params("en-US", "ar-EG")]
    public string Locale { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _date = DateTimeFormatter.Get(Locale, new DateTimeFormatOptions { DateStyle = DateTimeStyle.Medium });
        _unit = UnitFormatter.Get(Locale, "kilometer-per-hour");
        _compactNumber = CompactNumberFormatter.Get(Locale);
        _relativeTime = RelativeTimeFormatter.Get(Locale);
        _duration = DurationFormatter.Get(Locale);
        _list = ListFormatter.Get(Locale);
    }

    [Benchmark]
    public string FormatDate() => _date.Format(Date);

    [Benchmark]
    public string FormatUnit() => _unit.Format(1_234_567.5);

    [Benchmark]
    public string FormatCompactNumber() => _compactNumber.Format(15300);

    [Benchmark]
    public string FormatRelativeTime() => _relativeTime.Format(3, RelativeTimeUnit.Day);

    [Benchmark]
    public string FormatDuration() => _duration.Format(TimeSpan.FromMinutes(90));

    [Benchmark]
    public string FormatThreeItems() => _list.Format("a", "b", "c");

    [Benchmark]
    public string FormatThousandItems() => _list.Format(Items);
}
