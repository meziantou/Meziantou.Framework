using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Scheduling.Benchmarks;

[MemoryDiagnoser]
public class CronExpressionBenchmarks
{
    private static readonly DateTime StartDate = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private CronExpression _expression = null!;

    [Params(
        "* * * * *",
        "*/15 * * * *",
        "0 9 * * 1-5",
        "0 0 L * *",
        "0 0 13 * 5",
        "0 0 29 2 *",
        "0 0 30 2 *")]
    public string Expression { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _expression = CronExpression.Parse(Expression);
    }

    /// <summary>Parses the expression and gets a single occurrence, so nothing an earlier enumeration computed is reused.</summary>
    [Benchmark]
    public DateTime ParseAndFirst() => CronExpression.Parse(Expression).GetNextOccurrences(StartDate).FirstOrDefault();

    /// <summary>Gets many occurrences. An expression that never matches has none.</summary>
    [Benchmark]
    public DateTime Take100()
    {
        var last = default(DateTime);
        foreach (var occurrence in _expression.GetNextOccurrences(StartDate).Take(100))
        {
            last = occurrence;
        }

        return last;
    }
}
