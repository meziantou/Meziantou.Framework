using BenchmarkDotNet.Attributes;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector.Benchmarks;

/// <summary>Export requests that each add a trace of one span to a buffer that is full: traces are evicted to stay below the limit.</summary>
[MemoryDiagnoser]
public class TailSamplerFullBufferBenchmarks
{
    // Enough requests to include the evictions in every iteration, whatever the limit is
    private const int RequestCount = 20_000;

    private OpenTelemetryTraceTailSamplerHandler _handler = null!;
    private OpenTelemetryTailSampler _tailSampler = null!;
    private OpenTelemetryHandlerContext _context;
    private long _traceIndex;

    [Params(1_000, 25_000, 100_000)]
    public int MaxBufferedSpans { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _handler = new OpenTelemetryTraceTailSamplerHandler(TimeProvider.System, NullLogger<OpenTelemetryTraceTailSamplerHandler>.Instance);
        _tailSampler = new OpenTelemetryTailSampler { MaxBufferedSpans = MaxBufferedSpans, MaxTraceDuration = TimeSpan.FromDays(1) };
        _context = OpenTelemetryHandlerContext.CreateHttp("POST", new OpenTelemetryPartialSuccess());
        for (var i = 0; i < MaxBufferedSpans; i++)
        {
            AddTrace();
        }
    }

    [Benchmark(OperationsPerInvoke = RequestCount)]
    public void HandleAsync()
    {
        for (var i = 0; i < RequestCount; i++)
        {
            AddTrace();
        }
    }

    private void AddTrace()
    {
        var traceId = new byte[16];
        BitConverter.TryWriteBytes(traceId, ++_traceIndex);
        var span = new Span { TraceId = ByteString.CopyFrom(traceId), ParentSpanId = ByteString.CopyFrom(1), Name = "operation" };
        var request = new ExportTraceServiceRequest { ResourceSpans = { new ResourceSpans { ScopeSpans = { new ScopeSpans { Spans = { span } } } } } };
        var task = _handler.HandleAsync(_context, request, _tailSampler, static (_, _, _) => ValueTask.CompletedTask, CancellationToken.None);
        if (!task.IsCompletedSuccessfully)
        {
            task.AsTask().GetAwaiter().GetResult();
        }
    }
}
