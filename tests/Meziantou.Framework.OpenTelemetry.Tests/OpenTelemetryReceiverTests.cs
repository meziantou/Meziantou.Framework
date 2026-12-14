using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Net.Client;
using Meziantou.Framework.OpenTelemetryCollector.InMemory;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Logs.V1;
using OpenTelemetry.Proto.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector.Tests;

public sealed class OpenTelemetryReceiverTests
{
    [Fact]
    public async Task ReadmeExample_RequestDecompression()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddInMemoryOpenTelemetryReceiver();

        #region OpenTelemetryCollector_RequestDecompression
        builder.Services.AddRequestDecompression();

        var app = builder.Build();
        app.UseRequestDecompression();
        app.MapOpenTelemetryReceiverEndpoints();
        #endregion

        await using (app)
        {
            await app.StartAsync(XunitCancellationToken);
            using var httpClient = app.GetTestClient();

            var payload = new ExportLogsServiceRequest();
            payload.ResourceLogs.Add(new global::OpenTelemetry.Proto.Logs.V1.ResourceLogs());
            using var buffer = new MemoryStream();
            await using (var gzipStream = new GZipStream(buffer, CompressionMode.Compress, leaveOpen: true))
            {
                await gzipStream.WriteAsync(payload.ToByteArray(), XunitCancellationToken);
            }

            using var content = new ByteArrayContent(buffer.ToArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            content.Headers.ContentEncoding.Add("gzip");
            using var response = await httpClient.PostAsync("/v1/logs", content, XunitCancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Single(app.Services.GetRequiredService<InMemoryOpenTelemetryHandler>().Logs);
        }
    }

    [Fact]
    public async Task ReadmeExample_RequestSampling()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        #region OpenTelemetryCollector_RegisterSampler
        builder.Services.AddOpenTelemetryReceiver<MyReceiver>(options =>
        {
            options.Samplers.Add(new KeepOnlyNonEmptyRequestsSampler());
        });
        #endregion

        await using var app = builder.Build();
        app.MapOpenTelemetryReceiverEndpoints();
        await app.StartAsync(XunitCancellationToken);
        using var httpClient = app.GetTestClient();

        using var emptyResponse = await PostAsync(httpClient, "/v1/logs", new ExportLogsServiceRequest());
        Assert.Equal(HttpStatusCode.OK, emptyResponse.StatusCode);
        Assert.Equal(0, app.Services.GetRequiredService<MyReceiver>().ReceivedLogsCount);

        await SendLogsAsync(httpClient, "not empty");
        Assert.Equal(1, app.Services.GetRequiredService<MyReceiver>().ReceivedLogsCount);
    }

    [Fact]
    public async Task ReadmeExample_TailSampling()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        #region OpenTelemetryCollector_TailSampling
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
        #endregion

        await using var app = builder.Build();
        app.MapOpenTelemetryReceiverEndpoints();
        await app.StartAsync(XunitCancellationToken);
        using var httpClient = app.GetTestClient();

        await SendLogsAsync(httpClient, "logs are not tail sampled");
        Assert.Equal(1, app.Services.GetRequiredService<MyReceiver>().ReceivedLogsCount);
    }

    [Fact]
    public async Task ReadmeExample_PartialSuccess()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddOpenTelemetryReceiver<DropOversizedLogsHandler>();

        await using var app = builder.Build();
        app.MapOpenTelemetryReceiverEndpoints();
        await app.StartAsync(XunitCancellationToken);
        using var httpClient = app.GetTestClient();

        var scopeLogs = new global::OpenTelemetry.Proto.Logs.V1.ScopeLogs();
        for (var i = 0; i < 102; i++)
        {
            scopeLogs.LogRecords.Add(new global::OpenTelemetry.Proto.Logs.V1.LogRecord());
        }

        var payload = new ExportLogsServiceRequest();
        payload.ResourceLogs.Add(new global::OpenTelemetry.Proto.Logs.V1.ResourceLogs { ScopeLogs = { scopeLogs } });
        using var response = await PostAsync(httpClient, "/v1/logs", payload);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var parsed = ExportLogsServiceResponse.Parser.ParseFrom(await response.Content.ReadAsByteArrayAsync(XunitCancellationToken));
        Assert.Equal(2, parsed.PartialSuccess.RejectedLogRecords);
        Assert.Equal("The storage quota is exceeded", parsed.PartialSuccess.ErrorMessage);
    }

    [Fact]
    public void ReadmeExample_InMemoryRetention()
    {
        var builder = WebApplication.CreateBuilder();

        #region OpenTelemetryCollectorInMemory_Retention
        builder.Services.AddInMemoryOpenTelemetryReceiver(new InMemoryOpenTelemetryHandlerOptions
        {
            MaximumLogCount = 1000,
            MaximumTraceCount = 1000,
            MaximumMetricCount = 1000,
        });
        #endregion

        using var serviceProvider = builder.Services.BuildServiceProvider();
        Assert.NotNull(serviceProvider.GetRequiredService<InMemoryOpenTelemetryHandler>());
    }

    [Fact]
    public async Task Http_LogsEndpoint_StoresTypedRequest()
    {
        await using var app = await TestApplication.CreateAsync();

        var payload = new ExportLogsServiceRequest();
        payload.ResourceLogs.Add(new global::OpenTelemetry.Proto.Logs.V1.ResourceLogs());

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/logs");
        using var content = new ByteArrayContent(payload.ToByteArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        request.Content = content;

        using var response = await app.HttpClient.SendAsync(request, XunitCancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var item = Assert.IsType<OpenTelemetryLogsItem>(Assert.Single(app.Receiver.Logs));
        Assert.Equal(OpenTelemetryItemType.Logs, item.ItemType);
        _ = Assert.Single(item.Request.ResourceLogs);
        Assert.Equal("POST /v1/logs", item.Method);
        Assert.NotSame(payload, item.Request);
    }

    [Fact]
    public async Task Http_UnsupportedContentType_Returns415()
    {
        await using var app = await TestApplication.CreateAsync();

        using var content = new StringContent("hello");
        content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using var response = await app.HttpClient.PostAsync("/v1/logs", content, XunitCancellationToken);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Empty(app.Receiver.Logs);
    }

    [Fact]
    public async Task Http_InvalidPayload_Returns400()
    {
        await using var app = await TestApplication.CreateAsync();

        using var content = new ByteArrayContent([0x00, 0xFF, 0xA5]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");

        using var response = await app.HttpClient.PostAsync("/v1/traces", content, XunitCancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(app.Receiver.Traces);
    }

    [Fact]
    public async Task Grpc_LogsEndpoint_StoresTypedRequest()
    {
        await using var app = await TestApplication.CreateAsync();

        var payload = new ExportLogsServiceRequest();
        payload.ResourceLogs.Add(new global::OpenTelemetry.Proto.Logs.V1.ResourceLogs());

        var client = new LogsService.LogsServiceClient(app.GrpcChannel);
        _ = await client.ExportAsync(payload, cancellationToken: XunitCancellationToken).ResponseAsync;

        var item = Assert.IsType<OpenTelemetryLogsItem>(Assert.Single(app.Receiver.Logs));
        Assert.Equal(OpenTelemetryItemType.Logs, item.ItemType);
        _ = Assert.Single(item.Request.ResourceLogs);
        Assert.Equal("/opentelemetry.proto.collector.logs.v1.LogsService/Export", item.Method);
    }

    [Fact]
    public async Task MultipleReceivers_CanBeConfigured()
    {
        var secondReceiver = new TestReceiver();
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.AddOpenTelemetryReceiver(_ => secondReceiver));

        await SendLogsAsync(app.HttpClient, "from-http");

        _ = Assert.Single(app.Receiver.Logs);
        Assert.Equal(1, secondReceiver.ReceivedLogsCount);
    }

    [Fact]
    public async Task Http_LogsFilter_DropsPayload()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(static options =>
        {
            options.Samplers.Add(new DenyLogsSampler());
        }));

        await SendLogsAsync(app.HttpClient, "ignored");

        Assert.Empty(app.Receiver.Logs);
    }

    [Fact]
    public async Task Grpc_TracesFilter_DropsPayload()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(static options =>
        {
            options.Samplers.Add(new DenyTracesSampler());
        }));

        var payload = CreateTraceRequest("00000000000000000000000000000011", ("0000000000000011", null, "root"));
        var client = new TraceService.TraceServiceClient(app.GrpcChannel);
        _ = await client.ExportAsync(payload, cancellationToken: XunitCancellationToken).ResponseAsync;

        Assert.Empty(app.Receiver.Traces);
    }

    [Fact]
    public async Task Grpc_TraceEndpoint_StoresTypedRequest()
    {
        await using var app = await TestApplication.CreateAsync();

        var payload = new ExportTraceServiceRequest();
        payload.ResourceSpans.Add(new global::OpenTelemetry.Proto.Trace.V1.ResourceSpans());

        var client = new TraceService.TraceServiceClient(app.GrpcChannel);
        _ = await client.ExportAsync(payload, cancellationToken: XunitCancellationToken).ResponseAsync;

        var item = Assert.IsType<OpenTelemetryTracesItem>(Assert.Single(app.Receiver.Traces));
        Assert.Equal(OpenTelemetryItemType.Traces, item.ItemType);
        _ = Assert.Single(item.Request.ResourceSpans);
    }

    [Fact]
    public async Task Grpc_MetricsEndpoint_StoresTypedRequest()
    {
        await using var app = await TestApplication.CreateAsync();

        var payload = new ExportMetricsServiceRequest();
        payload.ResourceMetrics.Add(new global::OpenTelemetry.Proto.Metrics.V1.ResourceMetrics());

        var client = new MetricsService.MetricsServiceClient(app.GrpcChannel);
        _ = await client.ExportAsync(payload, cancellationToken: XunitCancellationToken).ResponseAsync;

        var item = Assert.IsType<OpenTelemetryMetricsItem>(Assert.Single(app.Receiver.Metrics));
        Assert.Equal(OpenTelemetryItemType.Metrics, item.ItemType);
        _ = Assert.Single(item.Request.ResourceMetrics);
    }

    [Fact]
    public async Task Http_TailFilter_RootArrivesLast()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(static options =>
        {
            options.Samplers.Add(new OpenTelemetryTailSampler
            {
                ShouldSample = static (context, _) => ValueTask.FromResult(context.RootSpan?.Name == "root-keep"),
            });
        }));

        await SendTracesAsync(app.HttpClient, CreateTraceRequest("00000000000000000000000000000021", ("0000000000000022", "0000000000000021", "child")));
        Assert.Empty(app.Receiver.Traces);

        await SendTracesAsync(app.HttpClient, CreateTraceRequest("00000000000000000000000000000021", ("0000000000000021", null, "root-keep")));

        var spans = GetTraceSpans(app.Receiver);
        Assert.HasCount(2, spans);
        Assert.Contains(spans, span => span.Name == "root-keep");
        Assert.Contains(spans, span => span.Name == "child");
    }

    [Fact]
    public async Task Grpc_TailFilter_RootArrivesLast()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(static options =>
        {
            options.Samplers.Add(new OpenTelemetryTailSampler
            {
                ShouldSample = static (context, _) => ValueTask.FromResult(context.RootSpan?.Name == "root-keep"),
            });
        }));

        var client = new TraceService.TraceServiceClient(app.GrpcChannel);
        _ = await client.ExportAsync(CreateTraceRequest("00000000000000000000000000000031", ("0000000000000032", "0000000000000031", "child")), cancellationToken: XunitCancellationToken).ResponseAsync;
        Assert.Empty(app.Receiver.Traces);

        _ = await client.ExportAsync(CreateTraceRequest("00000000000000000000000000000031", ("0000000000000031", null, "root-keep")), cancellationToken: XunitCancellationToken).ResponseAsync;

        var spans = GetTraceSpans(app.Receiver);
        Assert.HasCount(2, spans);
        Assert.Contains(spans, span => span.Name == "root-keep");
        Assert.Contains(spans, span => span.Name == "child");
    }

    [Fact]
    public async Task Http_TailFilter_TimeoutCompletesTrace()
    {
        var timeProvider = new FakeTimeProvider();
        await using var app = await TestApplication.CreateAsync(configureServices: services =>
        {
            services.AddSingleton<TimeProvider>(timeProvider);
            services.Configure<OpenTelemetryReceiverOptions>(static options => options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxTraceDuration = TimeSpan.FromMinutes(1),
                SweepInterval = TimeSpan.FromHours(1),
                ShouldSample = static (context, _) => ValueTask.FromResult(context.TimedOut),
            }));
        });

        await SendTracesAsync(app.HttpClient, CreateTraceRequest("00000000000000000000000000000041", ("0000000000000042", "0000000000000041", "child-timeout")));
        timeProvider.Advance(TimeSpan.FromMinutes(2));
        await SendTracesAsync(app.HttpClient, CreateTraceRequest("00000000000000000000000000000042", ("0000000000000043", null, "other-root")));

        var spans = GetTraceSpans(app.Receiver);
        var timedOutSpans = spans.Where(span => Convert.ToHexString(span.TraceId.ToByteArray()) == "00000000000000000000000000000041").ToList();
        Assert.Single(timedOutSpans);
        Assert.Equal("child-timeout", timedOutSpans[0].Name);
    }

    [Fact]
    public async Task Http_TailFilter_DropWholeTrace_WhenPerTraceLimitIsExceeded()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(static options =>
        {
            options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxBufferedSpansPerTrace = 2,
                MaxBufferedSpans = 10,
                OverflowPolicy = OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace,
                ShouldSample = static (_, _) => ValueTask.FromResult(true),
            });
        }));

        await SendTracesAsync(app.HttpClient, CreateTraceRequest(
            "00000000000000000000000000000051",
            ("0000000000000051", null, "root"),
            ("0000000000000052", "0000000000000051", "child-1"),
            ("0000000000000053", "0000000000000051", "child-2")));

        Assert.Empty(app.Receiver.Traces);
    }

    [Fact]
    public async Task Http_TailFilter_DropNewestSpans_WhenPerTraceLimitIsExceeded()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(static options =>
        {
            options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxBufferedSpansPerTrace = 2,
                MaxBufferedSpans = 10,
                OverflowPolicy = OpenTelemetryTailBufferOverflowPolicy.DropNewestSpans,
                ShouldSample = static (_, _) => ValueTask.FromResult(true),
            });
        }));

        await SendTracesAsync(app.HttpClient, CreateTraceRequest(
            "00000000000000000000000000000061",
            ("0000000000000061", null, "root"),
            ("0000000000000062", "0000000000000061", "child-1"),
            ("0000000000000063", "0000000000000061", "child-2")));

        var spans = GetTraceSpans(app.Receiver);
        Assert.HasCount(2, spans);
        Assert.Contains(spans, span => span.Name == "root");
        Assert.Contains(spans, span => span.Name == "child-1");
        Assert.DoesNotContain(spans, span => span.Name == "child-2");
    }

    [Fact]
    public async Task Http_TailFilter_DropOldestSpans_WhenPerTraceLimitIsExceeded()
    {
        var timeProvider = new FakeTimeProvider();
        await using var app = await TestApplication.CreateAsync(configureServices: services =>
        {
            services.AddSingleton<TimeProvider>(timeProvider);
            services.Configure<OpenTelemetryReceiverOptions>(static options => options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxTraceDuration = TimeSpan.FromMinutes(1),
                SweepInterval = TimeSpan.FromHours(1),
                MaxBufferedSpansPerTrace = 2,
                MaxBufferedSpans = 10,
                OverflowPolicy = OpenTelemetryTailBufferOverflowPolicy.DropOldestSpans,
                ShouldSample = static (context, _) => ValueTask.FromResult(context.TimedOut),
            }));
        });

        await SendTracesAsync(app.HttpClient, CreateTraceRequest(
            "00000000000000000000000000000071",
            ("0000000000000071", null, "root"),
            ("0000000000000072", "0000000000000071", "child-1"),
            ("0000000000000073", "0000000000000071", "child-2")));

        timeProvider.Advance(TimeSpan.FromMinutes(2));
        await SendTracesAsync(app.HttpClient, CreateTraceRequest("00000000000000000000000000000072", ("0000000000000074", null, "other-root")));

        var spans = GetTraceSpans(app.Receiver);
        var names = spans.Select(span => span.Name).ToList();
        Assert.HasCount(2, names);
        Assert.DoesNotContain("root", names);
        Assert.Contains("child-1", names);
        Assert.Contains("child-2", names);
    }

    [Fact]
    public async Task InMemoryReceiver_UsesConfiguredRetentionStrategy()
    {
        await using var app = await TestApplication.CreateAsync(new InMemoryOpenTelemetryHandlerOptions
        {
            MaximumLogCount = 2,
        });

        await SendLogsAsync(app.HttpClient, "first");
        await SendLogsAsync(app.HttpClient, "second");
        await SendLogsAsync(app.HttpClient, "third");

        var items = app.Receiver.Logs.ToList();
        Assert.HasCount(2, items);

        var first = Assert.IsType<OpenTelemetryLogsItem>(items[0]);
        var second = Assert.IsType<OpenTelemetryLogsItem>(items[1]);
        Assert.Equal("second", first.Request.ResourceLogs[0].ScopeLogs[0].LogRecords[0].Body.StringValue);
        Assert.Equal("third", second.Request.ResourceLogs[0].ScopeLogs[0].LogRecords[0].Body.StringValue);
    }

    [Fact]
    public async Task InMemoryReceiver_DefaultRetentionIsNoop()
    {
        await using var app = await TestApplication.CreateAsync();

        await SendLogsAsync(app.HttpClient, "first");
        await SendLogsAsync(app.HttpClient, "second");
        await SendLogsAsync(app.HttpClient, "third");

        Assert.HasCount(3, app.Receiver.Logs);
    }

    [Fact]
    public async Task Http_Response_IsProtobufEncoded()
    {
        await using var app = await TestApplication.CreateAsync();

        using var response = await PostAsync(app.HttpClient, "/v1/logs", new ExportLogsServiceRequest());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/x-protobuf", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsByteArrayAsync(XunitCancellationToken);
        var parsed = ExportLogsServiceResponse.Parser.ParseFrom(body);
        Assert.Null(parsed.PartialSuccess);
    }

    [Fact]
    public async Task AddOpenTelemetryReceiver_RegistersTheReceiverInDependencyInjection()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddOpenTelemetryReceiver<TestReceiver>();

        await using var app = builder.Build();
        app.MapOpenTelemetryReceiverEndpoints();
        await app.StartAsync(XunitCancellationToken);

        using var httpClient = app.GetTestClient();
        await SendLogsAsync(httpClient, "from-http");

        Assert.Equal(1, app.Services.GetRequiredService<TestReceiver>().ReceivedLogsCount);
    }

    [Fact]
    public async Task Http_JsonPayload_IsSupported()
    {
        await using var app = await TestApplication.CreateAsync();

        const string Payload = """{"resourceLogs":[{"scopeLogs":[{"logRecords":[{"body":{"stringValue":"from-json"}}]}]}]}""";
        using var response = await PostJsonAsync(app.HttpClient, "/v1/logs", Payload);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var item = Assert.IsType<OpenTelemetryLogsItem>(Assert.Single(app.Receiver.Logs));
        Assert.Equal("from-json", item.Request.ResourceLogs[0].ScopeLogs[0].LogRecords[0].Body.StringValue);
    }

    [Fact]
    public async Task Http_JsonPayload_DecodesHexEncodedIdentifiers()
    {
        await using var app = await TestApplication.CreateAsync();

        // OTLP/JSON hex-encodes trace and span ids instead of using the base64 encoding of the Protobuf JSON mapping.
        const string Payload = """
            {"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":"000102030405060708090a0b0c0d0e0f","spanId":"1011121314151617","parentSpanId":"18191a1b1c1d1e1f","name":"json-span"}]}]}]}
            """;
        using var response = await PostJsonAsync(app.HttpClient, "/v1/traces", Payload);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var span = Assert.Single(GetTraceSpans(app.Receiver));
        Assert.Equal("json-span", span.Name);
        Assert.Equal("000102030405060708090A0B0C0D0E0F", Convert.ToHexString(span.TraceId.ToByteArray()));
        Assert.Equal("1011121314151617", Convert.ToHexString(span.SpanId.ToByteArray()));
        Assert.Equal("18191A1B1C1D1E1F", Convert.ToHexString(span.ParentSpanId.ToByteArray()));
    }

    [Fact]
    public async Task Http_CompressedPayload_IsSupportedThroughTheRequestDecompressionMiddleware()
    {
        await using var app = await TestApplication.CreateAsync(
            configureServices: static services => services.AddRequestDecompression(),
            configureApp: static app => app.UseRequestDecompression());

        var payload = new ExportLogsServiceRequest();
        payload.ResourceLogs.Add(new global::OpenTelemetry.Proto.Logs.V1.ResourceLogs());

        using var buffer = new MemoryStream();
        await using (var gzipStream = new GZipStream(buffer, CompressionMode.Compress, leaveOpen: true))
        {
            await gzipStream.WriteAsync(payload.ToByteArray(), XunitCancellationToken);
        }

        using var content = new ByteArrayContent(buffer.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        content.Headers.ContentEncoding.Add("gzip");

        using var response = await app.HttpClient.PostAsync("/v1/logs", content, XunitCancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var item = Assert.IsType<OpenTelemetryLogsItem>(Assert.Single(app.Receiver.Logs));
        _ = Assert.Single(item.Request.ResourceLogs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Http_ChunkedPayloadLargerThanTheInitialBuffer_IsSupported(bool compressed)
    {
        await using var app = await TestApplication.CreateAsync(
            configureServices: static services => services.AddRequestDecompression(),
            configureApp: static app => app.UseRequestDecompression());

        var payload = CreateLargeTraceRequest();
        var data = payload.ToByteArray();
        Assert.HasCountGreaterThan(10 * OpenTelemetryPooledPayload.MinBufferSize, data);
        if (compressed)
        {
            using var buffer = new MemoryStream();
            await using (var gzipStream = new GZipStream(buffer, CompressionMode.Compress, leaveOpen: true))
            {
                await gzipStream.WriteAsync(data, XunitCancellationToken);
            }

            data = buffer.ToArray();
        }

        // The length of the stream is unknown, so the request has no Content-Length
        using var content = new StreamContent(new ChunkedReadStream(data, chunkSize: 1000));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        if (compressed)
        {
            content.Headers.ContentEncoding.Add("gzip");
        }

        using var response = await app.HttpClient.PostAsync("/v1/traces", content, XunitCancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var item = Assert.Single(app.Receiver.Traces.Cast<OpenTelemetryTracesItem>());
        Assert.Equal(payload, item.Request);
    }

    [Fact]
    public async Task Http_CompressedPayloadLargerThanItsContentLength_IsSupported()
    {
        await using var app = await TestApplication.CreateAsync(
            configureServices: static services => services.AddRequestDecompression(),
            configureApp: static app => app.UseRequestDecompression());

        var payload = CreateLargeTraceRequest();
        using var buffer = new MemoryStream();
        await using (var gzipStream = new GZipStream(buffer, CompressionMode.Compress, leaveOpen: true))
        {
            await gzipStream.WriteAsync(payload.ToByteArray(), XunitCancellationToken);
        }

        using var content = new ByteArrayContent(buffer.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        content.Headers.ContentEncoding.Add("gzip");

        using var response = await app.HttpClient.PostAsync("/v1/traces", content, XunitCancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var item = Assert.Single(app.Receiver.Traces.Cast<OpenTelemetryTracesItem>());
        Assert.Equal(payload, item.Request);
    }

    [Fact]
    public async Task Http_EmptyBody_StoresAnEmptyRequest()
    {
        await using var app = await TestApplication.CreateAsync();

        using var content = new ByteArrayContent([]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        using var response = await app.HttpClient.PostAsync("/v1/traces", content, XunitCancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var item = Assert.Single(app.Receiver.Traces.Cast<OpenTelemetryTracesItem>());
        Assert.Empty(item.Request.ResourceSpans);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(16_384)]
    [InlineData(100_000)]
    public async Task ReadPayload_ReadsTheWholeBody(int length)
    {
        var data = Enumerable.Range(0, length).Select(static i => (byte)(i % 251)).ToArray();
        long?[] contentLengths = [null, 0, length, length / 2, length + 1, long.MaxValue];
        foreach (var contentLength in contentLengths)
        {
            foreach (var chunkSize in new[] { 1, 1000, int.MaxValue })
            {
                var request = new DefaultHttpContext().Request;
                request.ContentLength = contentLength;
                request.Body = new ChunkedReadStream(data, chunkSize);

                using var payload = await OpenTelemetryHttpPayload.ReadPayloadAsync(request, XunitCancellationToken);
                Assert.True(payload.Span.SequenceEqual(data), $"Content-Length: {contentLength}, chunk size: {chunkSize}");
            }
        }
    }

    [Fact]
    public async Task ReadPayload_BodyThatFillsTheBuffer_DoesNotGrowTheBuffer()
    {
        var data = new byte[1024 * 1024];
        await using var stream = new ChunkedReadStream(data, chunkSize: 16 * 1024);
        using var payload = await OpenTelemetryPooledPayload.ReadAsync(stream, capacity: data.Length, maxLength: int.MaxValue, XunitCancellationToken);

        Assert.HasCount(data.Length, payload.Span);
        Assert.Equal(data.Length, stream.FirstRequestedLength);
        Assert.Equal(1, stream.LastRequestedLength);
    }

    [Fact]
    public async Task ReadPayload_BodyException_IsPropagated()
    {
        var exception = new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);
        var request = new DefaultHttpContext().Request;
        request.Body = new ChunkedReadStream(new byte[10_000], chunkSize: 1000, exception);

        var actual = await Assert.ThrowsAsync<BadHttpRequestException>(() => OpenTelemetryHttpPayload.ReadPayloadAsync(request, XunitCancellationToken));
        Assert.Same(exception, actual);
    }

    [Fact]
    public async Task ReadPayload_MaxLength()
    {
        var data = new byte[10_000];
        await using var validStream = new ChunkedReadStream(data, chunkSize: 1000);
        using var payload = await OpenTelemetryPooledPayload.ReadAsync(validStream, capacity: 0, maxLength: data.Length, XunitCancellationToken);
        Assert.HasCount(data.Length, payload.Span);

        await using var tooLongStream = new ChunkedReadStream(data, chunkSize: 1000);
        await Assert.ThrowsAsync<IOException>(() => OpenTelemetryPooledPayload.ReadAsync(tooLongStream, capacity: 0, maxLength: data.Length - 1, XunitCancellationToken));
    }

    [Fact]
    public async Task ReadPayload_Dispose()
    {
        await using var stream = new ChunkedReadStream([1, 2, 3], chunkSize: 1);
        var payload = await OpenTelemetryPooledPayload.ReadAsync(stream, capacity: 0, maxLength: int.MaxValue, XunitCancellationToken);
        payload.Dispose();
        payload.Dispose();

        Assert.Throws<ObjectDisposedException>(() => payload.Span.Length);
    }

    [Fact]
    public void Parse_RequestDoesNotReferenceThePayload()
    {
        var expected = CreateLargeTraceRequest();
        expected.ResourceSpans[0].Resource = new() { Attributes = { new KeyValue { Key = "bytes", Value = new AnyValue { BytesValue = ByteString.CopyFrom(new byte[5000]) } } } };

        var protobuf = expected.ToByteArray();
        var fromProtobuf = OpenTelemetryHttpPayload.Parse(ExportTraceServiceRequest.Parser, OpenTelemetryPayloadFormat.Protobuf, protobuf.AsSpan());
        Array.Fill(protobuf, (byte)0xFF);
        Assert.Equal(expected, fromProtobuf);

        var json = Encoding.UTF8.GetBytes(JsonFormatter.Default.Format(expected));
        var fromJson = OpenTelemetryHttpPayload.Parse(ExportTraceServiceRequest.Parser, OpenTelemetryPayloadFormat.Json, json.AsSpan());
        Array.Fill(json, (byte)0xFF);
        Assert.Equal(expected, fromJson);
    }

    [Fact]
    public async Task Http_InvalidCompressedPayload_Returns400()
    {
        await using var app = await TestApplication.CreateAsync(
            configureServices: static services => services.AddRequestDecompression(),
            configureApp: static app => app.UseRequestDecompression());

        using var content = new ByteArrayContent([0x00, 0xFF, 0xA5]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        content.Headers.ContentEncoding.Add("gzip");

        using var response = await app.HttpClient.PostAsync("/v1/logs", content, XunitCancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(app.Receiver.Logs);
    }

    [Fact]
    public async Task Grpc_PartialSuccess_IsReportedToTheClient()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: static services => services.AddOpenTelemetryReceiver(static _ => new RejectingHandler()));

        var client = new LogsService.LogsServiceClient(app.GrpcChannel);
        var response = await client.ExportAsync(new ExportLogsServiceRequest(), cancellationToken: XunitCancellationToken).ResponseAsync;

        Assert.Equal(2, response.PartialSuccess.RejectedLogRecords);
        Assert.Equal("rejected", response.PartialSuccess.ErrorMessage);
    }

    [Fact]
    public async Task Http_PartialSuccess_IsReportedToTheClient()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: static services => services.AddOpenTelemetryReceiver(static _ => new RejectingHandler()));

        using var response = await PostAsync(app.HttpClient, "/v1/logs", new ExportLogsServiceRequest());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsByteArrayAsync(XunitCancellationToken);
        var parsed = ExportLogsServiceResponse.Parser.ParseFrom(body);
        Assert.Equal(2, parsed.PartialSuccess.RejectedLogRecords);
        Assert.Equal("rejected", parsed.PartialSuccess.ErrorMessage);
    }

    [Fact]
    public async Task Http_TailFilter_FlushesTimedOutTracesWithoutFurtherTraffic()
    {
        var timeProvider = new FakeTimeProvider();
        await using var app = await TestApplication.CreateAsync(configureServices: services =>
        {
            services.AddSingleton<TimeProvider>(timeProvider);
            services.Configure<OpenTelemetryReceiverOptions>(static options => options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxTraceDuration = TimeSpan.FromMinutes(1),
                ShouldSample = static (context, _) => ValueTask.FromResult(context.TimedOut),
            }));
        });

        await SendTracesAsync(app.HttpClient, CreateTraceRequest("00000000000000000000000000000061", ("0000000000000062", "0000000000000061", "orphan-child")));
        Assert.Empty(GetTraceSpans(app.Receiver));

        // No other trace is received: only the background sweep can release the buffered trace. The
        // sweep waits on a PeriodicTimer, and a clock advance that happens before the timer is
        // created schedules no tick, so keep advancing until the sweep runs.
        await WaitForAsync(() =>
        {
            if (GetTraceSpans(app.Receiver).Count > 0)
                return true;

            timeProvider.Advance(TimeSpan.FromMinutes(2));
            return false;
        });

        var span = Assert.Single(GetTraceSpans(app.Receiver));
        Assert.Equal("orphan-child", span.Name);
    }

    [Fact]
    public async Task Http_TailFilter_DispatchesBufferedTracesWithoutTheRequestCancellationToken()
    {
        var recordingHandler = new CancellationRecordingHandler();
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.AddOpenTelemetryReceiver(_ => recordingHandler, static options => options.Samplers.Add(new OpenTelemetryTailSampler
        {
            MaxTraceDuration = TimeSpan.FromMinutes(1),
        })));

        await SendTracesAsync(app.HttpClient, CreateTraceRequest(
            "00000000000000000000000000000071",
            ("0000000000000072", "0000000000000071", "child"),
            ("0000000000000071", null, "root")));

        // The spans left the buffer, so aborting the request must not discard them.
        Assert.Equal(1, recordingHandler.TracesCallCount);
        Assert.False(recordingHandler.LastTracesTokenCanBeCanceled);
    }

    [Fact]
    public async Task Http_TailFilter_DropWholeTrace_KeepsDroppingLaterBatchesOfTheSameTrace()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: static services => services.Configure<OpenTelemetryReceiverOptions>(static options => options.Samplers.Add(new OpenTelemetryTailSampler
        {
            MaxTraceDuration = TimeSpan.FromMinutes(1),
            MaxBufferedSpansPerTrace = 2,
            OverflowPolicy = OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace,
        })));

        const string TraceId = "00000000000000000000000000000081";
        await SendTracesAsync(app.HttpClient, CreateTraceRequest(
            TraceId,
            ("0000000000000082", "0000000000000081", "child-1"),
            ("0000000000000083", "0000000000000081", "child-2"),
            ("0000000000000084", "0000000000000081", "child-3")));

        // The trace exceeded its own limit, so the later batch carrying the root span must be dropped too.
        await SendTracesAsync(app.HttpClient, CreateTraceRequest(TraceId, ("0000000000000081", null, "root")));

        Assert.Empty(GetTraceSpans(app.Receiver));
    }

    [Fact]
    public async Task Http_TailFilter_ReportsDroppedSpansAsPartialSuccess()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: static services => services.Configure<OpenTelemetryReceiverOptions>(static options => options.Samplers.Add(new OpenTelemetryTailSampler
        {
            MaxTraceDuration = TimeSpan.FromMinutes(1),
            MaxBufferedSpansPerTrace = 2,
            OverflowPolicy = OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace,
        })));

        using var response = await PostAsync(app.HttpClient, "/v1/traces", CreateTraceRequest(
            "00000000000000000000000000000091",
            ("0000000000000092", "0000000000000091", "child-1"),
            ("0000000000000093", "0000000000000091", "child-2"),
            ("0000000000000094", "0000000000000091", "child-3")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsByteArrayAsync(XunitCancellationToken);
        var parsed = ExportTraceServiceResponse.Parser.ParseFrom(body);
        Assert.Equal(3, parsed.PartialSuccess.RejectedSpans);
    }

    [Fact]
    public async Task Http_TailFilter_GlobalLimit_DoesNotTruncateATraceWithinItsOwnLimit()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(static options =>
        {
            options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxTraceDuration = TimeSpan.FromMinutes(10),
                MaxBufferedSpansPerTrace = 100,
                MaxBufferedSpans = 3,
                OverflowPolicy = OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace,
                ShouldSample = static (_, _) => ValueTask.FromResult(true),
            });
        }));

        // A large trace fills the global buffer
        await SendTracesAsync(app.HttpClient, CreateTraceRequest(
            "000000000000000000000000000000AA",
            ("00000000000000A2", "00000000000000A1", "a-child-1"),
            ("00000000000000A3", "00000000000000A1", "a-child-2"),
            ("00000000000000A4", "00000000000000A1", "a-child-3")));

        // A small, unrelated trace arrives while the buffer is full. It is far below its own limit, so it must be
        // buffered intact: the large trace is evicted instead.
        await SendTracesAsync(app.HttpClient, CreateTraceRequest("000000000000000000000000000000BB", ("00000000000000B2", "00000000000000B1", "b-child-1")));
        await SendTracesAsync(app.HttpClient, CreateTraceRequest("000000000000000000000000000000BB", ("00000000000000B1", null, "b-root")));

        var names = GetTraceSpans(app.Receiver).Select(static span => span.Name).ToList();
        Assert.HasCount(2, names);
        Assert.Contains("b-root", names);
        Assert.Contains("b-child-1", names);
    }

    [Fact]
    public async Task Http_TailFilter_GlobalLimit_DoesNotEmitAnEvictedTraceAsAFragment()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(static options =>
        {
            options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxTraceDuration = TimeSpan.FromMinutes(10),
                MaxBufferedSpansPerTrace = 100,
                MaxBufferedSpans = 3,
                OverflowPolicy = OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace,
                ShouldSample = static (_, _) => ValueTask.FromResult(true),
            });
        }));

        await SendTracesAsync(app.HttpClient, CreateTraceRequest(
            "000000000000000000000000000000CC",
            ("00000000000000C2", "00000000000000C1", "c-child-1"),
            ("00000000000000C3", "00000000000000C1", "c-child-2"),
            ("00000000000000C4", "00000000000000C1", "c-child-3")));

        // Evicts the trace above
        await SendTracesAsync(app.HttpClient, CreateTraceRequest("000000000000000000000000000000DD", ("00000000000000D2", "00000000000000D1", "d-child-1")));

        // The root of the evicted trace arrives. Emitting it alone would look like a complete single-span trace.
        await SendTracesAsync(app.HttpClient, CreateTraceRequest("000000000000000000000000000000CC", ("00000000000000C1", null, "c-root")));

        Assert.DoesNotContain(GetTraceSpans(app.Receiver), static span => span.Name.StartsWith("c-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Http_TailFilter_GlobalLimit_ReportsEvictedSpansToTheOwningClientOnly()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(static options =>
        {
            options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxTraceDuration = TimeSpan.FromMinutes(10),
                MaxBufferedSpansPerTrace = 100,
                MaxBufferedSpans = 2,
                OverflowPolicy = OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace,
            });
        }));

        await SendTracesAsync(app.HttpClient, CreateTraceRequest(
            "000000000000000000000000000000EE",
            ("00000000000000E2", "00000000000000E1", "e-child-1"),
            ("00000000000000E3", "00000000000000E1", "e-child-2")));

        // This request evicts the trace above. Those spans belong to the previous request, so they must not be
        // reported in this response: partial_success only describes the records this request sent.
        using var response = await PostAsync(app.HttpClient, "/v1/traces", CreateTraceRequest("000000000000000000000000000000FF", ("00000000000000F2", "00000000000000F1", "f-child-1")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsByteArrayAsync(XunitCancellationToken);
        var parsed = ExportTraceServiceResponse.Parser.ParseFrom(body);
        Assert.Null(parsed.PartialSuccess);
    }

    [Fact]
    public async Task Http_TailFilter_HandlerFailureOnABufferedTrace_DoesNotFailAnUnrelatedRequest()
    {
        var timeProvider = new FakeTimeProvider();
        await using var app = await TestApplication.CreateAsync(configureServices: services =>
        {
            services.AddSingleton<TimeProvider>(timeProvider);
            services.AddOpenTelemetryReceiver(static _ => new ThrowingTracesHandler("failing-"));
            services.Configure<OpenTelemetryReceiverOptions>(static options => options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxTraceDuration = TimeSpan.FromMinutes(1),

                // Disable the background sweep so the timed-out trace is flushed by the next incoming request
                SweepInterval = TimeSpan.FromHours(1),
                ShouldSample = static (_, _) => ValueTask.FromResult(true),
            }));
        });

        await SendTracesAsync(app.HttpClient, CreateTraceRequest("00000000000000000000000000000101", ("0000000000000102", "0000000000000101", "failing-child")));
        timeProvider.Advance(TimeSpan.FromMinutes(2));

        // This request flushes the trace above, whose handler throws. The failure belongs to another client.
        using var response = await PostAsync(app.HttpClient, "/v1/traces", CreateTraceRequest("00000000000000000000000000000102", ("0000000000000103", null, "healthy-root")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(GetTraceSpans(app.Receiver), static span => span.Name == "healthy-root");
    }

    [Fact]
    public async Task Http_TailFilter_GroupsDispatchedSpansByResourceAndScope()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(static options =>
        {
            options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxTraceDuration = TimeSpan.FromMinutes(10),
                ShouldSample = static (_, _) => ValueTask.FromResult(true),
            });
        }));

        await SendTracesAsync(app.HttpClient, CreateTraceRequest(
            "00000000000000000000000000000111",
            ("0000000000000111", null, "root"),
            ("0000000000000112", "0000000000000111", "child-1"),
            ("0000000000000113", "0000000000000111", "child-2")));

        // The client sent one resource and one scope, so the dispatched request must not repeat them per span.
        var item = Assert.Single(app.Receiver.Traces.Cast<OpenTelemetryTracesItem>());
        var resourceSpans = Assert.Single(item.Request.ResourceSpans);
        var scopeSpans = Assert.Single(resourceSpans.ScopeSpans);
        Assert.HasCount(3, scopeSpans.Spans);
    }

    [Fact]
    public async Task Http_TailFilter_MergesEqualResourcesOfSeveralRequests()
    {
        await using var app = await CreateTailSamplingApplicationAsync();

        await SendTracesAsync(app.HttpClient, CreateGroupedTraceRequest(("A", "", "S", "", "child-1", false), ("A", "", "S", "", "child-2", false)));
        await SendTracesAsync(app.HttpClient, CreateGroupedTraceRequest(("A", "", "S", "", "root", true)));

        Assert.Equal(["A||S||child-1,child-2,root"], GetDispatchedGroups(app.Receiver));
    }

    [Fact]
    public async Task Http_TailFilter_MergesInterleavedResources()
    {
        await using var app = await CreateTailSamplingApplicationAsync();

        await SendTracesAsync(app.HttpClient, CreateGroupedTraceRequest(
            ("A", "", "S", "", "root", true),
            ("B", "", "S", "", "child-1", false),
            ("A", "", "S", "", "child-2", false),
            ("A", "", "T", "", "child-3", false),
            ("B", "", "S", "", "child-4", false)));

        Assert.Equal(["A||S||root,child-2", "A||T||child-3", "B||S||child-1,child-4"], GetDispatchedGroups(app.Receiver));
        Assert.HasCount(2, Assert.Single(app.Receiver.Traces.Cast<OpenTelemetryTracesItem>()).Request.ResourceSpans);
    }

    [Fact]
    public async Task Http_TailFilter_DoesNotMergeDifferentSchemaUrls()
    {
        await using var app = await CreateTailSamplingApplicationAsync();

        await SendTracesAsync(app.HttpClient, CreateGroupedTraceRequest(
            ("A", "r1", "S", "s1", "root", true),
            ("A", "r2", "S", "s1", "child-1", false),
            ("A", "r1", "S", "s2", "child-2", false),
            ("A", "r1", "S", "s1", "child-3", false)));

        Assert.Equal(["A|r1|S|s1|root,child-3", "A|r1|S|s2|child-2", "A|r2|S|s1|child-1"], GetDispatchedGroups(app.Receiver));
        Assert.HasCount(2, Assert.Single(app.Receiver.Traces.Cast<OpenTelemetryTracesItem>()).Request.ResourceSpans);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(100)]
    public async Task Http_TailFilter_SplitsTracesWithAnyTraceIdLength(int length)
    {
        var sampledTraces = new ConcurrentQueue<string>();
        await using var app = await CreateTailSamplingApplicationAsync(sampledTraces);

        // The ids only differ in their last byte
        var firstTraceId = Enumerable.Repeat((byte)0xAB, length).ToArray();
        var secondTraceId = firstTraceId.ToArray();
        secondTraceId[^1] = 0xCD;

        var request = CreateTraceRequest(
            Convert.ToHexString(firstTraceId),
            ("0000000000000001", null, "first-root"),
            ("0000000000000002", null, "second-root"),
            ("0000000000000003", "0000000000000001", "first-child"),
            ("0000000000000004", "0000000000000002", "second-child"));
        var spans = request.ResourceSpans[0].ScopeSpans[0].Spans;
        spans[1].TraceId = spans[3].TraceId = ByteString.CopyFrom(secondTraceId);

        await SendTracesAsync(app.HttpClient, request);

        Assert.Equal([Convert.ToHexString(firstTraceId), Convert.ToHexString(secondTraceId)], sampledTraces.ToArray());
        Assert.Equal(["||||first-root,first-child", "||||second-root,second-child"], GetDispatchedGroups(app.Receiver));
    }

    [Fact]
    public async Task AddOpenTelemetryReceiver_RegisteringTheSameReceiverTwice_DispatchesOnce()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: static services => services.AddInMemoryOpenTelemetryReceiver());

        await SendLogsAsync(app.HttpClient, "hello");

        Assert.Single(app.Receiver.Logs);
    }

    [Fact]
    public async Task AddOpenTelemetryReceiver_RegisteringTheSameReceiverTypeTwice_DispatchesOnce()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: static services =>
        {
            services.AddOpenTelemetryReceiver<TestReceiver>();
            services.AddOpenTelemetryReceiver<TestReceiver>();
        });

        await SendLogsAsync(app.HttpClient, "hello");

        Assert.Equal(1, app.App.Services.GetRequiredService<TestReceiver>().ReceivedLogsCount);
    }

    [Fact]
    public async Task Http_JsonPayload_ResponseIsJsonEncoded()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: static services => services.AddOpenTelemetryReceiver(static _ => new RejectingHandler()));

        const string Payload = """{"resourceLogs":[{"scopeLogs":[{"logRecords":[{"body":{"stringValue":"hello"}}]}]}]}""";
        using var response = await PostJsonAsync(app.HttpClient, "/v1/logs", Payload);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync(XunitCancellationToken);
        using var document = JsonDocument.Parse(body);
        var partialSuccess = document.RootElement.GetProperty("partialSuccess");
        Assert.Equal("2", partialSuccess.GetProperty("rejectedLogRecords").GetString());
        Assert.Equal("rejected", partialSuccess.GetProperty("errorMessage").GetString());
    }

    [Fact]
    public async Task MapOpenTelemetryReceiverEndpoints_ReturnsABuilderThatAppliesConventions()
    {
        await using var app = await TestApplication.CreateAsync(
            configureApp: static app => app.MapOpenTelemetryReceiverEndpoints().WithMetadata(new EndpointNameMetadata("otlp")),
            mapEndpoints: false);

        var endpoints = app.App.Services.GetRequiredService<EndpointDataSource>().Endpoints;
        var httpEndpoints = endpoints.Where(static endpoint => endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName == "otlp").ToList();

        // The three HTTP endpoints and the three gRPC services
        Assert.NotEmpty(httpEndpoints);
        Assert.Contains(httpEndpoints, static endpoint => (endpoint as RouteEndpoint)?.RoutePattern.RawText == "/v1/logs");
        Assert.Contains(httpEndpoints, static endpoint => (endpoint as RouteEndpoint)?.RoutePattern.RawText == "/v1/traces");
        Assert.Contains(httpEndpoints, static endpoint => (endpoint as RouteEndpoint)?.RoutePattern.RawText == "/v1/metrics");
    }

    [Fact]
    public async Task Http_TailFilter_HandlesConcurrentRequestsForTheSameTrace()
    {
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(static options =>
        {
            options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxTraceDuration = TimeSpan.FromMinutes(10),
                MaxBufferedSpansPerTrace = 1000,
                MaxBufferedSpans = 10_000,
                ShouldSample = static (_, _) => ValueTask.FromResult(true),
            });
        }));

        const int RequestCount = 50;
        var tasks = new List<Task>(RequestCount);
        for (var i = 0; i < RequestCount; i++)
        {
            var spanId = (0x200 + i).ToString("x16", CultureInfo.InvariantCulture);
            tasks.Add(SendTracesAsync(app.HttpClient, CreateTraceRequest("00000000000000000000000000000121", (spanId, "0000000000000121", "child-" + i.ToString(CultureInfo.InvariantCulture)))));
        }

        await Task.WhenAll(tasks);
        Assert.Empty(GetTraceSpans(app.Receiver));

        await SendTracesAsync(app.HttpClient, CreateTraceRequest("00000000000000000000000000000121", ("0000000000000121", null, "root")));

        // Every span must be released exactly once, whichever order the concurrent requests were processed in
        var spans = GetTraceSpans(app.Receiver);
        Assert.HasCount(RequestCount + 1, spans);
        Assert.HasCount(RequestCount + 1, spans.Select(static span => span.Name).Distinct(StringComparer.Ordinal).ToList());
    }

    [Fact]
    public async Task InMemoryReceiver_UsesTheInjectedTimeProvider()
    {
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero));
        await using var app = await TestApplication.CreateAsync(configureServices: services => services.AddSingleton<TimeProvider>(timeProvider));

        await SendLogsAsync(app.HttpClient, "hello");

        var item = Assert.Single(app.Receiver.Logs);
        Assert.Equal(timeProvider.GetUtcNow(), item.ReceivedAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void OpenTelemetryTailSampler_RejectsInvalidSpanLimits(int value)
    {
        var sampler = new OpenTelemetryTailSampler();

        Assert.Throws<ArgumentOutOfRangeException>(() => sampler.MaxBufferedSpans = value);
        Assert.Throws<ArgumentOutOfRangeException>(() => sampler.MaxBufferedSpansPerTrace = value);
    }

    [Fact]
    public void OpenTelemetryTailSampler_RejectsInvalidDurations()
    {
        var sampler = new OpenTelemetryTailSampler();

        Assert.Throws<ArgumentOutOfRangeException>(() => sampler.MaxTraceDuration = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => sampler.MaxTraceDuration = TimeSpan.FromSeconds(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => sampler.SweepInterval = TimeSpan.Zero);
    }

    [Fact]
    public void OpenTelemetryHandlerContext_CanBeCreatedByHandlerTests()
    {
        var partialSuccess = new OpenTelemetryPartialSuccess();
        var context = new OpenTelemetryHandlerContext(OpenTelemetryTransport.Grpc, "POST /v1/logs", partialSuccess);

        context.PartialSuccess.Reject(3, "nope");

        Assert.Equal("POST /v1/logs", context.Method);
        Assert.Equal(OpenTelemetryTransport.Grpc, context.Transport);
        Assert.Equal(3, partialSuccess.RejectedCount);

        // A default instance must not hand out a null Method
        Assert.Equal("", default(OpenTelemetryHandlerContext).Method);
    }

    [Fact]
    public async Task Documentation_AssertOnReceivedLogs()
    {
        #region OpenTelemetryCollectorInMemory_AssertOnReceivedLogs
        // Host the receiver in memory, with the ASP.NET Core test server
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddInMemoryOpenTelemetryReceiver();

        await using var app = builder.Build();
        app.MapOpenTelemetryReceiverEndpoints();
        await app.StartAsync();

        // Send an OTLP/HTTP export request, as the OTLP exporter of an application does
        var exportRequest = new ExportLogsServiceRequest
        {
            ResourceLogs =
            {
                new ResourceLogs
                {
                    ScopeLogs =
                    {
                        new ScopeLogs
                        {
                            LogRecords =
                            {
                                new LogRecord
                                {
                                    Body = new AnyValue { StringValue = "Order shipped" },
                                    Attributes = { new KeyValue { Key = "order.id", Value = new AnyValue { IntValue = 42 } } },
                                },
                            },
                        },
                    },
                },
            },
        };

        using var httpClient = app.GetTestClient();
        using var content = new ByteArrayContent(exportRequest.ToByteArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        using var response = await httpClient.PostAsync(new Uri("/v1/logs", UriKind.Relative), content);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Read what the receiver stored: one item per export request
        var receiver = app.Services.GetRequiredService<InMemoryOpenTelemetryHandler>();
        var item = Assert.Single(receiver.Logs.OfType<OpenTelemetryLogsItem>());
        Assert.Equal("POST /v1/logs", item.Method);

        var logRecord = item.Request.ResourceLogs.SelectMany(r => r.ScopeLogs).SelectMany(s => s.LogRecords).Single();
        Assert.Equal("Order shipped", logRecord.Body.StringValue);
        Assert.Equal(42, logRecord.Attributes.Single(attribute => attribute.Key == "order.id").Value.IntValue);
        #endregion
    }

    [Fact]
    public async Task Documentation_OtlpJson()
    {
        #region OpenTelemetryCollector_OtlpJson
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddInMemoryOpenTelemetryReceiver();

        await using var app = builder.Build();
        app.MapOpenTelemetryReceiverEndpoints();
        await app.StartAsync();

        // OTLP/JSON: trace and span ids are hexadecimal strings
        using var httpClient = app.GetTestClient();
        using var content = new StringContent("""
            {"resourceSpans":[{"scopeSpans":[{"spans":[
              {"traceId":"5b8efff798038103d269b633813fc60c","spanId":"eee19b7ec3c1b174","name":"GET /orders"}
            ]}]}]}
            """, Encoding.UTF8, "application/json");
        using var response = await httpClient.PostAsync(new Uri("/v1/traces", UriKind.Relative), content);

        // The response uses the encoding of the request
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var receiver = app.Services.GetRequiredService<InMemoryOpenTelemetryHandler>();
        var span = receiver.Traces.OfType<OpenTelemetryTracesItem>()
            .SelectMany(item => item.Request.ResourceSpans)
            .SelectMany(resourceSpans => resourceSpans.ScopeSpans)
            .SelectMany(scopeSpans => scopeSpans.Spans)
            .Single();
        Assert.Equal("GET /orders", span.Name);
        Assert.Equal("5b8efff798038103d269b633813fc60c", Convert.ToHexStringLower(span.TraceId.Span));
        #endregion
    }

    [Fact]
    public async Task Documentation_ConfigureEndpoints()
    {
        #region OpenTelemetryCollector_ConfigureEndpoints
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddInMemoryOpenTelemetryReceiver(options =>
        {
            options.HttpLogsEndpoint = "/otlp/v1/logs";
            options.HttpTracesEndpoint = "/otlp/v1/traces";
            options.HttpMetricsEndpoint = null;   // null: the endpoint is not mapped
            options.EnableGrpcEndpoints = false;  // no gRPC services
        });

        await using var app = builder.Build();
        app.MapOpenTelemetryReceiverEndpoints();
        await app.StartAsync();

        using var httpClient = app.GetTestClient();
        using var logsContent = new ByteArrayContent(new ExportLogsServiceRequest().ToByteArray());
        using var logsResponse = await httpClient.PostAsync(new Uri("/otlp/v1/logs", UriKind.Relative), logsContent);
        Assert.Equal(HttpStatusCode.OK, logsResponse.StatusCode);

        using var metricsContent = new ByteArrayContent(new ExportMetricsServiceRequest().ToByteArray());
        using var metricsResponse = await httpClient.PostAsync(new Uri("/v1/metrics", UriKind.Relative), metricsContent);
        Assert.Equal(HttpStatusCode.NotFound, metricsResponse.StatusCode);
        #endregion
    }

    [Fact]
    public async Task Documentation_GrpcExport()
    {
        #region OpenTelemetryCollector_GrpcExport
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddInMemoryOpenTelemetryReceiver();

        await using var app = builder.Build();
        app.MapOpenTelemetryReceiverEndpoints();
        await app.StartAsync();

        // The gRPC client classes are generated from the OTLP protos, in the same namespaces as the messages
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = app.GetTestServer().CreateHandler() });
        var client = new TraceService.TraceServiceClient(channel);
        _ = await client.ExportAsync(new ExportTraceServiceRequest { ResourceSpans = { new ResourceSpans() } });

        var receiver = app.Services.GetRequiredService<InMemoryOpenTelemetryHandler>();
        var item = Assert.Single(receiver.Traces);
        Assert.Equal("/opentelemetry.proto.collector.trace.v1.TraceService/Export", item.Method);
        #endregion
    }

    [Fact]
    public async Task Documentation_UseCustomHandler()
    {
        #region OpenTelemetryCollector_UseCustomHandler
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        // The handler is registered as a singleton, and gets its dependencies from the service provider
        builder.Services.AddOpenTelemetryReceiver<SpanNameCollector>();

        await using var app = builder.Build();
        app.MapOpenTelemetryReceiverEndpoints();
        await app.StartAsync();

        var exportRequest = new ExportTraceServiceRequest
        {
            ResourceSpans = { new ResourceSpans { ScopeSpans = { new ScopeSpans { Spans = { new Span { Name = "GET /orders" } } } } } },
        };

        using var httpClient = app.GetTestClient();
        using var content = new ByteArrayContent(exportRequest.ToByteArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        using var response = await httpClient.PostAsync(new Uri("/v1/traces", UriKind.Relative), content);

        Assert.Equal(["GET /orders"], app.Services.GetRequiredService<SpanNameCollector>().SpanNames.ToArray());
        #endregion
    }

    [Fact]
    public async Task Documentation_UnitTestHandler()
    {
        #region OpenTelemetryCollector_UnitTestHandler
        var scopeLogs = new ScopeLogs();
        for (var i = 0; i < 105; i++)
        {
            scopeLogs.LogRecords.Add(new LogRecord());
        }

        var exportRequest = new ExportLogsServiceRequest { ResourceLogs = { new ResourceLogs { ScopeLogs = { scopeLogs } } } };

        // Call the handler directly, without hosting the receiver
        var partialSuccess = new OpenTelemetryPartialSuccess();
        var context = new OpenTelemetryHandlerContext(OpenTelemetryTransport.Http, "POST /v1/logs", partialSuccess);
        await new DropOversizedLogsHandler().HandleLogsAsync(context, exportRequest, CancellationToken.None);

        Assert.Equal(5, partialSuccess.RejectedCount);
        Assert.Equal("The storage quota is exceeded", partialSuccess.ErrorMessage);
        #endregion
    }

    [Fact]
    public async Task Documentation_InMemoryHandlerRetention()
    {
        #region OpenTelemetryCollectorInMemory_RetentionAndTime
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var receiver = new InMemoryOpenTelemetryHandler(new InMemoryOpenTelemetryHandlerOptions { MaximumLogCount = 2 }, timeProvider);
        var context = new OpenTelemetryHandlerContext(OpenTelemetryTransport.Http, "POST /v1/logs", new OpenTelemetryPartialSuccess());

        foreach (var message in new[] { "first", "second", "third" })
        {
            var exportRequest = new ExportLogsServiceRequest
            {
                ResourceLogs = { new ResourceLogs { ScopeLogs = { new ScopeLogs { LogRecords = { new LogRecord { Body = new AnyValue { StringValue = message } } } } } } },
            };

            await receiver.HandleLogsAsync(context, exportRequest, CancellationToken.None);
            timeProvider.Advance(TimeSpan.FromSeconds(1));
        }

        // Only the 2 most recent export requests are kept
        var items = receiver.Logs.OfType<OpenTelemetryLogsItem>().ToList();
        Assert.Equal(["second", "third"], items.Select(item => item.Request.ResourceLogs[0].ScopeLogs[0].LogRecords[0].Body.StringValue).ToArray());

        // ReceivedAt comes from the TimeProvider
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 1, TimeSpan.Zero), items[0].ReceivedAt);
        #endregion
    }

    [Fact]
    public async Task Documentation_RegisterSampler()
    {
        #region OpenTelemetryCollector_AddSampler
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddInMemoryOpenTelemetryReceiver(options =>
        {
            options.Samplers.Add(new KeepOnlyNonEmptyRequestsSampler());
        });
        #endregion

        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapOpenTelemetryReceiverEndpoints();
        await app.StartAsync(XunitCancellationToken);
        using var httpClient = app.GetTestClient();

        using var emptyResponse = await PostAsync(httpClient, "/v1/logs", new ExportLogsServiceRequest());
        Assert.Equal(HttpStatusCode.OK, emptyResponse.StatusCode);
        var receiver = app.Services.GetRequiredService<InMemoryOpenTelemetryHandler>();
        Assert.Empty(receiver.Logs);

        await SendLogsAsync(httpClient, "not empty");
        Assert.Single(receiver.Logs);
    }

    [Fact]
    public async Task Documentation_TailSampling()
    {
        #region OpenTelemetryCollector_TailSamplingByRootSpan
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
        #endregion
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (condition())
                return;

            await Task.Delay(25, XunitCancellationToken);
        }

        Assert.Fail("The condition was not met before the timeout");
    }

#pragma warning disable CA5394 // The randomized tests are not security sensitive
    [Theory]
    [InlineData(OpenTelemetryTailBufferOverflowPolicy.DropWholeTrace)]
    [InlineData(OpenTelemetryTailBufferOverflowPolicy.DropOldestSpans)]
    [InlineData(OpenTelemetryTailBufferOverflowPolicy.DropNewestSpans)]
    public async Task TailSampler_LowerBoundsOfExpiration_GiveTheResultsOfAFullScan(OpenTelemetryTailBufferOverflowPolicy overflowPolicy)
    {
        var sampledCount = 0;
        var dispatchedCount = 0;
        var timedOutCount = 0;
        for (var seed = 0; seed < 20; seed++)
        {
            var expected = await RunTailSamplerScenarioAsync(seed, overflowPolicy, disableExpirationLowerBounds: true);
            var actual = await RunTailSamplerScenarioAsync(seed, overflowPolicy, disableExpirationLowerBounds: false);
            Assert.Equal(expected, actual);

            sampledCount += expected.Count(line => line.StartsWith("sample ", StringComparison.Ordinal));
            dispatchedCount += expected.Count(line => line.StartsWith("dispatch ", StringComparison.Ordinal));
            timedOutCount += expected.Count(line => line.Contains("timedOut=True", StringComparison.Ordinal));
        }

        // The scenarios accept and reject traces, and some of them time out
        Assert.True(dispatchedCount > 0);
        Assert.True(sampledCount > dispatchedCount);
        Assert.True(timedOutCount > 0);
    }

    private static readonly string[] JsonNormalizationInputs =
    [
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":"5B8EFFF798038103D269B633813FC60C","spanId":"EEE19B7EC3C1B174","parentSpanId":"EEE19B7EC3C1B173","name":"span"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":"5b8efff798038103d269b633813fc60c","spanId":"eee19b7ec3c1b174","parentSpanId":"","name":"span"}]}]}]}""",
        """{"resource_spans":[{"scope_spans":[{"spans":[{"trace_id":"5b8efff798038103d269b633813fc60c","span_id":"eee19b7ec3c1b174","parent_span_id":"eee19b7ec3c1b173"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":"W47/95gDgQPSabYzgT/GDA==","spanId":"7uGbfsPBsXQ="}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":"5B8EFFF798038103D269B633813FC60","spanId":"EEE19B7EC3C1B1744","parentSpanId":"GEE19B7EC3C1B174"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":5,"spanId":null,"parentSpanId":true}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":{"spanId":"EEE19B7EC3C1B174"},"spanId":["EEE19B7EC3C1B174"]}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":"5B8EFFF798038103D269B633813FC60C","spanId":"EEE19B7EC3C1B174"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"spanId":"EEE19B7EC3C1B174","spanId":"EEE19B7EC3C1B175"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"name":"a","name":"b"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"name":"a"},{"name":"b"}]}],"scopeSpans":[]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"name":"éé\n\t\/\"\\😀 é😀","kind":2,"startTimeUnixNano":"1700000000000000000","endTimeUnixNano":1700000000000000001}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"name":"\ud800"}]}]}]}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"name":"\udc00\ud800"}]}]}]}""",
        """{"\ud800":1}""",
        """{"resourceSpans":[{"scopeSpans":[{"spans":[{"kind":2.5,"droppedAttributesCount":1e400,"status":{"code":-0}}]}]}]}""",
        """{"resourceLogs":[{"scopeLogs":[{"logRecords":[{"body":{"stringValue":"from-json"},"traceId":"5B8EFFF798038103D269B633813FC60C","spanId":"EEE19B7EC3C1B174","severityNumber":"SEVERITY_NUMBER_INFO"}]}]}]}""",
        """{"resourceMetrics":[{"scopeMetrics":[{"metrics":[{"name":"m","gauge":{"dataPoints":[{"asInt":"42","exemplars":[{"traceId":"5B8EFFF798038103D269B633813FC60C","spanId":"EEE19B7EC3C1B174"}]}]}}]}]}]}""",
        """ { "resourceSpans" : [ { "scopeSpans" : [ { "spans" : [ { "traceId" : "5B8EFFF798038103D269B633813FC60C" } ] } ] } ] } """,
        """{"unknown":{"traceId":"5B8EFFF798038103D269B633813FC60C"},"resourceSpans":[]}""",
        """{"resourceSpans":["5B8EFFF798038103D269B633813FC60C"]}""",
        """{"resourceSpans":{}}""",
        """{}""",
        """[]""",
        """null""",
        """5""",
        """ "text" """,
        """true""",
        "",
        " ",
        """{} x""",
        """{}{}""",
        """{,}""",
        """{"a":1,}""",
        """{"a":[1,]}""",
        """{"a":1 /* comment */}""",
        "\uFEFF{}",
        """{"a":"b""",
        """{"a":"line""" + "\n" + """break"}""",
        string.Concat(Enumerable.Repeat("""{"a":""", 63)) + "1" + new string('}', 63),
        string.Concat(Enumerable.Repeat("""{"a":""", 64)) + "1" + new string('}', 64),
        string.Concat(Enumerable.Repeat("""{"a":""", 65)) + "1" + new string('}', 65),
        string.Concat(Enumerable.Repeat("""{"a":[""", 32)) + "1" + string.Concat(Enumerable.Repeat("]}", 32)),
        "{" + string.Join(',', Enumerable.Range(0, 64).Select(i => $"\"p{i}\":{i}")) + "}",
        "{" + string.Join(',', Enumerable.Range(0, 65).Select(i => $"\"p{i}\":{i}")) + "}",
        "{" + string.Join(',', Enumerable.Range(0, 65).Select(i => $"\"p{i % 64}\":{i}")) + "}",
    ];

    public static TheoryData<string> JsonNormalizationCases => new(JsonNormalizationInputs);

    [Theory]
    [MemberData(nameof(JsonNormalizationCases))]
    public void Json_Normalization_MatchesTheDocumentPath(string json)
    {
        AssertJsonNormalizationMatchesTheDocumentPath(Encoding.UTF8.GetBytes(json));
    }

    [Theory]
    [InlineData("7B2261223A22FF227D")] // {"a":"\xFF"}
    [InlineData("7B22FF223A317D")] // {"\xFF":1}
    [InlineData("7B2261223A22C3227D")] // {"a":"\xC3"}, truncated sequence
    [InlineData("7B2261223A22EDA080227D")] // {"a":"<encoded surrogate>"}
    [InlineData("7B2261223A225C6E FF227D")] // {"a":"\n\xFF"}, escaped and invalid
    [InlineData("7B2274726163654964223A22FF227D")] // {"traceId":"\xFF"}
    [InlineData("EFBBBF7B7D")] // BOM {}
    public void Json_Normalization_InvalidUtf8_MatchesTheDocumentPath(string hex)
    {
        AssertJsonNormalizationMatchesTheDocumentPath(Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal)));
    }

    [Fact]
    public void Json_Normalization_RandomMutations_MatchTheDocumentPath()
    {
        byte[][] tokens = [.. new[] { "{", "}", "[", "]", ",", ":", "\"", "\\", "\\u0041", "\\ud800", "é", "😀", "null", "true", "1e5", "-0", " ", "\"traceId\":", "\"spanId\":", "\"parent_span_id\":", "\"5B8EFFF798038103D269B633813FC60C\"", "\"EEE19B7EC3C1B174\"", "\"name\":" }.Select(Encoding.UTF8.GetBytes), [0xFF], [0xC3]];
        byte[][] seeds = [.. JsonNormalizationInputs.Select(Encoding.UTF8.GetBytes).Where(seed => seed.Length > 0)];

        var random = new Random(42);
        for (var i = 0; i < 20_000; i++)
        {
            var data = new List<byte>(seeds[random.Next(seeds.Length)]);
            var mutationCount = random.Next(1, 4);
            for (var j = 0; j < mutationCount; j++)
            {
                var position = random.Next(data.Count + 1);
                switch (random.Next(4))
                {
                    case 0:
                        data.InsertRange(position, tokens[random.Next(tokens.Length)]);
                        break;

                    case 1 when position < data.Count:
                        data.RemoveRange(position, random.Next(1, Math.Min(4, data.Count - position) + 1));
                        break;

                    case 2 when position < data.Count:
                        data[position] = (byte)random.Next(256);
                        break;

                    default:
                        var start = random.Next(data.Count + 1);
                        var length = random.Next(0, data.Count - start + 1);
                        data.InsertRange(position, data.GetRange(start, length));
                        break;
                }
            }

            AssertJsonNormalizationMatchesTheDocumentPath([.. data]);
        }
    }

    [Fact]
    public void Json_Normalization_UsualPayloadsAreConvertedInPlace()
    {
        var payload = """
            {"resourceSpans":[{"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"café é"}}]},"scopeSpans":[{"spans":[{"traceId":"000102030405060708090a0b0c0d0e0f","spanId":"1011121314151617","parentSpanId":"","name":"json-span"}]}]}]}
            """u8;

        Assert.True(OpenTelemetryHttpPayload.TryNormalizeJsonInPlace(payload, out var json));
        Assert.Equal("""{"resourceSpans":[{"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"café é"}}]},"scopeSpans":[{"spans":[{"traceId":"AAECAwQFBgcICQoLDA0ODw==","spanId":"EBESExQVFhc=","parentSpanId":"","name":"json-span"}]}]}]}""", json);
    }

    private static void AssertJsonNormalizationMatchesTheDocumentPath(byte[] data)
    {
        var expected = Capture(() => OpenTelemetryHttpPayload.NormalizeJsonWithDocument(data));
        var actual = Capture(() => OpenTelemetryHttpPayload.NormalizeJson(data));
        AssertSameOutcome(expected, actual);
        if (expected.Exception is not null)
            return;

        using (var expectedDocument = JsonDocument.Parse(expected.Value!))
        using (var actualDocument = JsonDocument.Parse(actual.Value!))
        {
            Assert.True(AreEqual(expectedDocument.RootElement, actualDocument.RootElement), $"Input: {Convert.ToHexString(data)}\nExpected: {expected.Value}\nActual: {actual.Value}");
        }

        AssertSameOutcome(
            Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportTraceServiceRequest>(expected.Value!)),
            Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportTraceServiceRequest>(actual.Value!)));
        AssertSameOutcome(
            Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportLogsServiceRequest>(expected.Value!)),
            Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportLogsServiceRequest>(actual.Value!)));
        AssertSameOutcome(
            Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportMetricsServiceRequest>(expected.Value!)),
            Capture(() => OpenTelemetryHttpPayload.OtlpJsonParser.Parse<ExportMetricsServiceRequest>(actual.Value!)));

        // The numbers are compared as written: both paths copy them without parsing them
        static bool AreEqual(JsonElement expected, JsonElement actual)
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

        static (T? Value, Exception? Exception) Capture<T>(Func<T> func)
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

        void AssertSameOutcome<T>((T? Value, Exception? Exception) expected, (T? Value, Exception? Exception) actual)
        {
            Assert.Equal(expected.Exception?.GetType(), actual.Exception?.GetType());
            Assert.Equal(expected.Exception?.Message, actual.Exception?.Message);
            if (expected.Exception is null && expected.Value is not string)
            {
                Assert.Equal(expected.Value, actual.Value);
            }
        }
    }

    private static async Task<List<string>> RunTailSamplerScenarioAsync(int seed, OpenTelemetryTailBufferOverflowPolicy overflowPolicy, bool disableExpirationLowerBounds)
    {
        var random = new Random(seed);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var handler = new OpenTelemetryTraceTailSamplerHandler(timeProvider, Microsoft.Extensions.Logging.Abstractions.NullLogger<OpenTelemetryTraceTailSamplerHandler>.Instance)
        {
            DisableExpirationLowerBounds = disableExpirationLowerBounds,
        };

        var log = new List<string>();
        var tailSampler = new OpenTelemetryTailSampler
        {
            MaxTraceDuration = TimeSpan.FromSeconds(random.Next(1, 60)),
            MaxBufferedSpansPerTrace = random.Next(1, 8),
            MaxBufferedSpans = random.Next(1, 200),
            OverflowPolicy = overflowPolicy,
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

        var traceCount = random.Next(4, 300);
        for (var i = 0; i < 3000; i++)
        {
            switch (random.Next(20))
            {
                case 0:
                    // The clock can go backwards
                    timeProvider.UtcNow += TimeSpan.FromMilliseconds(random.Next(-20_000, 60_000));
                    break;

                case 1:
                    timeProvider.UtcNow += TimeSpan.FromMinutes(random.Next(-10, 11));
                    break;

                case 2:
                    await handler.FlushTimedOutTracesAsync(tailSampler, Dispatch, XunitCancellationToken);
                    log.Add($"flush {i}");
                    break;

                default:
                    var scopeSpans = new ScopeSpans();
                    var spanCount = random.Next(1, 5);
                    for (var j = 0; j < spanCount; j++)
                    {
                        var traceId = new byte[16];
                        BitConverter.TryWriteBytes(traceId, random.Next(traceCount));
                        var spanId = new byte[8];
                        random.NextBytes(spanId);
                        scopeSpans.Spans.Add(new Span
                        {
                            TraceId = ByteString.CopyFrom(traceId),
                            SpanId = ByteString.CopyFrom(spanId),
                            ParentSpanId = random.Next(6) is 0 ? ByteString.Empty : ByteString.CopyFrom(spanId),
                            Name = "span-" + j.ToString(CultureInfo.InvariantCulture),
                        });
                    }

                    var request = new ExportTraceServiceRequest();
                    request.ResourceSpans.Add(new ResourceSpans { ScopeSpans = { scopeSpans } });
                    var partialSuccess = new OpenTelemetryPartialSuccess();
                    await handler.HandleAsync(OpenTelemetryHandlerContext.CreateHttp("request-" + i.ToString(CultureInfo.InvariantCulture), partialSuccess), request, tailSampler, Dispatch, XunitCancellationToken);
                    log.Add($"request {i} at {timeProvider.UtcNow:O} rejected={partialSuccess.RejectedCount} {partialSuccess.ErrorMessage}");
                    break;
            }
        }

        return log;
    }
#pragma warning restore CA5394

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient httpClient, string endpoint, IMessage payload)
    {
        using var content = new ByteArrayContent(payload.ToByteArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        return await httpClient.PostAsync(endpoint, content, XunitCancellationToken);
    }

    private static async Task<HttpResponseMessage> PostJsonAsync(HttpClient httpClient, string endpoint, string payload)
    {
        using var content = new ByteArrayContent(Encoding.UTF8.GetBytes(payload));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return await httpClient.PostAsync(endpoint, content, XunitCancellationToken);
    }

    private static async Task SendLogsAsync(HttpClient httpClient, string body, string endpoint = "/v1/logs")
    {
        var payload = new ExportLogsServiceRequest();
        payload.ResourceLogs.Add(new global::OpenTelemetry.Proto.Logs.V1.ResourceLogs
        {
            ScopeLogs =
            {
                new global::OpenTelemetry.Proto.Logs.V1.ScopeLogs
                {
                    LogRecords =
                    {
                        new global::OpenTelemetry.Proto.Logs.V1.LogRecord
                        {
                            Body = new global::OpenTelemetry.Proto.Common.V1.AnyValue
                            {
                                StringValue = body,
                            },
                        },
                    },
                },
            },
        });

        using var content = new ByteArrayContent(payload.ToByteArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");

        using var response = await httpClient.PostAsync(endpoint, content, XunitCancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static async Task SendTracesAsync(HttpClient httpClient, ExportTraceServiceRequest payload, string endpoint = "/v1/traces")
    {
        using var content = new ByteArrayContent(payload.ToByteArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");

        using var response = await httpClient.PostAsync(endpoint, content, XunitCancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static ExportTraceServiceRequest CreateTraceRequest(string traceId, params (string SpanId, string? ParentSpanId, string Name)[] spans)
    {
        var payload = new ExportTraceServiceRequest();
        var resourceSpans = new global::OpenTelemetry.Proto.Trace.V1.ResourceSpans();
        var scopeSpans = new global::OpenTelemetry.Proto.Trace.V1.ScopeSpans();
        resourceSpans.ScopeSpans.Add(scopeSpans);
        payload.ResourceSpans.Add(resourceSpans);

        foreach (var span in spans)
        {
            scopeSpans.Spans.Add(new global::OpenTelemetry.Proto.Trace.V1.Span
            {
                TraceId = ByteString.CopyFrom(Convert.FromHexString(traceId)),
                SpanId = ByteString.CopyFrom(Convert.FromHexString(span.SpanId)),
                ParentSpanId = span.ParentSpanId is null ? ByteString.Empty : ByteString.CopyFrom(Convert.FromHexString(span.ParentSpanId)),
                Name = span.Name,
            });
        }

        return payload;
    }

    private static Task<TestApplication> CreateTailSamplingApplicationAsync(ConcurrentQueue<string>? sampledTraces = null)
    {
        return TestApplication.CreateAsync(configureServices: services => services.Configure<OpenTelemetryReceiverOptions>(options =>
        {
            options.Samplers.Add(new OpenTelemetryTailSampler
            {
                MaxTraceDuration = TimeSpan.FromMinutes(10),
                ShouldSample = (context, _) =>
                {
                    sampledTraces?.Enqueue(context.TraceId);
                    return ValueTask.FromResult(true);
                },
            });
        }));
    }

    /// <summary>Creates a request whose spans are in the same trace, each one with its own resource and scope messages.</summary>
    private static ExportTraceServiceRequest CreateGroupedTraceRequest(params (string Resource, string ResourceSchemaUrl, string Scope, string ScopeSchemaUrl, string Name, bool IsRoot)[] spans)
    {
        var payload = new ExportTraceServiceRequest();
        foreach (var span in spans)
        {
            payload.ResourceSpans.Add(new ResourceSpans
            {
                Resource = new() { Attributes = { new KeyValue { Key = "service.name", Value = new AnyValue { StringValue = span.Resource } } } },
                SchemaUrl = span.ResourceSchemaUrl,
                ScopeSpans =
                {
                    new ScopeSpans
                    {
                        Scope = new() { Name = span.Scope },
                        SchemaUrl = span.ScopeSchemaUrl,
                        Spans =
                        {
                            new global::OpenTelemetry.Proto.Trace.V1.Span
                            {
                                TraceId = ByteString.CopyFrom(Convert.FromHexString("00000000000000000000000000000222")),
                                ParentSpanId = span.IsRoot ? ByteString.Empty : ByteString.CopyFrom(Convert.FromHexString("0000000000000222")),
                                Name = span.Name,
                            },
                        },
                    },
                },
            });
        }

        return payload;
    }

    /// <summary>Returns a line for each scope of the dispatched requests: <c>resource|schema|scope|schema|spans</c>.</summary>
    private static string[] GetDispatchedGroups(InMemoryOpenTelemetryHandler receiver)
    {
        return receiver.Traces
            .Cast<OpenTelemetryTracesItem>()
            .SelectMany(static item => item.Request.ResourceSpans)
            .SelectMany(static resourceSpans => resourceSpans.ScopeSpans.Select(scopeSpans => string.Join('|',
                resourceSpans.Resource.Attributes.SingleOrDefault()?.Value.StringValue,
                resourceSpans.SchemaUrl,
                scopeSpans.Scope.Name,
                scopeSpans.SchemaUrl,
                string.Join(',', scopeSpans.Spans.Select(static span => span.Name)))))
            .ToArray();
    }

    private static ExportTraceServiceRequest CreateLargeTraceRequest()
    {
        return CreateTraceRequest(
            "00000000000000000000000000000333",
            [.. Enumerable.Range(1, 2000).Select(static i => (i.ToString("X16", CultureInfo.InvariantCulture), (string?)null, $"span-{i}"))]);
    }

    private static List<global::OpenTelemetry.Proto.Trace.V1.Span> GetTraceSpans(InMemoryOpenTelemetryHandler receiver)
    {
        return receiver.Traces
            .Cast<OpenTelemetryTracesItem>()
            .SelectMany(static item => item.Request.ResourceSpans)
            .SelectMany(static resourceSpans => resourceSpans.ScopeSpans)
            .SelectMany(static scopeSpans => scopeSpans.Spans)
            .ToList();
    }

    /// <summary>A stream that cannot seek and returns at most <paramref name="chunkSize"/> bytes per read, like the body of a request.</summary>
    private sealed class ChunkedReadStream(byte[] data, int chunkSize, Exception? exceptionAtEnd = null) : Stream
    {
        private int _position;

        /// <summary>The length of the buffer of the first read.</summary>
        public int? FirstRequestedLength { get; private set; }

        /// <summary>The length of the buffer of the last read.</summary>
        public int LastRequestedLength { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            FirstRequestedLength ??= buffer.Length;
            LastRequestedLength = buffer.Length;
            var count = Math.Min(Math.Min(chunkSize, buffer.Length), data.Length - _position);
            if (count is 0 && exceptionAtEnd is not null)
                throw exceptionAtEnd;

            data.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            cancellationToken.ThrowIfCancellationRequested();
            return Read(buffer.Span);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class DenyLogsSampler : OpenTelemetrySampler
    {
        public override ValueTask<bool> ShouldSampleLogsAsync(OpenTelemetryHandlerContext context, ExportLogsServiceRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(false);
        }
    }

    private sealed class DenyTracesSampler : OpenTelemetrySampler
    {
        public override ValueTask<bool> ShouldSampleTracesAsync(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(false);
        }
    }

    #region OpenTelemetryCollector_KeepOnlyNonEmptyRequestsSampler
    public sealed class KeepOnlyNonEmptyRequestsSampler : OpenTelemetrySampler
    {
        public override ValueTask<bool> ShouldSampleLogsAsync(OpenTelemetryHandlerContext context, ExportLogsServiceRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult(request.ResourceLogs.Count > 0);

        public override ValueTask<bool> ShouldSampleTracesAsync(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult(request.ResourceSpans.Count > 0);

        public override ValueTask<bool> ShouldSampleMetricsAsync(OpenTelemetryHandlerContext context, ExportMetricsServiceRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult(request.ResourceMetrics.Count > 0);
    }
    #endregion

    #region OpenTelemetryCollector_DropOversizedLogsHandler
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
    #endregion

    #region OpenTelemetryCollector_SpanNameCollector
    public sealed class SpanNameCollector : OpenTelemetryHandler
    {
        public ConcurrentQueue<string> SpanNames { get; } = new();

        public override ValueTask HandleTracesAsync(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken)
        {
            foreach (var span in request.ResourceSpans.SelectMany(r => r.ScopeSpans).SelectMany(s => s.Spans))
            {
                SpanNames.Enqueue(span.Name);
            }

            return ValueTask.CompletedTask;
        }

        public override ValueTask HandleLogsAsync(OpenTelemetryHandlerContext context, ExportLogsServiceRequest request, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;

        public override ValueTask HandleMetricsAsync(OpenTelemetryHandlerContext context, ExportMetricsServiceRequest request, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }
    #endregion

    private sealed class MyReceiver : OpenTelemetryHandler
    {
        public int ReceivedLogsCount { get; private set; }

        public override ValueTask HandleLogsAsync(OpenTelemetryHandlerContext context, ExportLogsServiceRequest request, CancellationToken cancellationToken)
        {
            ReceivedLogsCount++;
            return ValueTask.CompletedTask;
        }

        public override ValueTask HandleTracesAsync(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public override ValueTask HandleMetricsAsync(OpenTelemetryHandlerContext context, ExportMetricsServiceRequest request, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class TestReceiver : OpenTelemetryHandler
    {
        public int ReceivedLogsCount { get; private set; }

        public override ValueTask HandleLogsAsync(OpenTelemetryHandlerContext context, ExportLogsServiceRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReceivedLogsCount++;
            return ValueTask.CompletedTask;
        }

        public override ValueTask HandleTracesAsync(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }

        public override ValueTask HandleMetricsAsync(OpenTelemetryHandlerContext context, ExportMetricsServiceRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RejectingHandler : OpenTelemetryHandler
    {
        public override ValueTask HandleLogsAsync(OpenTelemetryHandlerContext context, ExportLogsServiceRequest request, CancellationToken cancellationToken)
        {
            context.PartialSuccess.Reject(2, "rejected");
            return ValueTask.CompletedTask;
        }

        public override ValueTask HandleTracesAsync(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken)
        {
            context.PartialSuccess.Reject(2, "rejected");
            return ValueTask.CompletedTask;
        }

        public override ValueTask HandleMetricsAsync(OpenTelemetryHandlerContext context, ExportMetricsServiceRequest request, CancellationToken cancellationToken)
        {
            context.PartialSuccess.Reject(2, "rejected");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CancellationRecordingHandler : OpenTelemetryHandler
    {
        public int TracesCallCount { get; private set; }

        public bool? LastTracesTokenCanBeCanceled { get; private set; }

        public override ValueTask HandleLogsAsync(OpenTelemetryHandlerContext context, ExportLogsServiceRequest request, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public override ValueTask HandleTracesAsync(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken)
        {
            TracesCallCount++;
            LastTracesTokenCanBeCanceled = cancellationToken.CanBeCanceled;
            return ValueTask.CompletedTask;
        }

        public override ValueTask HandleMetricsAsync(OpenTelemetryHandlerContext context, ExportMetricsServiceRequest request, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class ThrowingTracesHandler(string failingSpanNamePrefix) : OpenTelemetryHandler
    {
        private readonly string _failingSpanNamePrefix = failingSpanNamePrefix;

        public override ValueTask HandleLogsAsync(OpenTelemetryHandlerContext context, ExportLogsServiceRequest request, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public override ValueTask HandleTracesAsync(OpenTelemetryHandlerContext context, ExportTraceServiceRequest request, CancellationToken cancellationToken)
        {
            var throws = request.ResourceSpans
                .SelectMany(static resourceSpans => resourceSpans.ScopeSpans)
                .SelectMany(static scopeSpans => scopeSpans.Spans)
                .Any(span => span.Name.StartsWith(_failingSpanNamePrefix, StringComparison.Ordinal));

            return throws ? throw new InvalidOperationException("The handler cannot store this trace") : ValueTask.CompletedTask;
        }

        public override ValueTask HandleMetricsAsync(OpenTelemetryHandlerContext context, ExportMetricsServiceRequest request, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class TestApplication(WebApplication app, HttpClient httpClient, GrpcChannel grpcChannel, InMemoryOpenTelemetryHandler receiver) : IAsyncDisposable
    {
        public WebApplication App { get; } = app;

        public HttpClient HttpClient { get; } = httpClient;

        public GrpcChannel GrpcChannel { get; } = grpcChannel;

        public InMemoryOpenTelemetryHandler Receiver { get; } = receiver;

        public static async Task<TestApplication> CreateAsync(InMemoryOpenTelemetryHandlerOptions? options = null, Action<IServiceCollection>? configureServices = null, Action<WebApplication>? configureApp = null, bool mapEndpoints = true)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();

            builder.Services.AddInMemoryOpenTelemetryReceiver(options);

            configureServices?.Invoke(builder.Services);

            var app = builder.Build();
            configureApp?.Invoke(app);
            if (mapEndpoints)
            {
                app.MapOpenTelemetryReceiverEndpoints();
            }

            await app.StartAsync(XunitCancellationToken);

            var receiver = app.Services.GetRequiredService<InMemoryOpenTelemetryHandler>();
            var httpClient = app.GetTestClient();
            var grpcChannel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
            {
                HttpHandler = app.GetTestServer().CreateHandler(),
            });

            return new TestApplication(app, httpClient, grpcChannel, receiver);
        }

        public async ValueTask DisposeAsync()
        {
            GrpcChannel.Dispose();
            HttpClient.Dispose();
            await App.DisposeAsync();
        }
    }
}
