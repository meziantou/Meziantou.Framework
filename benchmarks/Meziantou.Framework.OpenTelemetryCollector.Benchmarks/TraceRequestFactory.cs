#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Resource.V1;
using OpenTelemetry.Proto.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector.Benchmarks;

internal static class TraceRequestFactory
{
    /// <summary>Creates a request with one resource (10 attributes) and one scope. The first span of each trace is its root.</summary>
    public static ExportTraceServiceRequest Create(int spanCount, int spansPerTrace)
    {
        var random = new Random(42);
        var resource = new Resource();
        for (var i = 0; i < 10; i++)
        {
            resource.Attributes.Add(CreateAttribute($"service.attribute.{i}", $"value of the attribute {i}"));
        }

        var scopeSpans = new ScopeSpans { Scope = new InstrumentationScope { Name = "Microsoft.AspNetCore", Version = "10.0.0" } };
        var traceId = ByteString.Empty;
        var rootSpanId = ByteString.Empty;
        for (var i = 0; i < spanCount; i++)
        {
            var isRoot = i % spansPerTrace is 0;
            var spanId = CreateId(random, 8);
            if (isRoot)
            {
                traceId = CreateId(random, 16);
                rootSpanId = spanId;
            }

            scopeSpans.Spans.Add(CreateSpan(i, traceId, spanId, isRoot ? ByteString.Empty : rootSpanId));
        }

        return new ExportTraceServiceRequest { ResourceSpans = { new ResourceSpans { Resource = resource, ScopeSpans = { scopeSpans } } } };
    }

    /// <summary>Gives a new id to each trace of a request. Without it, the sampler applies the decision it remembers instead of evaluating the traces.</summary>
    /// <param name="request">The request to update.</param>
    /// <param name="spansPerTrace">The number of consecutive spans that belong to the same trace.</param>
    /// <param name="traceIndex">The index of the last trace that was created.</param>
    public static void SetNewTraceIds(ExportTraceServiceRequest request, int spansPerTrace, ref long traceIndex)
    {
        Span<byte> bytes = stackalloc byte[16];
        bytes.Clear();
        var traceId = ByteString.Empty;
        var spans = request.ResourceSpans[0].ScopeSpans[0].Spans;
        for (var i = 0; i < spans.Count; i++)
        {
            if (i % spansPerTrace is 0)
            {
                BitConverter.TryWriteBytes(bytes, ++traceIndex);
                traceId = ByteString.CopyFrom(bytes);
            }

            spans[i].TraceId = traceId;
        }
    }

    private static Span CreateSpan(int index, ByteString traceId, ByteString spanId, ByteString parentSpanId)
    {
        var span = new Span
        {
            TraceId = traceId,
            SpanId = spanId,
            ParentSpanId = parentSpanId,
            Name = "GET /api/products/{id}",
        };

        // The messages of the library only declare some fields of the spans. The exporters send the others too, and the
        // parser keeps them as unknown fields.
        using var stream = new MemoryStream();
        using (var output = new CodedOutputStream(stream, leaveOpen: true))
        {
            span.WriteTo(output);

            var start = 1_700_000_000_000_000_000UL + ((ulong)index * 1_000_000UL);
            output.WriteTag(6, WireFormat.WireType.Varint); // kind
            output.WriteEnum(2);
            output.WriteTag(7, WireFormat.WireType.Fixed64); // start_time_unix_nano
            output.WriteFixed64(start);
            output.WriteTag(8, WireFormat.WireType.Fixed64); // end_time_unix_nano
            output.WriteFixed64(start + 12_345_678);
            foreach (var attribute in (KeyValue[])[
                CreateAttribute("http.request.method", "GET"),
                CreateAttribute("url.path", $"/api/products/{index}"),
                CreateAttribute("http.response.status_code", "200"),
                CreateAttribute("server.address", "shop.example.com")])
            {
                output.WriteTag(9, WireFormat.WireType.LengthDelimited); // attributes
                output.WriteMessage(attribute);
            }
        }

        return Span.Parser.ParseFrom(stream.ToArray());
    }

    private static KeyValue CreateAttribute(string key, string value) => new() { Key = key, Value = new AnyValue { StringValue = value } };

    private static ByteString CreateId(Random random, int length)
    {
        var bytes = new byte[length];
        random.NextBytes(bytes);
        return ByteString.CopyFrom(bytes);
    }
}
