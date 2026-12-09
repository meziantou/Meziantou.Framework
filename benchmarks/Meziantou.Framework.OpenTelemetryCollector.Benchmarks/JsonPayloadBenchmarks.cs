#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using System.Text;
using BenchmarkDotNet.Attributes;
using OpenTelemetry.Proto.Collector.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector.Benchmarks;

/// <summary>Parses an OTLP/JSON trace export request of about 150 KB, as an exporter sends it.</summary>
[MemoryDiagnoser]
public class JsonPayloadBenchmarks
{
    private byte[] _payload = [];

    [Params(300)]
    public int SpanCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var json = CreatePayload(SpanCount);
        _payload = json;
        Console.WriteLine($"// Payload: {json.Length} bytes");
    }

    [Benchmark]
    public ExportTraceServiceRequest Parse()
    {
        // The stream wraps the payload without copying it, as the request body buffer does
        using var stream = new MemoryStream(_payload, 0, _payload.Length, writable: false, publiclyVisible: true);
        return OpenTelemetryHttpPayload.Parse(ExportTraceServiceRequest.Parser, OpenTelemetryPayloadFormat.Json, stream);
    }

    private static byte[] CreatePayload(int spanCount)
    {
        var random = new Random(42);
        var sb = new StringBuilder();
        sb.Append("""{"resourceSpans":[{"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"checkout"}},{"key":"service.version","value":{"stringValue":"1.2.3"}},{"key":"host.name","value":{"stringValue":"web-01"}}]},"scopeSpans":[{"scope":{"name":"Microsoft.AspNetCore","version":"10.0.0"},"spans":[""");
        var traceId = RandomHex(random, 16);
        for (var i = 0; i < spanCount; i++)
        {
            if (i % 20 is 0)
            {
                traceId = RandomHex(random, 16);
            }

            if (i > 0)
            {
                sb.Append(',');
            }

            var start = 1_700_000_000_000_000_000L + (i * 1_000_000L);
            sb.Append(CultureInfo.InvariantCulture, $$$"""{"traceId":"{{{traceId}}}","spanId":"{{{RandomHex(random, 8)}}}","parentSpanId":"{{{(i % 20 is 0 ? "" : RandomHex(random, 8))}}}","name":"GET /api/products/{id}","kind":2,"startTimeUnixNano":"{{{start}}}","endTimeUnixNano":"{{{start + 12_345_678}}}","attributes":[{"key":"http.request.method","value":{"stringValue":"GET"}},{"key":"url.path","value":{"stringValue":"/api/products/{{{i}}}"}},{"key":"http.response.status_code","value":{"intValue":"200"}},{"key":"server.address","value":{"stringValue":"shop.example.com"}}],"status":{"code":1}}""");
        }

        sb.Append("]}]}]}");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static string RandomHex(Random random, int byteCount)
    {
        var bytes = new byte[byteCount];
        random.NextBytes(bytes);
        return Convert.ToHexStringLower(bytes);
    }
}
