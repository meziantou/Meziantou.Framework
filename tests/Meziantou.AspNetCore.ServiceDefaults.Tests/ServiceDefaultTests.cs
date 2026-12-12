using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Meziantou.AspNetCore.ServiceDefaults.Tests;

public sealed class ServiceDefaultTests
{
    [Fact]
    public void ReadmeExample_TryPattern()
    {
        var builder = WebApplication.CreateBuilder();

        #region ServiceDefaults_TryPattern
        builder.UseMeziantouConventions();
        builder.TryUseMeziantouConventions(); // Will not register again
        #endregion

        Assert.Single(builder.Services, service => service.ServiceType == typeof(MeziantouServiceDefaultsOptions));
    }

    [Fact]
    public async Task Documentation_ConfigureOptions()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        #region ServiceDefaults_ConfigureOptions
        builder.UseMeziantouConventions(options =>
        {
            options.OpenApi.RoutePattern = "/swagger/{documentName}.json";
            options.Https.HstsEnabled = false;
            options.AntiForgery.Enabled = false;
            options.ForwardedHeaders.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ConfigureJsonOptions = json => json.WriteIndented = true;
            options.OpenTelemetry.ConfigureTracing = tracing => tracing.AddSource("MyCompany.*");
        });
        #endregion

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/", () => TypedResults.Ok(new { Sample = Sample.Value1 }));
        _ = app.RunAsync();

        var address = GetServerAddress(app);
        using var httpClient = new HttpClient() { BaseAddress = new Uri(address) };

        using var openApiResponse = await httpClient.GetAsync("/swagger/v1.json", XunitCancellationToken);
        Assert.Equal(HttpStatusCode.OK, openApiResponse.StatusCode);

        using var defaultOpenApiResponse = await httpClient.GetAsync("/openapi/v1.json", XunitCancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, defaultOpenApiResponse.StatusCode);

        Assert.Equal("{\n  \"sample\": \"value1\"\n}", (await httpClient.GetStringAsync("/", XunitCancellationToken)).ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Documentation_JsonConventions()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));
        builder.UseMeziantouConventions();

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();

        #region ServiceDefaults_JsonConventions
        app.MapGet("/schedule", () => new
        {
            Day = DayOfWeek.Monday,
            Comment = (string?)null,
            SlotsPerRoom = new Dictionary<string, int>(StringComparer.Ordinal) { ["MeetingRoom"] = 3 },
        });
        #endregion

        _ = app.RunAsync();

        var address = GetServerAddress(app);
        using var httpClient = new HttpClient() { BaseAddress = new Uri(address) };

        #region ServiceDefaults_JsonConventionsOutput
        var json = await httpClient.GetStringAsync("/schedule");
        Assert.Equal("""{"day":"monday","slotsPerRoom":{"meetingRoom":3}}""", json);
        #endregion
    }

    [Fact]
    public async Task HasDefaultHealthChecks()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/", () => TypedResults.Ok(new { Sample = Sample.Value1 }));
        var t = app.RunAsync();

        var address = GetServerAddress(app);
        using var httpClient = new HttpClient() { BaseAddress = new Uri(address) };
        Assert.Equal("Healthy", await httpClient.GetStringAsync("health", XunitCancellationToken));
        Assert.Equal("Healthy", await httpClient.GetStringAsync("alive", XunitCancellationToken));

        Assert.Equal("""{"sample":"value1"}""", await httpClient.GetStringAsync("/"));
    }

    [Fact]
    public async Task JsonOptions_AreAppliedToMinimalApis()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/", () => TypedResults.Ok(new JsonPayload
        {
            SampleEnum = Sample.Value1,
            SampleText = "test-value",
            Values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["MyKey"] = "my-value",
            },
            NullableValue = null,
        }));
        _ = app.RunAsync();

        var address = GetServerAddress(app);
        using var httpClient = new HttpClient() { BaseAddress = new Uri(address) };

        Assert.Equal("""{"sampleEnum":"value1","sampleText":"test-value","values":{"myKey":"my-value"}}""", await httpClient.GetStringAsync("/"));
    }

    [Fact]
    public async Task JsonOptions_AreAppliedToControllers()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.Services.AddControllers();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapControllers();
        _ = app.RunAsync();

        var address = GetServerAddress(app);
        using var httpClient = new HttpClient() { BaseAddress = new Uri(address) };

        Assert.Equal("""{"sampleEnum":"value1","sampleText":"test-value","values":{"myKey":"my-value"}}""", await httpClient.GetStringAsync("/json-tests/payload"));
    }

    [Fact]
    public async Task CanCallTryUseMeziantouConventionsMultipleTimes()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.TryUseMeziantouConventions();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/", () => TypedResults.Ok(new { Sample = Sample.Value1 }));
        _ = app.RunAsync();

        var address = GetServerAddress(app);
        using var httpClient = new HttpClient() { BaseAddress = new Uri(address) };
        Assert.Equal("Healthy", await httpClient.GetStringAsync("health", XunitCancellationToken));
        Assert.Equal("Healthy", await httpClient.GetStringAsync("alive", XunitCancellationToken));

        Assert.Equal("""{"sample":"value1"}""", await httpClient.GetStringAsync("/"));
    }

    [Fact]
    public void ValidateContainerOnStartup_MissingServices()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.Services.AddTransient<FooService>();

        Assert.Throws<AggregateException>(() => builder.Build());
    }

    [Fact]
    public void ValidateContainerOnStartup_InvalidLifeCycle()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.Services.AddSingleton<FooService>();
        builder.Services.AddScoped<BarService>();

        Assert.Throws<AggregateException>(() => builder.Build());
    }

    [Fact]
    public async Task CachingMiddleware_AddsNoCacheHeadersWhenNotSet()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/test", () => TypedResults.Ok(new { Value = "test" }));
        _ = app.RunAsync();

        var address = GetServerAddress(app);
        using var httpClient = new HttpClient() { BaseAddress = new Uri(address) };
        using var response = await httpClient.GetAsync("/test", XunitCancellationToken);

        var cacheControl = response.Headers.CacheControl;
        Assert.NotNull(cacheControl);
        Assert.True(cacheControl.NoCache);
        Assert.True(cacheControl.NoStore);
        Assert.True(cacheControl.MustRevalidate);
    }

    [Fact]
    public async Task CachingMiddleware_DoesNotOverrideExplicitCacheHeaders()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/test", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "public, max-age=3600";
            return TypedResults.Ok(new { Value = "test" });
        });
        _ = app.RunAsync();

        var address = GetServerAddress(app);
        using var httpClient = new HttpClient() { BaseAddress = new Uri(address) };
        using var response = await httpClient.GetAsync("/test", XunitCancellationToken);

        var cacheControl = response.Headers.CacheControl;
        Assert.NotNull(cacheControl);
        Assert.True(cacheControl.Public);
        Assert.Equal(3600, cacheControl.MaxAge?.TotalSeconds);
        Assert.False(cacheControl.NoCache);
    }

    [Fact]
    public async Task CachingMiddleware_CanBeDisabled()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions(options =>
        {
            options.Caching.SetNoCacheWhenMissingCacheHeaders = false;
        });
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/test", () => TypedResults.Ok(new { Value = "test" }));
        _ = app.RunAsync();

        var address = GetServerAddress(app);
        using var httpClient = new HttpClient() { BaseAddress = new Uri(address) };
        using var response = await httpClient.GetAsync("/test", XunitCancellationToken);

        Assert.True(response.Headers.CacheControl is null || response.Headers.CacheControl.NoCache == false);
    }

    [Fact]
    public async Task OpenTelemetry_TracesRequests()
    {
        using var processor = new CollectingProcessor();
        await using var app = CreateTracedApplication(processor);
        app.MapGet("/items/{id}", (int id) => id);
        _ = app.RunAsync();

        using var httpClient = new HttpClient() { BaseAddress = new Uri(GetServerAddress(app)) };
        Assert.Equal("42", await httpClient.GetStringAsync("/items/42?name=value", XunitCancellationToken));

        var server = await processor.WaitForActivity(ActivityKind.Server, "/items/42");
        Assert.Equal("Microsoft.AspNetCore", server.Source.Name);
        Assert.Equal("GET /items/{id}", server.DisplayName);
        Assert.Equal("GET", server.GetTagItem("http.request.method"));
        Assert.Equal("/items/{id}", server.GetTagItem("http.route"));
        Assert.Equal(200, server.GetTagItem("http.response.status_code"));
        Assert.Equal("http", server.GetTagItem("url.scheme"));
        Assert.Equal("127.0.0.1", server.GetTagItem("server.address"));
        Assert.Equal("1.1", server.GetTagItem("network.protocol.version"));
        Assert.NotNull(server.GetTagItem("url.query"));

        var client = Assert.Single(processor.Activities, activity => activity.SpanId == server.ParentSpanId);
        Assert.Equal("System.Net.Http", client.Source.Name);
        Assert.Equal("GET", client.DisplayName);
        Assert.Equal("GET", client.GetTagItem("http.request.method"));
        Assert.Equal(200, client.GetTagItem("http.response.status_code"));
        Assert.Equal("127.0.0.1", client.GetTagItem("server.address"));
        Assert.NotNull(client.GetTagItem("url.full"));
    }

    [Fact]
    public async Task OpenTelemetry_TracesServerErrors()
    {
        using var processor = new CollectingProcessor();
        await using var app = CreateTracedApplication(processor);
        app.MapGet("/fail", () => TypedResults.StatusCode(503));
        _ = app.RunAsync();

        using var httpClient = new HttpClient() { BaseAddress = new Uri(GetServerAddress(app)) };
        using var response = await httpClient.GetAsync("/fail", XunitCancellationToken);

        var server = await processor.WaitForActivity(ActivityKind.Server, "/fail");
        Assert.Equal(ActivityStatusCode.Error, server.Status);
        Assert.Equal("503", server.GetTagItem("error.type"));
    }

    [Fact]
    public async Task OpenTelemetry_DoesNotTraceHealthEndpoints()
    {
        using var source = new ActivitySource("Meziantou.HealthCheckTests");
        using var processor = new CollectingProcessor();
        await using var app = CreateTracedApplication(processor, services => services.AddHealthChecks().AddCheck("traced", () =>
        {
            using var activity = source.StartActivity("health-check");
            return HealthCheckResult.Healthy();
        }, ["live"]));
        app.MapGet("/last", () => "last");
        _ = app.RunAsync();

        using var httpClient = new HttpClient() { BaseAddress = new Uri(GetServerAddress(app)) };
        foreach (var path in new[] { "/health", "/alive", "/HEALTH", "/last" })
        {
            await httpClient.GetStringAsync(path, XunitCancellationToken);
        }

        await processor.WaitForActivity(ActivityKind.Server, "/last");
        // Other tests can run in parallel and the listeners are process-wide, so other requests can be collected
        Assert.DoesNotContain(processor.Activities, activity => activity.Kind is ActivityKind.Server && activity.GetTagItem("url.path") is "/health" or "/alive" or "/HEALTH");
        Assert.DoesNotContain(processor.Activities, activity => activity.Source.Name == source.Name);
    }

    [Fact]
    public async Task OpenTelemetry_TracesRequestsOfCustomActivitySource()
    {
        using var source = new ActivitySource("MyCompany.CustomHostingSource");
        using var processor = new CollectingProcessor();
        await using var app = CreateTracedApplication(processor, services => services.AddSingleton(source));
        app.MapGet("/custom", () => "custom");
        _ = app.RunAsync();

        using var httpClient = new HttpClient() { BaseAddress = new Uri(GetServerAddress(app)) };
        await httpClient.GetStringAsync("/custom", XunitCancellationToken);

        var server = await processor.WaitForActivity(ActivityKind.Server, "/custom");
        Assert.Equal(source.Name, server.Source.Name);
    }

    [Theory]
    [InlineData("Microsoft.AspNetCore")]
    [InlineData("Microsoft.AspNetCore.SignalR.Server")]
    [InlineData("Microsoft.AspNetCore.Components")]
    [InlineData("Microsoft.AspNetCore.Components.Server.Circuits")]
    [InlineData("System.Net.Http")]
    public async Task OpenTelemetry_ListensToActivitySource(string name)
    {
        using var processor = new CollectingProcessor();
        await using var app = CreateTracedApplication(processor);
        _ = app.Services.GetRequiredService<TracerProvider>();

        using var source = new ActivitySource(name);
        Assert.True(source.HasListeners());
    }

    [Fact]
    public async Task OpenTelemetry_CollectsMetrics()
    {
        using var exporter = new MetricNameExporter();
        using var reader = new BaseExportingMetricReader(exporter);
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions(options => options.OpenTelemetry.ConfigureMetrics = metrics => metrics.AddReader(reader));
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/", () => "test");
        _ = app.RunAsync();

        using var httpClient = new HttpClient() { BaseAddress = new Uri(GetServerAddress(app)) };
        await httpClient.GetStringAsync("/", XunitCancellationToken);

        Assert.True(app.Services.GetRequiredService<MeterProvider>().ForceFlush());
        Assert.Contains("http.server.active_requests", exporter.Names);
        Assert.Contains("kestrel.active_connections", exporter.Names);
        Assert.Contains("aspnetcore.routing.match_attempts", exporter.Names);
        Assert.Contains("http.client.request.duration", exporter.Names);
        Assert.Contains("dotnet.gc.collections", exporter.Names);
    }

    private static WebApplication CreateTracedApplication(CollectingProcessor processor, Action<IServiceCollection>? configureServices = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions(options => options.OpenTelemetry.ConfigureTracing = tracing => tracing.AddProcessor(processor));
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));
        configureServices?.Invoke(builder.Services);

        var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        return app;
    }

    private sealed class CollectingProcessor : BaseProcessor<Activity>
    {
        public ConcurrentQueue<Activity> Activities { get; } = new();

        public override void OnEnd(Activity data)
        {
            if (data.Recorded)
            {
                Activities.Enqueue(data);
            }
        }

        // The server span ends after the client received the response
        public async Task<Activity> WaitForActivity(ActivityKind kind, string path)
        {
            while (true)
            {
                var activity = Activities.FirstOrDefault(activity => activity.Kind == kind && path.Equals(activity.GetTagItem("url.path")));
                if (activity is not null)
                    return activity;

                await Task.Delay(10, XunitCancellationToken);
            }
        }
    }

    private sealed class MetricNameExporter : BaseExporter<Metric>
    {
        public ConcurrentBag<string> Names { get; } = [];

        public override ExportResult Export(in Batch<Metric> batch)
        {
            foreach (var metric in batch)
            {
                Names.Add(metric.Name);
            }

            return ExportResult.Success;
        }
    }

    public enum Sample
    {
        Value1,
        Value2,
    }

    public sealed class JsonPayload
    {
        public required Sample SampleEnum { get; init; }
        public required string SampleText { get; init; }
        public required Dictionary<string, string> Values { get; init; }
        public string? NullableValue { get; init; }
    }

    internal static JsonPayload CreatePayload()
    {
        return new JsonPayload
        {
            SampleEnum = Sample.Value1,
            SampleText = "test-value",
            Values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["MyKey"] = "my-value",
            },
            NullableValue = null,
        };
    }

    private static string GetServerAddress(WebApplication app)
    {
        var addressesFeature = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        Assert.NotNull(addressesFeature);

        return addressesFeature.Addresses.First();
    }

    private sealed class FooService(BarService bar) { public BarService Bar { get; } = bar; }
    private sealed class BarService;
}
