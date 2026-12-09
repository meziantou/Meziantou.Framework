using BenchmarkDotNet.Attributes;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector.Benchmarks;

/// <summary>
/// One export request that holds a complete trace (its root span included), received while other traces are buffered
/// waiting for their root span and other traces are remembered as dropped. The request is dispatched immediately, so the
/// state of the buffer is the same before every iteration.
/// </summary>
[MemoryDiagnoser]
public class TailSamplerBenchmarks
{
    private OpenTelemetryTraceTailSamplerHandler _handler = null!;
    private OpenTelemetryTailSampler _tailSampler = null!;
    private ExportTraceServiceRequest _request = null!;
    private OpenTelemetryHandlerContext _context;

    /// <summary>The number of traces waiting for their root span. The number of dropped traces is the same, up to the 10,000 the handler remembers.</summary>
    [Params(1_000, 10_000, 30_000)]
    public int BufferedTraces { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _handler = new OpenTelemetryTraceTailSamplerHandler(new FixedTimeProvider(), NullLogger<OpenTelemetryTraceTailSamplerHandler>.Instance);
        _tailSampler = new OpenTelemetryTailSampler
        {
            MaxBufferedSpans = 1_000_000,
            MaxBufferedSpansPerTrace = 1,
            OverflowPolicy = OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace,
        };
        _context = OpenTelemetryHandlerContext.CreateHttp("POST", new OpenTelemetryPartialSuccess());

        var traceIndex = 0;

        // A trace that sends two spans exceeds MaxBufferedSpansPerTrace and is remembered as dropped.
        var droppedTraces = Math.Min(BufferedTraces, 10_000);
        for (var i = 0; i < droppedTraces; i++)
        {
            var traceId = CreateId(16, ++traceIndex);
            Handle(CreateRequest(CreateSpan(traceId, parentSpanId: CreateId(8, 1)), CreateSpan(traceId, parentSpanId: CreateId(8, 2))));
        }

        // A span that has a parent leaves the trace buffered until its root span arrives.
        for (var i = 0; i < BufferedTraces; i++)
        {
            Handle(CreateRequest(CreateSpan(CreateId(16, ++traceIndex), parentSpanId: CreateId(8, 1))));
        }

        _request = CreateRequest(CreateSpan(CreateId(16, ++traceIndex), parentSpanId: ByteString.Empty));
    }

    [Benchmark]
    public ValueTask HandleAsync() => _handler.HandleAsync(_context, _request, _tailSampler, static (_, _, _) => ValueTask.CompletedTask, CancellationToken.None);

    private void Handle(ExportTraceServiceRequest request)
    {
        var task = _handler.HandleAsync(_context, request, _tailSampler, static (_, _, _) => ValueTask.CompletedTask, CancellationToken.None);
        if (!task.IsCompletedSuccessfully)
        {
            task.AsTask().GetAwaiter().GetResult();
        }
    }

    private static ByteString CreateId(int length, int value)
    {
        var bytes = new byte[length];
        BitConverter.TryWriteBytes(bytes, value);
        bytes[^1] = 1;
        return ByteString.CopyFrom(bytes);
    }

    private static Span CreateSpan(ByteString traceId, ByteString parentSpanId)
    {
        return new Span
        {
            TraceId = traceId,
            SpanId = CreateId(8, 3),
            ParentSpanId = parentSpanId,
            Name = "operation",
        };
    }

    private static ExportTraceServiceRequest CreateRequest(params Span[] spans)
    {
        var scopeSpans = new ScopeSpans();
        scopeSpans.Spans.AddRange(spans);
        var resourceSpans = new ResourceSpans();
        resourceSpans.ScopeSpans.Add(scopeSpans);
        var request = new ExportTraceServiceRequest();
        request.ResourceSpans.Add(resourceSpans);
        return request;
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
