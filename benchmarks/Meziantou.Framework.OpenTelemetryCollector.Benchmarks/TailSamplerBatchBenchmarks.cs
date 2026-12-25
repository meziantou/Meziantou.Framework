using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry.Proto.Collector.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector.Benchmarks;

/// <summary>One export request of 300 spans that holds complete traces, so all of them are evaluated and dispatched immediately. The results include the creation of the new trace ids.</summary>
[MemoryDiagnoser]
public class TailSamplerBatchBenchmarks
{
    private OpenTelemetryTraceTailSamplerHandler _handler = null!;
    private OpenTelemetryTailSampler _tailSampler = null!;
    private ExportTraceServiceRequest _request = null!;
    private OpenTelemetryHandlerContext _context;
    private long _traceIndex;

    [Params(1, 20)]
    public int SpansPerTrace { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _handler = new OpenTelemetryTraceTailSamplerHandler(TimeProvider.System, NullLogger<OpenTelemetryTraceTailSamplerHandler>.Instance);
        _tailSampler = new OpenTelemetryTailSampler();
        _context = OpenTelemetryHandlerContext.CreateHttp("POST", new OpenTelemetryPartialSuccess());
        _request = TraceRequestFactory.Create(spanCount: 300, SpansPerTrace);

        // The handler remembers as many decisions as it can, so the state is the same before every iteration
        while (_traceIndex < OpenTelemetryTraceTailSamplerHandler.MaxRememberedDecisionCount)
        {
            var task = HandleAsync();
            if (!task.IsCompletedSuccessfully)
            {
                task.AsTask().GetAwaiter().GetResult();
            }
        }
    }

    [Benchmark]
    public ValueTask HandleAsync()
    {
        TraceRequestFactory.SetNewTraceIds(_request, SpansPerTrace, ref _traceIndex);
        return _handler.HandleAsync(_context, _request, _tailSampler, static (_, _, _) => ValueTask.CompletedTask, CancellationToken.None);
    }
}
