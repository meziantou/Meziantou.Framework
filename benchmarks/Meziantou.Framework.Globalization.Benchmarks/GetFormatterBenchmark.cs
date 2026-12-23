using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Globalization;

namespace Meziantou.Framework.GlobalizationBenchmarks;

/// <summary>The calls to <c>Get</c> with a locale and options already used: applications call it each time they format a value.</summary>
[MemoryDiagnoser]
public class GetFormatterBenchmark
{
    private static readonly DateTimeFormatOptions DateOptions = new() { DateStyle = DateTimeStyle.Medium };

    [Params("en-US", "ar-EG-u-nu-latn")]
    public string Locale { get; set; } = "";

    [Benchmark]
    public object Date() => DateTimeFormatter.Get(Locale, DateOptions);

    [Benchmark]
    public object Unit() => UnitFormatter.Get(Locale, "kilometer-per-hour");

    [Benchmark]
    public object CompactNumber() => CompactNumberFormatter.Get(Locale);

    [Benchmark]
    public object RelativeTime() => RelativeTimeFormatter.Get(Locale);

    [Benchmark]
    public object Duration() => DurationFormatter.Get(Locale);

    [Benchmark]
    public object List() => ListFormatter.Get(Locale);

    [Benchmark]
    public object Names() => DisplayNames.Get(Locale);

    [Benchmark]
    public object Plural() => PluralRules.Get(Locale);
}
