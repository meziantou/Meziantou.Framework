using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.ChromiumTracing.Benchmarks;

[MemoryDiagnoser]
public class WriterBenchmarks
{
    private const int ConcurrentEventCount = 1000;

    private static readonly DateTimeOffset Timestamp = new(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);

    private readonly ChromiumTracingCompleteEvent _completeEvent = new()
    {
        Name = "My Operation",
        Category = "category1",
        Timestamp = Timestamp,
        Duration = TimeSpan.FromMilliseconds(150),
        ProcessId = 1234,
        ThreadId = 5,
    };

    private readonly ChromiumTracingInstantEvent _eventWithArguments = new()
    {
        Name = "My Instant",
        Category = "category1",
        Timestamp = Timestamp,
        ProcessId = 1234,
        ThreadId = 5,
        Arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["url"] = "https://example.com/some/path?query=value",
            ["status"] = 200,
            ["size"] = 123456L,
            ["cached"] = true,
        },
    };

    private ChromiumTracingWriter _writer = null!;

    [GlobalSetup]
    public void Setup()
    {
        _writer = ChromiumTracingWriter.Create(Stream.Null, streamOwned: false);
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        await _writer.DisposeAsync();
    }

    [Benchmark(Baseline = true)]
    public Task WriteCompleteEvent() => _writer.WriteEventAsync(_completeEvent);

    [Benchmark]
    public Task WriteEventWithArguments() => _writer.WriteEventAsync(_eventWithArguments);

    [Benchmark(OperationsPerInvoke = ConcurrentEventCount)]
    public Task WriteCompleteEventsConcurrently()
    {
        return Parallel.ForAsync(0, ConcurrentEventCount, async (_, cancellationToken) => await _writer.WriteEventAsync(_completeEvent, cancellationToken));
    }
}
