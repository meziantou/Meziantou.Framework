using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Meziantou.Framework.Fuzzing;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector.Fuzz;

/// <summary>
/// The conversion of the identifiers of an OTLP/JSON payload in one pass gives the result, or the exception, of the
/// conversion through a <see cref="System.Text.Json.Nodes.JsonNode"/>. The tail sampler never takes two decisions about a
/// trace, applies the decision to all its spans, and keeps its buffer within its limits. It groups the spans by resource and
/// scope as a search among all the groups does. The body of a request is read entirely, however it is split. The errors are
/// written in both encodings, whatever their message is.
/// </summary>
public static class OpenTelemetryCollectorFuzzTargets
{
    private static readonly string[] JsonTokens =
    [
        "{", "}", "[", "]", ",", ":", "\"", "\\\"", "\\\\", "\\/", "\\n", "\\u0041", "\\u00e9", "\\ud83d\\ude00", "\\ud800", "\\udc00",
        "null", "true", "false", "0", "-0", "1.5", "1e400", "é", "😀", "\uFEFF",
        "\"traceId\"", "\"trace_id\"", "\"spanId\"", "\"span_id\"", "\"parentSpanId\"", "\"parent_span_id\"", "\"trace\\u0049d\"",
        "\"5B8EFFF798038103D269B633813FC60C\"", "\"5b8efff798038103d269b633813fc60c\"", "\"EEE19B7EC3C1B174\"", "\"W47/95gDgQPSabYzgT/GDA==\"",
        "\"resourceSpans\"", "\"scopeSpans\"", "\"spans\"", "\"resourceLogs\"", "\"scopeLogs\"", "\"logRecords\"", "\"resourceMetrics\"", "\"scopeMetrics\"", "\"metrics\"",
        "\"name\"", "\"kind\"", "\"attributes\"", "\"key\"", "\"value\"", "\"stringValue\"", "\"intValue\"", "\"arrayValue\"", "\"kvlistValue\"", "\"bytesValue\"", "\"values\"", "\"body\"", "\"exemplars\"", "\"dataPoints\"", "\"gauge\"",
    ];

    private static readonly string[] JsonSeeds =
    [
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":"5B8EFFF798038103D269B633813FC60C","spanId":"EEE19B7EC3C1B174","parentSpanId":"EEE19B7EC3C1B173","name":"span"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":"5b8efff798038103d269b633813fc60c","spanId":"eee19b7ec3c1b174","parentSpanId":"","name":"span"}]}]}]}""",
        """{"resource_spans":[{"scope_spans":[{"spans":[{"trace_id":"5b8efff798038103d269b633813fc60c","span_id":"eee19b7ec3c1b174","parent_span_id":"eee19b7ec3c1b173"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":"W47/95gDgQPSabYzgT/GDA==","spanId":"7uGbfsPBsXQ="}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":5,"spanId":null,"parentSpanId":{"spanId":"EEE19B7EC3C1B174"}}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":"5B8EFFF798038103D269B633813FC60C","spanId":"EEE19B7EC3C1B174"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"spanId":"EEE19B7EC3C1B174","spanId":"EEE19B7EC3C1B175"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"name":"éé\n\t\/\"\\😀 é😀","kind":2,"startTimeUnixNano":"1700000000000000000","endTimeUnixNano":1700000000000000001}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"name":"\ud800"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"kind":2.5,"droppedAttributesCount":1e400,"status":{"code":-0}}]}]}]}""",
        """{"resourceLogs":[{"scopeLogs":[{"logRecords":[{"body":{"stringValue":"from-json"},"traceId":"5B8EFFF798038103D269B633813FC60C","spanId":"EEE19B7EC3C1B174","severityNumber":"SEVERITY_NUMBER_INFO"}]}]}]}""",
        """{"resourceLogs":[{"scopeLogs":[{"logRecords":[{"body":{"kvlistValue":{"values":[{"key":"traceId","value":{"arrayValue":{"values":[{"bytesValue":"AQID"},{"stringValue":"a"}]}}}]}}}]}]}]}""",
        """{"resourceMetrics":[{"scopeMetrics":[{"metrics":[{"name":"m","gauge":{"dataPoints":[{"asInt":"42","exemplars":[{"traceId":"5B8EFFF798038103D269B633813FC60C","spanId":"EEE19B7EC3C1B174"}]}]}}]}]}]}""",
        """ { "resourceSpans" : [ { "scopeSpans" : [ { "spans" : [ { "traceId" : "5B8EFFF798038103D269B633813FC60C" } ] } ] } ] } """,
        """{"resourceSpans":["5B8EFFF798038103D269B633813FC60C"]}""",
        """{}""",
        """null""",
        """[]""",
        """{} x""",
        """{"a":1,}""",
        "\uFEFF{}",
        string.Concat(Enumerable.Repeat("""{"a":""", 64)) + "1" + new string('}', 64),
        string.Concat(Enumerable.Repeat("""{"a":""", 65)) + "1" + new string('}', 65),
        "{" + string.Join(',', Enumerable.Range(0, 65).Select(i => "\"p" + (i % 64).ToString(CultureInfo.InvariantCulture) + "\":1")) + "}",
    ];

    /// <summary>
    /// <c>payload</c>, as received (not necessarily UTF-8): both conversions throw the same exception, or give the same
    /// JSON values, which the Protobuf JSON parser reads into the same requests.
    /// </summary>
    [FuzzTarget("opentelemetry-json-normalization")]
    [FuzzSeedSource(nameof(GetJsonSeeds))]
    [FuzzDictionary(nameof(JsonTokens))]
    internal static void JsonNormalization(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var expected = Capture(() => OpenTelemetryHttpPayload.NormalizeJsonWithDocument(bytes));
        var actual = Capture(() => OpenTelemetryHttpPayload.NormalizeJson(bytes));
        AssertSameOutcome(bytes, expected, actual);
        if (expected.Exception is not null)
            return;

        if (OpenTelemetryHttpPayload.TryNormalizeJsonInPlace(bytes, out var inPlace))
        {
            FuzzAssert.Equal(actual.Value, inPlace, "NormalizeJson does not use the conversion in place");
            FuzzAssert.True(Encoding.UTF8.GetByteCount(inPlace) <= bytes.Length, $"The conversion in place is longer than the payload: {inPlace}");
        }

        using (var expectedDocument = JsonDocument.Parse(expected.Value!))
        using (var actualDocument = JsonDocument.Parse(actual.Value!))
        {
            FuzzAssert.True(AreEqual(expectedDocument.RootElement, actualDocument.RootElement), $"The values differ\nInput: {Convert.ToHexString(bytes)}\nExpected: {expected.Value}\nActual: {actual.Value}");
        }

        AssertSameOutcome(bytes, Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportTraceServiceRequest>(expected.Value!)), Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportTraceServiceRequest>(actual.Value!)));
        AssertSameOutcome(bytes, Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportLogsServiceRequest>(expected.Value!)), Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportLogsServiceRequest>(actual.Value!)));
        AssertSameOutcome(bytes, Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportMetricsServiceRequest>(expected.Value!)), Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportMetricsServiceRequest>(actual.Value!)));
    }

    /// <summary>
    /// <c>duration, decision delay, span limit, buffer limit, buffer limit in bytes, overflow policy, trace count,
    /// operations</c>: each operation moves the clock (forward or backward), flushes the expired traces, or exports spans. The
    /// first bit of a span is set when it has a parent, the other ones select its trace.
    /// </summary>
    [FuzzTarget("opentelemetry-tail-sampler")]
    [FuzzSeedSource(nameof(GetTailSamplerSeeds))]
    internal static void TailSampler(ReadOnlySpan<byte> data)
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var handler = new OpenTelemetryTraceTailSamplerHandler(timeProvider, NullLogger<OpenTelemetryTraceTailSamplerHandler>.Instance);

        var decisions = new Dictionary<string, KnownDecision>(StringComparer.Ordinal);
        var requestSpans = new Dictionary<string, List<Span>>(StringComparer.Ordinal);
        var dispatchedSpans = new HashSet<ByteString>();
        var spansReceivedDuringTheEvaluation = new List<(ByteString SpanId, bool IsKept)>();
        var spanCountDuringTheEvaluation = 0;
        var tailSampler = new OpenTelemetryTailSampler
        {
            MaxTraceDuration = TimeSpan.FromSeconds(1 + (FuzzReader.ReadByte(ref data) % 60)),
            DecisionDelay = TimeSpan.FromSeconds(FuzzReader.ReadByte(ref data) % 8),
            MaxBufferedSpansPerTrace = 1 + (FuzzReader.ReadByte(ref data) % 8),
            MaxBufferedSpans = 1 + FuzzReader.ReadByte(ref data),
            MaxBufferedBytes = 1 + (FuzzReader.ReadByte(ref data) * 64),
            OverflowPolicy = (OpenTelemetryTailBufferOverflowPolicy)(FuzzReader.ReadByte(ref data) % 3),
        };
        tailSampler.ShouldSample = (context, _) =>
        {
            FuzzAssert.True(!decisions.TryGetValue(context.TraceId, out var previous) || previous.CanBeForgotten, $"The trace {context.TraceId} has two decisions");
            FuzzAssert.True(context.Spans.Count is > 0 && context.Spans.Count <= tailSampler.MaxBufferedSpansPerTrace, $"The trace has {context.Spans.Count} spans");
            FuzzAssert.Equal(context.RootSpan is null, context.TimedOut, "A trace with a root span is timed out, or the opposite");
            if (requestSpans.TryGetValue(context.TraceId, out var spans) && spans.Any(span => span.ParentSpanId.IsEmpty))
            {
                // The spans received after the deadline of their trace can be late: they are dispatched after its evaluation
                FuzzAssert.True(context.RootSpan is not null || context.EvaluationTime - context.FirstSpanReceivedAt >= tailSampler.MaxTraceDuration, "The root span of the request is lost");
            }

            // The trace ids differ in their first byte
            var isKept = context.TraceId[1] is not ('0' or '1');
            decisions[context.TraceId] = new KnownDecision { IsKept = isKept, LastSpanReceivedAt = timeProvider.UtcNow };
            if (context.TraceId[1] is '0' or '1' or '2')
            {
                SendSpanDuringTheEvaluation(context.TraceId, isKept);
            }

            return context.TraceId[1] is '1' ? throw new InvalidOperationException("Cannot decide") : ValueTask.FromResult(isKept);
        };

        // Another request must not wait for the decision, and its span follows it
        void SendSpanDuringTheEvaluation(string traceId, bool isKept)
        {
            var spanId = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(spanId, ++spanCountDuringTheEvaluation);
            spanId[^1] = 1;
            var span = new Span { TraceId = ByteString.CopyFrom(Convert.FromHexString(traceId)), SpanId = ByteString.CopyFrom(spanId), ParentSpanId = ByteString.CopyFrom(spanId) };
            var request = new ExportTraceServiceRequest { ResourceSpans = { new ResourceSpans { ScopeSpans = { new ScopeSpans { Spans = { span } } } } } };
            var partialSuccess = new OpenTelemetryPartialSuccess();
            var task = handler.HandleAsync(OpenTelemetryHandlerContext.CreateHttp("evaluation", partialSuccess), request, tailSampler, Dispatch, CancellationToken.None);
            FuzzAssert.True(task.IsCompletedSuccessfully, "A request waits for the decision of another one");
            if (partialSuccess.RejectedCount is 0)
            {
                spansReceivedDuringTheEvaluation.Add((span.SpanId, isKept));
            }
        }

        void AssertSpansReceivedDuringTheEvaluation()
        {
            foreach (var (spanId, isKept) in spansReceivedDuringTheEvaluation)
            {
                FuzzAssert.Equal(isKept, dispatchedSpans.Contains(spanId), "A span received during the evaluation of its trace does not follow the decision");
            }

            spansReceivedDuringTheEvaluation.Clear();
        }

        ValueTask Dispatch(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken)
        {
            foreach (var span in request.ResourceSpans.SelectMany(resourceSpans => resourceSpans.ScopeSpans).SelectMany(scopeSpans => scopeSpans.Spans))
            {
                var traceId = Convert.ToHexString(span.TraceId.Span);
                FuzzAssert.True(dispatchedSpans.Add(span.SpanId), $"A span of the trace {traceId} is dispatched twice");
                FuzzAssert.True(decisions.TryGetValue(traceId, out var decision) && decision.IsKept, $"The trace {traceId} is dispatched without being kept");
            }

            return ValueTask.CompletedTask;
        }

        void AssertBuffer()
        {
            var (spanCount, size) = handler.BufferUsage;
            FuzzAssert.True(spanCount >= 0 && spanCount <= tailSampler.MaxBufferedSpans, $"The buffer has {spanCount} spans");
            FuzzAssert.True(size >= 0 && size <= tailSampler.MaxBufferedBytes, $"The buffer has {size} bytes");
            FuzzAssert.Equal(spanCount is 0, size is 0, "The number of spans and their size do not match");
        }

        // A decision that expired can be forgotten at any time: it is only certain when the trace is received again
        void UpdateExpiredDecisions()
        {
            foreach (var decision in decisions.Values)
            {
                decision.CanBeForgotten |= timeProvider.UtcNow - decision.LastSpanReceivedAt >= tailSampler.MaxTraceDuration;
            }
        }

        var traceCount = 1 + FuzzReader.ReadByte(ref data);
        var operation = 0;
        while (!data.IsEmpty)
        {
            operation++;
            requestSpans.Clear();
            var code = FuzzReader.ReadByte(ref data);
            switch (code % 8)
            {
                case 0:
                    // -32768 to 32767 tenths of a second
                    var delta = data.Length >= 2 ? BinaryPrimitives.ReadInt16LittleEndian(data) : 0;
                    data = data[Math.Min(2, data.Length)..];
                    timeProvider.UtcNow += TimeSpan.FromMilliseconds(delta * 100);
                    break;

                case 1:
                    UpdateExpiredDecisions();
                    handler.FlushTimedOutTracesAsync(tailSampler, Dispatch, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                    AssertBuffer();
                    break;

                default:
                    UpdateExpiredDecisions();
                    var scopeSpans = new ScopeSpans();
                    var spanCount = 1 + (code >> 6);
                    var spanCountWithoutTraceId = 0;
                    for (var i = 0; i < spanCount && !data.IsEmpty; i++)
                    {
                        var spanCode = FuzzReader.ReadByte(ref data);
                        var traceId = new byte[16];
                        BinaryPrimitives.WriteInt32LittleEndian(traceId, (spanCode >> 1) % traceCount);
                        var spanId = new byte[8];
                        BinaryPrimitives.WriteInt32LittleEndian(spanId, (operation * 4) + i);
                        var span = new Span
                        {
                            TraceId = spanCode is byte.MaxValue ? ByteString.Empty : ByteString.CopyFrom(traceId),
                            SpanId = ByteString.CopyFrom(spanId),
                            ParentSpanId = (spanCode & 1) is 0 ? ByteString.Empty : ByteString.CopyFrom(spanId),
                            Name = new string('a', spanCode),
                        };
                        scopeSpans.Spans.Add(span);

                        if (span.TraceId.IsEmpty)
                        {
                            spanCountWithoutTraceId++;
                            continue;
                        }

                        var key = Convert.ToHexString(traceId);
                        if (!requestSpans.TryGetValue(key, out var spans))
                        {
                            requestSpans.Add(key, spans = []);
                        }

                        spans.Add(span);
                    }

                    var lateTraces = requestSpans.Where(pair => decisions.TryGetValue(pair.Key, out var decision) && !decision.CanBeForgotten).ToArray();
                    foreach (var (traceId, _) in lateTraces)
                    {
                        decisions[traceId].LastSpanReceivedAt = timeProvider.UtcNow;
                    }

                    var request = new ExportTraceServiceRequest();
                    request.ResourceSpans.Add(new ResourceSpans { ScopeSpans = { scopeSpans } });
                    var partialSuccess = new OpenTelemetryPartialSuccess();
                    handler.HandleAsync(OpenTelemetryHandlerContext.CreateHttp("request", partialSuccess), request, tailSampler, Dispatch, CancellationToken.None).AsTask().GetAwaiter().GetResult();

                    AssertBuffer();
                    FuzzAssert.True(partialSuccess.RejectedCount >= spanCountWithoutTraceId, "The spans without trace id are not reported");
                    foreach (var (traceId, spans) in lateTraces)
                    {
                        FuzzAssert.True(spans.All(span => dispatchedSpans.Contains(span.SpanId) == decisions[traceId].IsKept), $"The late spans of the trace {traceId} do not follow its decision");
                    }

                    // The other spans of the request were dispatched, or dropped by the decision about their trace
                    var missingSpanCount = requestSpans
                        .Where(pair => !decisions.TryGetValue(pair.Key, out var decision) || decision.IsKept)
                        .Sum(pair => pair.Value.Count(span => !dispatchedSpans.Contains(span.SpanId)));
                    FuzzAssert.True(missingSpanCount <= handler.BufferUsage.SpanCount + partialSuccess.RejectedCount - spanCountWithoutTraceId, $"The client is not told that some of its spans were dropped: {missingSpanCount} spans are missing, and {partialSuccess.RejectedCount} are reported");
                    break;
            }

            AssertSpansReceivedDuringTheEvaluation();
        }

        UpdateExpiredDecisions();
        requestSpans.Clear();
        handler.StopAsync(tailSampler, Dispatch, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        AssertSpansReceivedDuringTheEvaluation();
        FuzzAssert.Equal((0, 0L), handler.BufferUsage, "The buffer is not empty after it is stopped");
    }

    private sealed class KnownDecision
    {
        public bool IsKept { get; init; }

        public DateTimeOffset LastSpanReceivedAt { get; set; }

        public bool CanBeForgotten { get; set; }
    }

    /// <summary>
    /// <c>trace id length, spans</c>: each span is a byte that selects its trace, its resource, its scope, their schema URLs,
    /// and whether it starts new messages or uses the ones of the previous span. The last span of each trace is its root, in
    /// the same request. Each trace is dispatched once, and its spans are in the groups found by comparing all of them.
    /// </summary>
    [FuzzTarget("opentelemetry-tail-sampler-grouping")]
    [FuzzSeedSource(nameof(GetTailSamplerGroupingSeeds))]
    internal static void TailSamplerGrouping(ReadOnlySpan<byte> data)
    {
        var traceIdLength = 1 + (FuzzReader.ReadByte(ref data) % 48);
        var request = new ExportTraceServiceRequest();
        var traceIds = new List<string>();
        var spansByTrace = new Dictionary<string, List<(ResourceSpans ResourceSpans, ScopeSpans ScopeSpans, Span Span)>>(StringComparer.Ordinal);
        var index = 0;

        void AddSpan(byte code, bool isRoot)
        {
            // trace: 2 bits, resource: 1 bit, resource schema: 1 bit, scope: 1 bit, scope schema: 1 bit, new messages: 2 bits
            var resourceSpans = request.ResourceSpans.LastOrDefault();
            if (resourceSpans is null || (code & 0x40) is not 0)
            {
                resourceSpans = new ResourceSpans { SchemaUrl = (code & 0x08) is 0 ? "" : "resource-schema" };
                if ((code & 0x04) is not 0)
                {
                    resourceSpans.Resource = new() { Attributes = { new KeyValue { Key = "service.name" } } };
                }

                request.ResourceSpans.Add(resourceSpans);
            }

            var scopeSpans = resourceSpans.ScopeSpans.LastOrDefault();
            if (scopeSpans is null || (code & 0x80) is not 0)
            {
                scopeSpans = new ScopeSpans { SchemaUrl = (code & 0x20) is 0 ? "" : "scope-schema" };
                if ((code & 0x10) is not 0)
                {
                    scopeSpans.Scope = new() { Name = "scope" };
                }

                resourceSpans.ScopeSpans.Add(scopeSpans);
            }

            var traceId = new byte[traceIdLength];
            traceId[^1] = (byte)(code & 0x03);
            var span = new Span
            {
                TraceId = ByteString.CopyFrom(traceId),
                ParentSpanId = isRoot ? ByteString.Empty : ByteString.CopyFrom(1),
                Name = (index++).ToString(CultureInfo.InvariantCulture),
            };
            scopeSpans.Spans.Add(span);

            var key = Convert.ToHexString(traceId);
            if (!spansByTrace.TryGetValue(key, out var spans))
            {
                spans = [];
                spansByTrace.Add(key, spans);
                traceIds.Add(key);
            }

            spans.Add((resourceSpans, scopeSpans, span));
        }

        while (!data.IsEmpty && index < 1000)
        {
            AddSpan(FuzzReader.ReadByte(ref data), isRoot: false);
        }

        foreach (var traceId in traceIds.ToArray())
        {
            AddSpan(Convert.FromHexString(traceId)[^1], isRoot: true);
        }

        var sampled = new List<string>();
        var dispatched = new List<ExportTraceServiceRequest>();
        var handler = new OpenTelemetryTraceTailSamplerHandler(new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)), NullLogger<OpenTelemetryTraceTailSamplerHandler>.Instance);
        var tailSampler = new OpenTelemetryTailSampler
        {
            MaxBufferedSpans = 10_000,
            MaxBufferedSpansPerTrace = 10_000,
            ShouldSample = (context, _) =>
            {
                sampled.Add(context.TraceId);
                return ValueTask.FromResult(true);
            },
        };
        handler.HandleAsync(
            OpenTelemetryHandlerContext.CreateHttp("request", new OpenTelemetryPartialSuccess()),
            request,
            tailSampler,
            (_, dispatchedRequest, _) =>
            {
                dispatched.Add(dispatchedRequest);
                return ValueTask.CompletedTask;
            },
            CancellationToken.None).AsTask().GetAwaiter().GetResult();

        FuzzAssert.True(traceIds.SequenceEqual(sampled, StringComparer.Ordinal), $"The traces differ\nExpected: {string.Join(", ", traceIds)}\nActual: {string.Join(", ", sampled)}");
        FuzzAssert.Equal(traceIds.Count, dispatched.Count, "Some traces are not dispatched");
        for (var i = 0; i < traceIds.Count; i++)
        {
            var expected = GroupSpans(spansByTrace[traceIds[i]]);
            FuzzAssert.True(expected.Equals(dispatched[i]), $"The groups differ\nExpected: {expected}\nActual: {dispatched[i]}");
        }
    }

    private static ExportTraceServiceRequest GroupSpans(List<(ResourceSpans ResourceSpans, ScopeSpans ScopeSpans, Span Span)> spans)
    {
        var result = new ExportTraceServiceRequest();
        foreach (var (sourceResourceSpans, sourceScopeSpans, span) in spans)
        {
            var resource = sourceResourceSpans.Resource ?? new();
            var resourceSpans = result.ResourceSpans.FirstOrDefault(item => item.Resource.Equals(resource) && item.SchemaUrl == sourceResourceSpans.SchemaUrl);
            if (resourceSpans is null)
            {
                resourceSpans = new ResourceSpans { Resource = resource, SchemaUrl = sourceResourceSpans.SchemaUrl };
                result.ResourceSpans.Add(resourceSpans);
            }

            var scope = sourceScopeSpans.Scope ?? new();
            var scopeSpans = resourceSpans.ScopeSpans.FirstOrDefault(item => item.Scope.Equals(scope) && item.SchemaUrl == sourceScopeSpans.SchemaUrl);
            if (scopeSpans is null)
            {
                scopeSpans = new ScopeSpans { Scope = scope, SchemaUrl = sourceScopeSpans.SchemaUrl };
                resourceSpans.ScopeSpans.Add(scopeSpans);
            }

            scopeSpans.Spans.Add(span);
        }

        return result;
    }

    /// <summary>
    /// <c>capacity, maximum length, repeat count, chunk sizes, content</c>: the pooled buffer holds the whole stream, however
    /// the reads split it and whatever the expected length is, or the read fails when the stream is longer than the maximum.
    /// </summary>
    [FuzzTarget("opentelemetry-http-payload")]
    [FuzzSeedSource(nameof(GetHttpPayloadSeeds))]
    internal static void HttpPayload(ReadOnlySpan<byte> data)
    {
        var capacity = FuzzReader.ReadByte(ref data) * 64;
        var maxLength = FuzzReader.ReadByte(ref data) * 256;
        var repeatCount = 1 + FuzzReader.ReadByte(ref data);
        var chunkSizes = new int[4];
        for (var i = 0; i < chunkSizes.Length; i++)
        {
            chunkSizes[i] = 1 + (FuzzReader.ReadByte(ref data) * 64);
        }

        // The content is repeated so that a short input fills several buffers
        var block = data[..Math.Min(data.Length, 1024)];
        var content = new byte[block.Length * repeatCount];
        for (var i = 0; i < repeatCount; i++)
        {
            block.CopyTo(content.AsSpan(i * block.Length));
        }

        using var stream = new ChunkedReadStream(content, chunkSizes);
        try
        {
            using var payload = OpenTelemetryPooledPayload.ReadAsync(stream, capacity, maxLength, CancellationToken.None).GetAwaiter().GetResult();
            FuzzAssert.True(content.Length <= maxLength, "A content longer than the maximum length is accepted");
            FuzzAssert.True(payload.Span.SequenceEqual(content), "The payload is not the content of the stream");
        }
        catch (IOException)
        {
            FuzzAssert.True(content.Length > maxLength, "A content within the maximum length is rejected");
        }
    }

    /// <summary><c>message</c>, as UTF-16 code units: an error is written in both encodings, with the same message.</summary>
    [FuzzTarget("opentelemetry-error-status")]
    [FuzzSeedSource(nameof(GetErrorStatusSeeds))]
    internal static void ErrorStatus(ReadOnlySpan<byte> data)
    {
        var characters = new char[data.Length / 2];
        for (var i = 0; i < characters.Length; i++)
        {
            characters[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]);
        }

        var message = new string(characters);
        var status = OpenTelemetryResponseFactory.CreateErrorStatus(message);
        FuzzAssert.True(status.Message.Length <= 1024 + 3, "The message is not truncated");
        if (message.Length <= 1024 && IsValidUtf16(message))
        {
            FuzzAssert.Equal(message, status.Message, "The message differs");
        }

        var protobuf = new OpenTelemetryProtoResult<Google.Rpc.Status>(status, OpenTelemetryPayloadFormat.Protobuf).GetBody();
        FuzzAssert.Equal(status, Google.Rpc.Status.Parser.ParseFrom(protobuf), "The Protobuf status differs");
        var json = new OpenTelemetryProtoResult<Google.Rpc.Status>(status, OpenTelemetryPayloadFormat.Json).GetBody();
        FuzzAssert.Equal(status, JsonParser.Default.Parse<Google.Rpc.Status>(Encoding.UTF8.GetString(json)), "The JSON status differs");
    }

    private static bool IsValidUtf16(ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(text, out _, out var charsConsumed) is not OperationStatus.Done)
                return false;

            text = text[charsConsumed..];
        }

        return true;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetErrorStatusSeeds()
    {
        yield return ("error-status-empty", []);
        yield return ("error-status-text", Encoding.Unicode.GetBytes("The content encoding 'gzip' is not supported. \"é\" \uD83D\uDE00"));
        yield return ("error-status-unpaired-surrogates", [0x00, 0xDC, 0x41, 0x00, 0x00, 0xD8]);
        yield return ("error-status-long", Encoding.Unicode.GetBytes(new string('a', 1023) + "\uD83D\uDE00"));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJsonSeeds()
    {
        for (var i = 0; i < JsonSeeds.Length; i++)
        {
            yield return ("json-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(JsonSeeds[i]));
        }

        yield return ("json-invalid-utf8-value", Convert.FromHexString("7B2261223A22FF227D"));
        yield return ("json-invalid-utf8-name", Convert.FromHexString("7B22FF223A317D"));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTailSamplerSeeds()
    {
        // duration, decision delay, span limit, buffer limit, buffer limit in bytes, policy, trace count, then operations:
        // spans of traces without their root span, a clock that moves forward past the duration, backward, then forward
        // again, and flushes
        for (byte policy = 0; policy < 3; policy++)
        {
            byte[] operations =
            [
                2, 0x43, 0x05, 0x07, 0x09, 0x02, 0x0B, 0x02, 0x0C,
                0, 0x2C, 0x01, // +30 s
                2, 0x0D, 1,
                0, 0x00, 0xFF, // -25.6 s
                2, 0x05, 0x82, 0x07, 0x09, 0x0B, 1,
                0, 0xE8, 0x03, // +100 s
                2, 0x0F, 1, 2, 0x06,
            ];

            yield return ("tail-sampler-policy-" + policy.ToString(CultureInfo.InvariantCulture), [10, 0, 2, 6, 255, policy, 16, .. operations]);
            yield return ("tail-sampler-delay-policy-" + policy.ToString(CultureInfo.InvariantCulture), [10, 3, 2, 6, 255, policy, 16, .. operations]);
        }

        // The first bytes limit the buffer to 1 span or 65 bytes, then the traces 2 (kept), 0 (refused) and 1 (error) receive
        // their root span, spans after it, and a span without trace id
        byte[] lateSpans = [0xC2, 0x05, 0x04, 0x05, 0x04, 0x42, 0x00, 0x01, 0x02, 0x01, 0x42, 0x02, 0x03, 0x02, 0x03, 0xC2, 0xFF, 0x05, 0x01, 0x03];
        yield return ("tail-sampler-late-spans", [10, 0, 7, 255, 255, 0, 255, .. lateSpans]);
        yield return ("tail-sampler-one-span", [10, 2, 7, 0, 255, 0, 255, .. lateSpans, 0, 0x32, 0x00, 1, .. lateSpans]);
        yield return ("tail-sampler-small-buffer", [10, 2, 7, 255, 1, 0, 255, .. lateSpans, 0, 0x32, 0x00, 1, .. lateSpans]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTailSamplerGroupingSeeds()
    {
        yield return ("grouping-single-group", [15, 0, 0, 0]);
        yield return ("grouping-equal-resources", [15, 0xD4, 0xD4, 0x00, 0xD4]);
        yield return ("grouping-interleaved-resources", [15, 0xC0, 0xC4, 0xC0, 0xC4]);
        yield return ("grouping-schema-urls", [15, 0xC0, 0xC8, 0xE0, 0xE8, 0xC0, 0xA0]);
        yield return ("grouping-interleaved-traces", [15, 0xC0, 0x01, 0x00, 0x81, 0x92, 0x03]);
        yield return ("grouping-long-trace-ids", [40, 0xC0, 0x01, 0x00, 0x81]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHttpPayloadSeeds()
    {
        // capacity, maximum length, repeat count, chunk sizes, content
        yield return ("http-payload-empty", [0, 255, 0, 0, 0, 0, 0]);
        yield return ("http-payload-small", [0, 255, 0, 0, 0, 0, 0, 1, 2, 3]);
        yield return ("http-payload-initial-buffer", [0, 255, 255, 255, 255, 255, 255, .. Enumerable.Range(0, 16).Select(i => (byte)i)]);
        yield return ("http-payload-larger-than-capacity", [100, 255, 255, 10, 200, 0, 50, .. Enumerable.Range(0, 100).Select(i => (byte)i)]);
        yield return ("http-payload-too-long", [0, 20, 255, 10, 200, 0, 50, .. Enumerable.Range(0, 100).Select(i => (byte)i)]);
    }

    private static (T? Value, Exception? Exception) Capture<T>(Func<T> func)
    {
        try
        {
            return (func(), null);
        }
        catch (Exception ex)
        {
            return (default, ex);
        }
    }

    private static void AssertSameOutcome<T>(byte[] data, (T? Value, Exception? Exception) expected, (T? Value, Exception? Exception) actual)
    {
        FuzzAssert.True(expected.Exception?.GetType() == actual.Exception?.GetType(), $"The exceptions differ\nInput: {Convert.ToHexString(data)}\nExpected: {expected.Exception}\nActual: {actual.Exception}");
        FuzzAssert.True(string.Equals(expected.Exception?.Message, actual.Exception?.Message, StringComparison.Ordinal), $"The exception messages differ\nInput: {Convert.ToHexString(data)}\nExpected: {expected.Exception}\nActual: {actual.Exception}");
        if (expected.Exception is null && expected.Value is IMessage)
        {
            FuzzAssert.True(Equals(expected.Value, actual.Value), $"The requests differ\nInput: {Convert.ToHexString(data)}\nExpected: {expected.Value}\nActual: {actual.Value}");
        }
    }

    // The numbers are compared as written: both conversions copy them without parsing them
    private static bool AreEqual(JsonElement expected, JsonElement actual)
    {
        return (expected.ValueKind, actual.ValueKind) switch
        {
            (JsonValueKind.Object, JsonValueKind.Object) => expected.EnumerateObject().Select(property => property.Name).SequenceEqual(actual.EnumerateObject().Select(property => property.Name), StringComparer.Ordinal)
                && expected.EnumerateObject().Zip(actual.EnumerateObject()).All(pair => AreEqual(pair.First.Value, pair.Second.Value)),
            (JsonValueKind.Array, JsonValueKind.Array) => expected.GetArrayLength() == actual.GetArrayLength() && expected.EnumerateArray().Zip(actual.EnumerateArray()).All(pair => AreEqual(pair.First, pair.Second)),
            (JsonValueKind.String, JsonValueKind.String) => string.Equals(expected.GetString(), actual.GetString(), StringComparison.Ordinal),
            (JsonValueKind.Number, JsonValueKind.Number) => string.Equals(expected.GetRawText(), actual.GetRawText(), StringComparison.Ordinal),
            var (expectedKind, actualKind) => expectedKind == actualKind,
        };
    }

    /// <summary>A stream whose reads return at most the sizes of <paramref name="chunkSizes"/>, in turn.</summary>
    private sealed class ChunkedReadStream(byte[] content, int[] chunkSizes) : MemoryStream(content, writable: false)
    {
        private int _readCount;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var chunkSize = chunkSizes[_readCount++ % chunkSizes.Length];
            return base.ReadAsync(buffer[..Math.Min(chunkSize, buffer.Length)], cancellationToken);
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
