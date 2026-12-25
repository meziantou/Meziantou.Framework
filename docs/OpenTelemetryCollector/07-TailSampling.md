---
title: Tail sampling
description: Buffer the spans of each trace until its root span arrives, keep or drop the whole trace, and bound the memory used by the buffer.
---

[OpenTelemetryTailSampler](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler) keeps or drops traces as a whole. It buffers the spans of each trace, by trace id, and evaluates the trace when:

- its root span, the span without a parent span id, is received;
- or the trace has been buffered for [MaxTraceDuration](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxTraceDuration) without receiving its root span;
- or the application stops.

The spans of a kept trace are then passed to the handlers together, in one export request. The spans received later [follow the same decision](#spans-received-after-the-root-span).

## Keep some traces

Add the tail sampler to [Samplers](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryReceiverOptions.Samplers), and give it a [ShouldSample](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.ShouldSample) function that decides on a trace:

<!-- ref:../../tests/Meziantou.Framework.OpenTelemetry.Tests/OpenTelemetryReceiverTests.cs;region=OpenTelemetryCollector_TailSamplingByRootSpan;format=md-fenced-code-block;dedent=true -->
```csharp
var builder = WebApplication.CreateBuilder();
builder.WebHost.UseTestServer();
builder.Services.AddInMemoryOpenTelemetryReceiver(options =>
{
    // Keep only the traces of the checkout requests
    options.Samplers.Add(new OpenTelemetryTailSampler
    {
        MaxTraceDuration = TimeSpan.FromSeconds(30),
        ShouldSample = static (context, _) => ValueTask.FromResult(context.RootSpan?.Name is "POST /checkout"),
    });
});

await using var app = builder.Build();
app.MapOpenTelemetryReceiverEndpoints();
await app.StartAsync();
using var httpClient = app.GetTestClient();

var checkoutTraceId = ByteString.CopyFrom(Convert.FromHexString("5b8efff798038103d269b633813fc60c"));
var checkoutRootSpanId = ByteString.CopyFrom(Convert.FromHexString("eee19b7ec3c1b174"));
var healthTraceId = ByteString.CopyFrom(Convert.FromHexString("0af7651916cd43dd8448eb211c80319c"));

Span[] spans =
[
    // A child span arrives first: its trace is buffered until the root span, which has no parent span id, arrives
    new Span { TraceId = checkoutTraceId, SpanId = ByteString.CopyFrom(Convert.FromHexString("0102030405060708")), ParentSpanId = checkoutRootSpanId, Name = "SELECT cart" },
    new Span { TraceId = checkoutTraceId, SpanId = checkoutRootSpanId, Name = "POST /checkout" },
    new Span { TraceId = healthTraceId, SpanId = ByteString.CopyFrom(Convert.FromHexString("b7ad6b7169203331")), Name = "GET /health" },
];

foreach (var span in spans)
{
    var exportRequest = new ExportTraceServiceRequest { ResourceSpans = { new ResourceSpans { ScopeSpans = { new ScopeSpans { Spans = { span } } } } } };
    using var content = new ByteArrayContent(exportRequest.ToByteArray());
    content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
    using var response = await httpClient.PostAsync(new Uri("/v1/traces", UriKind.Relative), content);
    response.EnsureSuccessStatusCode();
}

// The spans of the checkout trace are dispatched together, in one export request; the health check trace is dropped
var receiver = app.Services.GetRequiredService<InMemoryOpenTelemetryHandler>();
var item = Assert.Single(receiver.Traces.OfType<OpenTelemetryTracesItem>());
Assert.Equal(
    ["SELECT cart", "POST /checkout"],
    item.Request.ResourceSpans.SelectMany(r => r.ScopeSpans).SelectMany(s => s.Spans).Select(s => s.Name).ToArray());
```
<!-- endref -->

[ShouldSample](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.ShouldSample) receives an [OpenTelemetryTailTraceContext](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext):

| Property | Description |
| --- | --- |
| [TraceId](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext.TraceId) | The trace id, in uppercase hexadecimal |
| [Spans](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext.Spans) | The buffered spans of the trace |
| [RootSpan](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext.RootSpan) | The root span, or `null` when it was not received |
| [IsRootSpanObserved](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext.IsRootSpanObserved) | Whether the root span was received |
| [TimedOut](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext.TimedOut) | Whether the trace is evaluated without its root span, because it reached [MaxTraceDuration](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxTraceDuration) or because the application stops |
| [FirstSpanReceivedAt](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext.FirstSpanReceivedAt) | When the first span of the trace was received |
| [EvaluationTime](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext.EvaluationTime) | When the trace is evaluated |
| [HandlerContext](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext.HandlerContext) | The context of the last request that added spans to the trace |

Without a [ShouldSample](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.ShouldSample) function, every trace is kept: the tail sampler then only groups the spans of each trace.

The spans of the dispatched request keep their resource and instrumentation scope, grouped as the clients sent them. Spans without a trace id are dropped, and reported to the client as a [partial success](04-CustomHandlers.md#report-rejected-records).

## Spans received after the root span

Each service exports its own spans, in batches, so the root span of the first service often arrives before the spans of the services it called. The sampler remembers its decision about a trace for [MaxTraceDuration](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxTraceDuration) after the last span of the trace: a span received after the evaluation is passed to the handlers when the trace was kept, in another export request, and dropped otherwise. [ShouldSample](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.ShouldSample) is not called again.

By default, the decision only sees the spans received before the root span, or in the same request. Set [DecisionDelay](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.DecisionDelay) to wait after the root span, so that [ShouldSample](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.ShouldSample) sees the spans of the other services, and the handlers receive them together:

<!-- ref:../../tests/Meziantou.Framework.OpenTelemetry.Tests/OpenTelemetryReceiverTests.cs;region=OpenTelemetryCollector_DecisionDelay;format=md-fenced-code-block;dedent=true -->
```csharp
services.Configure<OpenTelemetryReceiverOptions>(options =>
{
    options.Samplers.Add(new OpenTelemetryTailSampler
    {
        // Wait for the spans that the other services export after the root span
        DecisionDelay = TimeSpan.FromSeconds(10),
        ShouldSample = static (context, _) => ValueTask.FromResult(context.Spans.Any(span => span.Name is "POST /payment")),
    });
});
```
<!-- endref -->

The sampler remembers the decisions of the last 100,000 traces. The spans of a trace whose decision is forgotten are buffered as the ones of a new trace.

## Options

| Property | Default | Description |
| --- | --- | --- |
| [MaxTraceDuration](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxTraceDuration) | 2 minutes | How long a trace is buffered while waiting for its root span |
| [DecisionDelay](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.DecisionDelay) | 0 | How long to wait after the root span before evaluating the trace. A trace is never buffered longer than [MaxTraceDuration](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxTraceDuration) |
| [MaxBufferedSpansPerTrace](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxBufferedSpansPerTrace) | 5000 | How many spans a trace can buffer before [OverflowPolicy](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.OverflowPolicy) applies |
| [MaxBufferedSpans](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxBufferedSpans) | 100,000 | How many spans can be buffered over all traces |
| [MaxBufferedBytes](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxBufferedBytes) | 256 MB | The total size of the spans that can be buffered over all traces |
| [OverflowPolicy](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.OverflowPolicy) | [DropWholeTrace](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace) | What happens to a trace that exceeds [MaxBufferedSpansPerTrace](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxBufferedSpansPerTrace) |
| [SweepInterval](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.SweepInterval) | A quarter of [MaxTraceDuration](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxTraceDuration), or of [DecisionDelay](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.DecisionDelay) when it is set and shorter, and at most one hour | How often the buffered traces are checked for reaching [MaxTraceDuration](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxTraceDuration) or [DecisionDelay](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.DecisionDelay) |

[MaxTraceDuration](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxTraceDuration) and the limits must be greater than zero. [SweepInterval](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.SweepInterval) is the period of a timer: it must be between 1 millisecond and about 49.7 days.

## Traces that never complete

A trace whose root span never arrives is evaluated once it has been buffered for [MaxTraceDuration](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxTraceDuration), with [TimedOut](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext.TimedOut) set and [RootSpan](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext.RootSpan) set to `null`. A background service checks the buffered traces every [SweepInterval](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.SweepInterval), so such traces are released even when no other request is received. The service uses the `TimeProvider` of the service collection.

The buffered traces are also evaluated when the application stops, within the shutdown timeout of the host, with [TimedOut](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailTraceContext.TimedOut) set when their root span was not received. The traces that are still buffered when the timeout is reached are lost, which is logged.

## Bound the buffer

[OverflowPolicy](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.OverflowPolicy) applies to a trace that exceeds [MaxBufferedSpansPerTrace](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxBufferedSpansPerTrace):

| Value | Keeps |
| --- | --- |
| [DropWholeTrace](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace) | Nothing: the whole trace is dropped |
| [DropOldestSpans](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailBufferOverflowPolicy.DropOldestSpans) | The root span and the newest spans |
| [DropNewestSpans](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailBufferOverflowPolicy.DropNewestSpans) | The root span and the oldest spans |

[MaxBufferedSpans](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxBufferedSpans) and [MaxBufferedBytes](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxBufferedBytes) are separate limits, over all buffered traces. Exceeding one evicts whole traces, largest first, until the buffer is at 90% of the limit: a trace within [MaxBufferedSpansPerTrace](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxBufferedSpansPerTrace) is never truncated because of other traffic, and new traces are still accepted when the buffer is full.

[MaxBufferedBytes](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxBufferedBytes) counts the size of the spans, their resources and their scopes serialized in Protobuf. A resource or a scope that several spans of a request share is counted once. This is an approximation of the memory they use: a string uses two bytes per character in memory, so the buffer can use more than twice the limit.

A trace dropped as a whole, by [DropWholeTrace](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace) or by an eviction, is remembered for [MaxTraceDuration](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.MaxTraceDuration): the spans of the same trace received later are dropped too, instead of being dispatched as a fragment of the trace.

The spans dropped because a trace exceeded its own limit are reported to the client that sent them, as a [partial success](04-CustomHandlers.md#report-rejected-records). An eviction reports the spans that the current request sent. The other evicted spans are only logged: they belong to traces buffered by earlier requests.

## How dispatch works

- The other samplers of the list run first, on each request, whatever their position: the tail sampler only buffers the spans of the requests they keep. It only applies to traces: logs and metrics go to the handlers directly.
- Only one tail sampler can be added: a second one makes the receiver fail with an `InvalidOperationException`.
- A trace is dispatched by the request that completes it, or by the background service, not by the requests that sent its other spans. [ShouldSample](cref:Meziantou.Framework.OpenTelemetryCollector.OpenTelemetryTailSampler.ShouldSample) and the handlers receive `CancellationToken.None`, so a client that aborts its request does not discard the spans that other requests buffered. The partial successes reported once the client got its response are ignored.
- A handler that throws while a buffered trace is dispatched is logged and skipped: the failure never fails the request that triggered the dispatch, and the other traces are still dispatched.
