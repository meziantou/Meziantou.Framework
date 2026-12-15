using BenchmarkDotNet.Attributes;
using Google.Protobuf;
using Microsoft.AspNetCore.Http;
using OpenTelemetry.Proto.Collector.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector.Benchmarks;

/// <summary>Reads and parses the body of an OTLP/HTTP Protobuf trace export request, with spans of about 220 bytes.</summary>
[MemoryDiagnoser]
public class HttpPayloadReadBenchmarks
{
    private byte[] _payload = [];
    private long? _contentLength;

    [Params(300, 3000)]
    public int SpanCount { get; set; }

    [Params(ContentLengthKind.Known, ContentLengthKind.Unknown, ContentLengthKind.Compressed)]
    public ContentLengthKind ContentLength { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _payload = TraceRequestFactory.Create(SpanCount, spansPerTrace: 20).ToByteArray();
        _contentLength = ContentLength switch
        {
            ContentLengthKind.Known => _payload.Length,
            // The middleware gives the decompressed body, and the length of the compressed one. Only the length matters here.
            ContentLengthKind.Compressed => _payload.Length / 8,
            _ => null,
        };
        Console.WriteLine($"// Payload: {_payload.Length} bytes");
    }

    /// <summary>The way the body was read before the pooled buffer.</summary>
    [Benchmark(Baseline = true)]
    public async Task<ExportTraceServiceRequest> MemoryStream()
    {
        var request = CreateRequest();
        using var payload = new MemoryStream(request.ContentLength is > 0 and <= 1024 * 1024 ? (int)request.ContentLength.GetValueOrDefault() : 0);
        await request.Body.CopyToAsync(payload);
        return OpenTelemetryHttpPayload.Parse(ExportTraceServiceRequest.Parser, OpenTelemetryPayloadFormat.Protobuf, payload);
    }

    [Benchmark]
    public async Task<ExportTraceServiceRequest> PooledBuffer()
    {
        using var payload = await OpenTelemetryHttpPayload.ReadPayloadAsync(CreateRequest(), CancellationToken.None);
        return OpenTelemetryHttpPayload.Parse(ExportTraceServiceRequest.Parser, OpenTelemetryPayloadFormat.Protobuf, payload.Span);
    }

    private HttpRequest CreateRequest()
    {
        var request = new DefaultHttpContext().Request;
        request.ContentLength = _contentLength;
        request.Body = new ChunkedReadStream(_payload);
        return request;
    }

    public enum ContentLengthKind
    {
        Known,
        Unknown,
        Compressed,
    }
}
