using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Scheduling.Benchmarks;

[MemoryDiagnoser]
public class NextOccurrenceBenchmarks
{
    private static readonly DateTime StartDate = new(2024, 1, 1, 9, 0, 0, DateTimeKind.Utc);

    private RecurrenceRule _rule = null!;

    [Params(
        "FREQ=DAILY",
        "FREQ=WEEKLY;BYDAY=MO,WE,FR",
        "FREQ=MONTHLY;BYDAY=-1FR",
        "FREQ=YEARLY;BYMONTH=3;BYDAY=2SU",
        "FREQ=HOURLY;BYMINUTE=0,30")]
    public string Rule { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _rule = RecurrenceRule.Parse(Rule);
    }

    /// <summary>Gets a single occurrence, so the cost is dominated by the creation of the evaluator.</summary>
    [Benchmark]
    public DateTime First() => _rule.GetNextOccurrences(StartDate).First();

    /// <summary>Gets many occurrences, so the cost is dominated by the evaluation of the periods.</summary>
    [Benchmark]
    public DateTime Take100()
    {
        var last = default(DateTime);
        foreach (var occurrence in _rule.GetNextOccurrences(StartDate).Take(100))
        {
            last = occurrence;
        }

        return last;
    }
}
