using BenchmarkDotNet.Attributes;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector.Benchmarks;

/// <summary>
/// One export request that holds a complete trace (its root span included), received while other traces are buffered
/// waiting for their root span and the handler remembers as many decisions as it can. The request is dispatched immediately,
/// so the state of the buffer is the same before every iteration. The results include the creation of the new trace id.
/// </summary>
[MemoryDiagnoser]
public class TailSamplerBenchmarks
{
    private OpenTelemetryTraceTailSamplerHandler _handler = null!;
    private OpenTelemetryTailSampler _tailSampler = null!;
    private ExportTraceServiceRequest _request = null!;
    private Span _rootSpan = null!;
    private OpenTelemetryHandlerContext _context;
    private int _traceIndex;

    /// <summary>The number of traces waiting for their root span.</summary>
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

        // A trace that sends two spans exceeds MaxBufferedSpansPerTrace and is remembered as dropped.
        for (var i = 0; i < OpenTelemetryTraceTailSamplerHandler.MaxRememberedDecisionCount; i++)
        {
            var traceId = CreateId(16, ++_traceIndex);
            Handle(CreateRequest(CreateSpan(traceId, parentSpanId: CreateId(8, 1)), CreateSpan(traceId, parentSpanId: CreateId(8, 2))));
        }

        // A span that has a parent leaves the trace buffered until its root span arrives.
        for (var i = 0; i < BufferedTraces; i++)
        {
            Handle(CreateRequest(CreateSpan(CreateId(16, ++_traceIndex), parentSpanId: CreateId(8, 1))));
        }

        _rootSpan = CreateSpan(CreateId(16, ++_traceIndex), parentSpanId: ByteString.Empty);
        _request = CreateRequest(_rootSpan);
    }

    [Benchmark]
    public ValueTask HandleAsync()
    {
        // The handler applies the decision it remembers when it receives the same trace again
        _rootSpan.TraceId = CreateId(16, ++_traceIndex);
        return _handler.HandleAsync(_context, _request, _tailSampler, static (_, _, _) => ValueTask.CompletedTask, CancellationToken.None);
    }

    private void Handle(ExportTraceServiceRequest request)
    {
        // The partial success joins the messages of all the rejected spans, so each request needs its own
        var context = OpenTelemetryHandlerContext.CreateHttp("POST", new OpenTelemetryPartialSuccess());
        var task = _handler.HandleAsync(context, request, _tailSampler, static (_, _, _) => ValueTask.CompletedTask, CancellationToken.None);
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
