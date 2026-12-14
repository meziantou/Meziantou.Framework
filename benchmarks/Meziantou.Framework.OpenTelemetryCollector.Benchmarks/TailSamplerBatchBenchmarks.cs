using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry.Proto.Collector.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector.Benchmarks;

/// <summary>One export request of 300 spans that holds complete traces, so all of them are dispatched immediately.</summary>
[MemoryDiagnoser]
public class TailSamplerBatchBenchmarks
{
    private OpenTelemetryTraceTailSamplerHandler _handler = null!;
    private OpenTelemetryTailSampler _tailSampler = null!;
    private ExportTraceServiceRequest _request = null!;
    private OpenTelemetryHandlerContext _context;

    [Params(1, 20)]
    public int SpansPerTrace { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _handler = new OpenTelemetryTraceTailSamplerHandler(TimeProvider.System, NullLogger<OpenTelemetryTraceTailSamplerHandler>.Instance);
        _tailSampler = new OpenTelemetryTailSampler();
        _context = OpenTelemetryHandlerContext.CreateHttp("POST", new OpenTelemetryPartialSuccess());
        _request = TraceRequestFactory.Create(spanCount: 300, SpansPerTrace);
    }

    [Benchmark]
    public ValueTask HandleAsync() => _handler.HandleAsync(_context, _request, _tailSampler, static (_, _, _) => ValueTask.CompletedTask, CancellationToken.None);
}
