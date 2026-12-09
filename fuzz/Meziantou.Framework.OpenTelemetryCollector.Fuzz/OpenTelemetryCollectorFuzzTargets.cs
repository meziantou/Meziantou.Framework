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
using OpenTelemetry.Proto.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector.Fuzz;

/// <summary>
/// The conversion of the identifiers of an OTLP/JSON payload in one pass gives the result, or the exception, of the
/// conversion through a <see cref="System.Text.Json.Nodes.JsonNode"/>. The tail sampler gives the same results when it
/// skips the search for expired traces using its lower bounds as when it searches on every call.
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
        "\"name\"", "\"kind\"", "\"attributes\"", "\"key\"", "\"value\"", "\"stringValue\"", "\"intValue\"", "\"body\"", "\"exemplars\"", "\"dataPoints\"", "\"gauge\"",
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

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("opentelemetry-json-normalization", JsonNormalization) { Seeds = GetJsonSeeds, Dictionary = JsonTokens },
        new("opentelemetry-tail-sampler", TailSampler) { Seeds = GetTailSamplerSeeds },
    ];

    /// <summary>
    /// <c>payload</c>, as received (not necessarily UTF-8): both conversions throw the same exception, or give the same
    /// JSON values, which the Protobuf JSON parser reads into the same requests.
    /// </summary>
    private static void JsonNormalization(ReadOnlySpan<byte> data)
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
    /// <c>duration, span limit, buffer limit, overflow policy, trace count, operations</c>: each operation moves the clock
    /// (forward or backward), flushes the expired traces, or exports spans. Both handlers sample, dispatch and reject the
    /// same spans.
    /// </summary>
    private static void TailSampler(ReadOnlySpan<byte> data)
    {
        var expected = RunTailSampler(data, disableExpirationLowerBounds: true);
        var actual = RunTailSampler(data, disableExpirationLowerBounds: false);
        FuzzAssert.Equal(expected.Count, actual.Count, "The handlers do not log the same number of events");
        for (var i = 0; i < expected.Count; i++)
        {
            FuzzAssert.True(string.Equals(expected[i], actual[i], StringComparison.Ordinal), $"Event {i} differs\nExpected: {expected[i]}\nActual: {actual[i]}");
        }
    }

    private static List<string> RunTailSampler(ReadOnlySpan<byte> data, bool disableExpirationLowerBounds)
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var handler = new OpenTelemetryTraceTailSamplerHandler(timeProvider, NullLogger<OpenTelemetryTraceTailSamplerHandler>.Instance)
        {
            DisableExpirationLowerBounds = disableExpirationLowerBounds,
        };

        var log = new List<string>();
        var tailSampler = new OpenTelemetryTailSampler
        {
            MaxTraceDuration = TimeSpan.FromSeconds(1 + (FuzzInput.ReadByte(ref data) % 60)),
            MaxBufferedSpansPerTrace = 1 + (FuzzInput.ReadByte(ref data) % 8),
            MaxBufferedSpans = 1 + FuzzInput.ReadByte(ref data),
            OverflowPolicy = (OpenTelemetryTailBufferOverflowPolicy)(FuzzInput.ReadByte(ref data) % 3),
            ShouldSample = (context, _) =>
            {
                log.Add($"sample {context.TraceId} {context.HandlerContext.Method} timedOut={context.TimedOut} spans={context.Spans.Count} root={context.IsRootSpanObserved} first={context.FirstSpanReceivedAt:O} at={context.EvaluationTime:O}");
                // The trace ids differ in their first byte: its low nibble keeps 15 traces out of 16
                return ValueTask.FromResult(context.TraceId[1] is not '0');
            },
        };

        ValueTask Dispatch(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken)
        {
            log.Add($"dispatch {context.Method} {Convert.ToHexString(request.ToByteArray())}");
            return ValueTask.CompletedTask;
        }

        var traceCount = 1 + FuzzInput.ReadByte(ref data);
        var operation = 0;
        while (!data.IsEmpty)
        {
            operation++;
            var code = FuzzInput.ReadByte(ref data);
            switch (code % 8)
            {
                case 0:
                    // -32768 to 32767 tenths of a second
                    var delta = data.Length >= 2 ? BinaryPrimitives.ReadInt16LittleEndian(data) : 0;
                    data = data[Math.Min(2, data.Length)..];
                    timeProvider.UtcNow += TimeSpan.FromMilliseconds(delta * 100);
                    break;

                case 1:
                    handler.FlushTimedOutTracesAsync(tailSampler, Dispatch, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                    log.Add($"flush {operation} at {timeProvider.UtcNow:O}");
                    break;

                default:
                    var scopeSpans = new ScopeSpans();
                    var spanCount = 1 + (code >> 6);
                    for (var i = 0; i < spanCount && !data.IsEmpty; i++)
                    {
                        var spanCode = FuzzInput.ReadByte(ref data);
                        var traceId = new byte[16];
                        BinaryPrimitives.WriteInt32LittleEndian(traceId, (spanCode >> 1) % traceCount);
                        var spanId = new byte[8];
                        BinaryPrimitives.WriteInt32LittleEndian(spanId, operation * 4 + i);
                        scopeSpans.Spans.Add(new Span
                        {
                            TraceId = ByteString.CopyFrom(traceId),
                            SpanId = ByteString.CopyFrom(spanId),
                            ParentSpanId = (spanCode & 1) is 0 ? ByteString.Empty : ByteString.CopyFrom(spanId),
                            Name = "span",
                        });
                    }

                    var request = new ExportTraceServiceRequest();
                    request.ResourceSpans.Add(new ResourceSpans { ScopeSpans = { scopeSpans } });
                    var partialSuccess = new OpenTelemetryPartialSuccess();
                    var context = OpenTelemetryHandlerContext.CreateHttp("request-" + operation.ToString(CultureInfo.InvariantCulture), partialSuccess);
                    handler.HandleAsync(context, request, tailSampler, Dispatch, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                    log.Add($"request {operation} at {timeProvider.UtcNow:O} rejected={partialSuccess.RejectedCount} {partialSuccess.ErrorMessage}");
                    break;
            }
        }

        return log;
    }

    private static IEnumerable<FuzzSeed> GetJsonSeeds()
    {
        for (var i = 0; i < JsonSeeds.Length; i++)
        {
            yield return new FuzzSeed("json-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(JsonSeeds[i]));
        }

        yield return new FuzzSeed("json-invalid-utf8-value", Convert.FromHexString("7B2261223A22FF227D"));
        yield return new FuzzSeed("json-invalid-utf8-name", Convert.FromHexString("7B22FF223A317D"));
    }

    private static IEnumerable<FuzzSeed> GetTailSamplerSeeds()
    {
        // duration, span limit, buffer limit, policy, trace count, then operations: spans of traces without their root
        // span, a clock that moves forward past the duration, backward, then forward again, and flushes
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

            yield return new FuzzSeed("tail-sampler-policy-" + policy.ToString(CultureInfo.InvariantCulture), (byte[])[10, 2, 6, policy, 16, .. operations]);
        }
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

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
