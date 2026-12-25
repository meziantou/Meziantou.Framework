## Meziantou.Framework.OpenTelemetryCollector

This package provides OpenTelemetry OTLP receiver endpoints for:

- HTTP (`/v1/logs`, `/v1/traces`, `/v1/metrics`), using either `application/x-protobuf` or `application/json` (OTLP/JSON)
- gRPC (`LogsService`, `TraceService`, `MetricsService`)

Responses use the same encoding as the request.

Compressed requests are handled by the ASP.NET Core request decompression middleware, so any encoding it supports
(`gzip`, `br`, `deflate`, or a custom provider) works:

<!-- ref:../../tests/Meziantou.Framework.OpenTelemetry.Tests/OpenTelemetryReceiverTests.cs;region=OpenTelemetryCollector_RequestDecompression;format=md-fenced-code-block;dedent=true -->
```csharp
builder.Services.AddRequestDecompression();

var app = builder.Build();
app.UseRequestDecompression();
app.MapOpenTelemetryReceiverEndpoints();
```
<!-- endref -->

The receiver API is abstract, so you can implement custom handling logic and register one or multiple receivers. A receiver
derives from `OpenTelemetryHandler` (`Meziantou.Framework.OpenTelemetryCollector` namespace) and overrides
`HandleLogsAsync`, `HandleTracesAsync` and `HandleMetricsAsync`.

For an in-memory implementation, use the `Meziantou.Framework.OpenTelemetryCollector.InMemory` package.

<!-- ref:../../samples/Meziantou.AspNetCore.Samples/OpenTelemetryCollectorExamples.cs;region=OpenTelemetryCollector_CustomReceiver;format=md-fenced-code-block;dedent=true -->
```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenTelemetryReceiver<MyReceiver>();

var app = builder.Build();
app.MapOpenTelemetryReceiverEndpoints();

app.Run();
```
<!-- endref -->

### Securing the endpoints

`MapOpenTelemetryReceiverEndpoints` returns an `IEndpointConventionBuilder`, so the usual endpoint conventions apply to
every mapped endpoint, HTTP and gRPC alike. An OTLP receiver is an unauthenticated write endpoint, so restrict it unless
it is only reachable from a trusted network:

<!-- ref:../../samples/Meziantou.AspNetCore.Samples/OpenTelemetryCollectorExamples.cs;region=OpenTelemetryCollector_SecureEndpoints;format=md-fenced-code-block;dedent=true -->
```csharp
app.MapOpenTelemetryReceiverEndpoints()
   .RequireAuthorization()
   .RequireRateLimiting("otlp");
```
<!-- endref -->

### Request sampling

Use request samplers to drop logs, traces, or metrics before they are dispatched to handlers:

<!-- ref:../../tests/Meziantou.Framework.OpenTelemetry.Tests/OpenTelemetryReceiverTests.cs;region=OpenTelemetryCollector_KeepOnlyNonEmptyRequestsSampler;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed class KeepOnlyNonEmptyRequestsSampler : OpenTelemetrySampler
{
    public override ValueTask<bool> ShouldSampleLogsAsync(OpenTelemetryHandlerContext context, ExportLogsServiceRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult(request.ResourceLogs.Count > 0);

    public override ValueTask<bool> ShouldSampleTracesAsync(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult(request.ResourceSpans.Count > 0);

    public override ValueTask<bool> ShouldSampleMetricsAsync(OpenTelemetryHandlerContext context, ExportMetricsServiceRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult(request.ResourceMetrics.Count > 0);
}
```
<!-- endref -->

Then add the sampler to the options of the receiver:

<!-- ref:../../tests/Meziantou.Framework.OpenTelemetry.Tests/OpenTelemetryReceiverTests.cs;region=OpenTelemetryCollector_RegisterSampler;format=md-fenced-code-block;dedent=true -->
```csharp
builder.Services.AddOpenTelemetryReceiver<MyReceiver>(options =>
{
    options.Samplers.Add(new KeepOnlyNonEmptyRequestsSampler());
});
```
<!-- endref -->

### Trace tail filtering

Use tail sampling for traces when child spans can arrive before the root span. The collector buffers spans per trace id and evaluates the sampler when:

- the root span is observed, or `DecisionDelay` after it
- or `MaxTraceDuration` is reached
- or the application stops

<!-- ref:../../tests/Meziantou.Framework.OpenTelemetry.Tests/OpenTelemetryReceiverTests.cs;region=OpenTelemetryCollector_TailSampling;format=md-fenced-code-block;dedent=true -->
```csharp
builder.Services.AddOpenTelemetryReceiver<MyReceiver>(options =>
{
    options.Samplers.Add(new OpenTelemetryTailSampler
    {
        MaxTraceDuration = TimeSpan.FromSeconds(30),
        MaxBufferedSpansPerTrace = 5000,
        MaxBufferedSpans = 100_000,
        OverflowPolicy = OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace,
        ShouldSample = static (context, _) =>
            ValueTask.FromResult(context.RootSpan?.Name?.Contains("critical", StringComparison.OrdinalIgnoreCase) is true),
    });
});
```
<!-- endref -->

Traces that never receive their root span are evaluated by a background sweep, so they are released even when no other
trace is received. The sweep runs every `SweepInterval`, which defaults to a quarter of `MaxTraceDuration`, or of
`DecisionDelay` when it is set and shorter, and to one hour at most.

The decision about a trace is remembered for `MaxTraceDuration` after its last span. The spans received after the
evaluation follow it, without another call to `ShouldSample`: they are dispatched when the trace was kept, and dropped
otherwise. Set `DecisionDelay` to wait for the spans of the other services after the root span, so that `ShouldSample`
sees them.

Once spans left the buffer they are dispatched to the handlers without a cancellation token: the originating request has
already been answered, so aborting the dispatch would silently discard buffered data belonging to other requests.

`OpenTelemetryTailBufferOverflowPolicy` configures what happens to a trace that grows beyond `MaxBufferedSpansPerTrace`:

- `DropWholeTrace`: drop the whole buffered trace
- `DropOldestSpans`: keep the root span and the newest spans
- `DropNewestSpans`: keep the root span and the oldest spans

`MaxBufferedSpans` and `MaxBufferedBytes` (the size of the spans serialized in Protobuf) are separate limits, over all
buffered traces. Exceeding one evicts whole traces, largest first, until the buffer is at 90% of the limit, so a trace that
is within `MaxBufferedSpansPerTrace` is never truncated because of unrelated traffic, and new traces keep being accepted
once the buffer is full.

A trace dropped as a whole — because it exceeded `MaxBufferedSpansPerTrace` under `DropWholeTrace`, or because it was
evicted to free global capacity — is remembered for `MaxTraceDuration`, so the spans of the same trace received later
are dropped too instead of being emitted as a fragment of the original trace.

Spans dropped because a trace exceeded its own limit are reported to the client that sent them (see below). A global
eviction reports the evicted spans that the current request sent. The other ones are only logged: they belong to traces
buffered by earlier requests, so reporting them in the response of whichever request happened to trigger the eviction
would describe records that request never sent.

A handler that throws while a buffered trace is dispatched is logged and skipped. Buffered traces are dispatched outside
of the request that produced them, so the failure never fails the request that happened to trigger the flush, and never
stops the remaining traces from being dispatched.

### Reporting rejected records

Samplers and handlers can report the records they could not accept. They are sent back to the client in the OTLP
`partial_success` response field:

<!-- ref:../../tests/Meziantou.Framework.OpenTelemetry.Tests/OpenTelemetryReceiverTests.cs;region=OpenTelemetryCollector_DropOversizedLogsHandler;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed class DropOversizedLogsHandler : OpenTelemetryHandler
{
    private const int MaxLogRecordsPerRequest = 100;

    public override ValueTask HandleLogsAsync(OpenTelemetryHandlerContext context, ExportLogsServiceRequest request, CancellationToken cancellationToken)
    {
        var rejected = Store(request);
        if (rejected > 0)
        {
            context.PartialSuccess.Reject(rejected, "The storage quota is exceeded");
        }

        return ValueTask.CompletedTask;
    }

    public override ValueTask HandleTracesAsync(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken)
        => ValueTask.CompletedTask;

    public override ValueTask HandleMetricsAsync(OpenTelemetryHandlerContext context, ExportMetricsServiceRequest request, CancellationToken cancellationToken)
        => ValueTask.CompletedTask;

    // Stores the log records that fit in the quota, and returns the number of the other ones
    private static int Store(ExportLogsServiceRequest request)
    {
        var count = request.ResourceLogs.Sum(resourceLogs => resourceLogs.ScopeLogs.Sum(scopeLogs => scopeLogs.LogRecords.Count));
        return Math.Max(0, count - MaxLogRecordsPerRequest);
    }
}
```
<!-- endref -->

Spans dropped by `OpenTelemetryTailSampler` because a buffer limit is reached, or because they have no trace id, are
reported the same way.
