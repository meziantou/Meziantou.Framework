using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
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

        var server = await processor.WaitForServerActivity(httpClient.BaseAddress, "/items/42");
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

        var server = await processor.WaitForServerActivity(httpClient.BaseAddress, "/fail");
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

        await processor.WaitForServerActivity(httpClient.BaseAddress, "/last");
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

        var server = await processor.WaitForServerActivity(httpClient.BaseAddress, "/custom");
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

    [Fact]
    public async Task MapMeziantouDefaultEndpoints_NotCalled_ThrowsWhenTheApplicationStarts()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.Services.AddSingleton<IStartupFilter>(new NoopStartupFilter());
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapGet("/", () => "test");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(XunitCancellationToken));
        Assert.Contains(nameof(MeziantouServiceDefaults.MapMeziantouDefaultEndpoints), exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Authentication_RedirectsToHttpsBeforeTheChallenge(bool explicitCalls)
    {
        var builder = CreateAuthenticatedApplicationBuilder();
        builder.Services.AddHttpsRedirection(options => options.HttpsPort = 443);

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        if (explicitCalls)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }

        app.MapGet("/", () => "secret").RequireAuthorization();
        using var httpClient = await StartAsync(app);

        using var response = await httpClient.GetAsync("/", XunitCancellationToken);
        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal("https", response.Headers.Location?.Scheme);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("X-Forwarded-Proto", "https");
        using var challengeResponse = await httpClient.SendAsync(request, XunitCancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, challengeResponse.StatusCode);
        Assert.True(challengeResponse.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Authentication_SeesTheForwardedValues(bool explicitCalls)
    {
        var builder = CreateAuthenticatedApplicationBuilder();

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        if (explicitCalls)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }

        app.MapGet("/", (HttpContext context) => context.User.FindFirstValue("origin")).RequireAuthorization();
        using var httpClient = await StartAsync(app);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Authorization = new AuthenticationHeaderValue("Test", "alice");
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "public.example.com");
        request.Headers.Add("X-Forwarded-For", "203.0.113.42");
        using var response = await httpClient.SendAsync(request, XunitCancellationToken);
        Assert.Equal("https://public.example.com 203.0.113.42", await response.Content.ReadAsStringAsync(XunitCancellationToken));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Antiforgery_AcceptsTheTokenOfAnAuthenticatedUser(bool explicitRouting, bool explicitAuthentication)
    {
        var builder = CreateAuthenticatedApplicationBuilder();

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        if (explicitRouting)
        {
            app.UseRouting();
        }

        if (explicitAuthentication)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }

        app.MapGet("/token", (HttpContext context, IAntiforgery antiforgery) => antiforgery.GetAndStoreTokens(context).RequestToken).RequireAuthorization();
        app.MapPost("/form", ([FromForm] string name) => "ok " + name).RequireAuthorization();
        using var httpClient = await StartAsync(app);

        using var aliceToken = await SendAsync("alice", HttpMethod.Get, "/token", form: null);
        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["name"] = "value",
            ["__RequestVerificationToken"] = await aliceToken.Content.ReadAsStringAsync(XunitCancellationToken),
        };

        using var response = await SendAsync("alice", HttpMethod.Post, "/form", form);
        Assert.Equal("ok value", await response.Content.ReadAsStringAsync(XunitCancellationToken));

        using var otherUserResponse = await SendAsync("bob", HttpMethod.Post, "/form", form);
        Assert.Equal(HttpStatusCode.BadRequest, otherUserResponse.StatusCode);

        form.Remove("__RequestVerificationToken");
        using var missingTokenResponse = await SendAsync("alice", HttpMethod.Post, "/form", form);
        Assert.Equal(HttpStatusCode.BadRequest, missingTokenResponse.StatusCode);

        async Task<HttpResponseMessage> SendAsync(string user, HttpMethod method, string url, Dictionary<string, string>? form)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Test", user);
            request.Content = form is null ? null : new FormUrlEncodedContent(form);
            return await httpClient.SendAsync(request, XunitCancellationToken);
        }
    }

    [Fact]
    public async Task Authentication_ExplicitCallsKeepTheirPosition()
    {
        var builder = CreateAuthenticatedApplicationBuilder();
        builder.Services.AddCors();

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.UseCors(policy => policy.WithOrigins("https://example.com").WithMethods("PUT"));
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapPut("/", () => "secret").RequireAuthorization();
        using var httpClient = await StartAsync(app);

        // An authorization that runs before UseCors rejects the preflight requests, which have no credentials
        using var request = new HttpRequestMessage(HttpMethod.Options, "/");
        request.Headers.Add("Origin", "https://example.com");
        request.Headers.Add("Access-Control-Request-Method", "PUT");
        using var response = await httpClient.SendAsync(request, XunitCancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("https://example.com", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    [Theory]
    [InlineData("MyApp", "MyApp")]
    [InlineData("My.App_1", "My.App_1")]
    [InlineData("-My-App-", "-My-App-")]
    [InlineData("My App", "My-App")]
    [InlineData("Société", "Soci-t")]
    [InlineData("App (test)", "App-test")]
    [InlineData("アプリ", null)]
    public async Task HttpClient_UserAgent(string applicationName, string? expectedName)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = applicationName });
        builder.UseMeziantouConventions();

        await using var app = builder.Build();
        using var httpClient = app.Services.GetRequiredService<IHttpClientFactory>().CreateClient();

        // The entry assembly is the test project, whose version is not the one of the library
        var version = System.Reflection.Assembly.GetEntryAssembly()!.GetName().Version;
        Assert.Equal(expectedName is null ? "" : $"{expectedName}/{version}", httpClient.DefaultRequestHeaders.UserAgent.ToString());
    }

    [Fact]
    public void UserAgent_ReplacesTheCharactersThatAreNotValidInAToken()
    {
        for (var c = 0; c <= char.MaxValue; c++)
        {
            var name = "a" + (char)c + "b";
            var product = UserAgent.Create(name, version: null);
            Assert.NotNull(product?.Product);
            Assert.Equal(ProductHeaderValue.TryParse(name, out var parsed) && parsed.Version is null ? name : "a-b", product.Product.Name);
        }
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 1)]
    [InlineData(false, false, 3)]
    public async Task OpenApi_CachesTheDocument(bool cacheEnabled, bool applicationUsesOutputCache, int expectedCount)
    {
        var count = 0;
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions(options =>
        {
            options.OpenApi.CacheEnabled = cacheEnabled;
            options.OpenApi.ConfigureOpenApi = openApi => openApi.AddDocumentTransformer((_, _, _) =>
            {
                Interlocked.Increment(ref count);
                return Task.CompletedTask;
            });
        });
        if (applicationUsesOutputCache)
        {
            builder.Services.AddOutputCache();
        }

        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        if (applicationUsesOutputCache)
        {
            app.UseOutputCache();
        }

        var endpointCount = 0;
        app.MapGet("/other", () => ++endpointCount).CacheOutput();
        using var httpClient = await StartAsync(app);

        foreach (var url in new[] { "/openapi/v1.json", "/openapi/v1.json", "/openapi/v1.json?a=b" })
        {
            Assert.Contains("\"/other\"", await httpClient.GetStringAsync(url, XunitCancellationToken));
        }

        Assert.Equal(expectedCount, count);

        // The conventions do not turn on the cache of the endpoints of the application
        await httpClient.GetStringAsync("/other", XunitCancellationToken);
        await httpClient.GetStringAsync("/other", XunitCancellationToken);
        Assert.Equal(applicationUsesOutputCache ? 1 : 2, endpointCount);
    }

    [Fact]
    public async Task OpenApi_CachesADocumentForEachHost()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/", () => "test");
        using var httpClient = await StartAsync(app);

        foreach (var host in new[] { "a.example.com", "b.example.com" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/openapi/v1.json");
            request.Headers.Add("X-Forwarded-Host", host);
            using var response = await httpClient.SendAsync(request, XunitCancellationToken);
            Assert.Contains($"http://{host}", await response.Content.ReadAsStringAsync(XunitCancellationToken));
        }
    }

    [Fact]
    public void UseMeziantouConventions_CalledTwice_Throws()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();

        var exception = Assert.Throws<InvalidOperationException>(() => builder.UseMeziantouConventions());
        Assert.Contains(nameof(MeziantouServiceDefaults.TryUseMeziantouConventions), exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HealthChecks_ApplicationCanAddItsOwnSelfCheck(bool registerBeforeTheConventions)
    {
        var builder = WebApplication.CreateBuilder();
        if (registerBeforeTheConventions)
        {
            builder.Services.AddHealthChecks().AddCheck("self", () => HealthCheckResult.Degraded(), ["live"]);
        }

        builder.UseMeziantouConventions();
        if (!registerBeforeTheConventions)
        {
            builder.Services.AddHealthChecks().AddCheck("self", () => HealthCheckResult.Degraded(), ["live"]);
        }

        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        using var httpClient = await StartAsync(app);
        Assert.Equal("Degraded", await httpClient.GetStringAsync("/health", XunitCancellationToken));
        Assert.Equal("Degraded", await httpClient.GetStringAsync("/alive", XunitCancellationToken));
    }

    [Fact]
    public async Task HealthChecks_HealthRunsTheLiveChecks()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.Services.AddHealthChecks().AddCheck("custom", () => HealthCheckResult.Degraded(), ["live"]);
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        using var httpClient = await StartAsync(app);
        Assert.Equal("Degraded", await httpClient.GetStringAsync("/health", XunitCancellationToken));
        Assert.Equal("Degraded", await httpClient.GetStringAsync("/alive", XunitCancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DefaultEndpoints_EndpointsOfTheApplicationWin(bool mapBeforeTheDefaultEndpoints)
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.Services.AddOpenApi();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        if (mapBeforeTheDefaultEndpoints)
        {
            MapEndpoints();
        }

        app.MapMeziantouDefaultEndpoints();
        if (!mapBeforeTheDefaultEndpoints)
        {
            MapEndpoints();
        }

        using var httpClient = await StartAsync(app);
        Assert.Equal("custom health", await httpClient.GetStringAsync("/health", XunitCancellationToken));
        Assert.Equal("custom alive", await httpClient.GetStringAsync("/alive", XunitCancellationToken));
        Assert.Contains("\"openapi\"", await httpClient.GetStringAsync("/openapi/v1.json", XunitCancellationToken));

        void MapEndpoints()
        {
            // Without HTTP methods, as MapHealthChecks
            app.Map("/health", () => "custom health");
            app.MapGet("/alive", () => "custom alive");
            app.MapOpenApi();
        }
    }

    [Fact]
    public async Task DefaultEndpoints_LessSpecificRoutesOfTheApplicationDoNotHideThem()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/{slug}", (string slug) => "page " + slug);
        app.MapPost("/health", () => "post");
        app.MapFallback(() => "fallback");
        using var httpClient = await StartAsync(app);

        Assert.Equal("page test", await httpClient.GetStringAsync("/test", XunitCancellationToken));
        Assert.Equal("Healthy", await httpClient.GetStringAsync("/health", XunitCancellationToken));
        Assert.Equal("Healthy", await httpClient.GetStringAsync("/alive", XunitCancellationToken));
        Assert.Contains("\"openapi\"", await httpClient.GetStringAsync("/openapi/v1.json", XunitCancellationToken));
    }

    [Fact]
    public async Task OtlpExporter_ApplicationCallsUseOtlpExporterBefore()
    {
        var builder = CreateOtlpApplicationBuilder();
        builder.Services.AddOpenTelemetry().UseOtlpExporter();
        builder.UseMeziantouConventions();

        await using var app = builder.Build();
        Assert.NotNull(app.Services.GetRequiredService<TracerProvider>());
        Assert.NotNull(app.Services.GetRequiredService<MeterProvider>());
    }

    [Fact]
    public async Task OtlpExporter_ApplicationCallsUseOtlpExporterAfter()
    {
        var builder = CreateOtlpApplicationBuilder();
        builder.UseMeziantouConventions(options => options.OpenTelemetry.UseOtlpExporter = false);
        builder.Services.AddOpenTelemetry().UseOtlpExporter();

        await using var app = builder.Build();
        Assert.NotNull(app.Services.GetRequiredService<TracerProvider>());
        Assert.NotNull(app.Services.GetRequiredService<MeterProvider>());
    }

    [Fact]
    public async Task OtlpExporter_ApplicationCallsUseOtlpExporterAfterWithoutTheOption_ThrowsAnExplicitException()
    {
        var builder = CreateOtlpApplicationBuilder();
        builder.UseMeziantouConventions();
        builder.Services.AddOpenTelemetry().UseOtlpExporter();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var app = builder.Build();
            app.MapMeziantouDefaultEndpoints();
            await app.StartAsync(XunitCancellationToken);
        });
        Assert.Contains("OpenTelemetry.UseOtlpExporter", exception.Message);
    }

    [Fact]
    public async Task OtlpExporter_IsAddedByTheConventions()
    {
        var builder = CreateOtlpApplicationBuilder();
        builder.UseMeziantouConventions();
        Assert.Single(builder.Services, service => service.ServiceType.Name is "UseOtlpExporterRegistration");

        await using var app = builder.Build();
        Assert.NotNull(app.Services.GetRequiredService<TracerProvider>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JsonOptions_OptionsOfTheApplicationWin(bool configureBeforeTheConventions)
    {
        var builder = WebApplication.CreateBuilder();
        if (configureBeforeTheConventions)
        {
            Configure();
        }

        builder.UseMeziantouConventions();
        if (!configureBeforeTheConventions)
        {
            Configure();
        }

        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapControllers();
        app.MapGet("/", () => CreatePayload());
        using var httpClient = await StartAsync(app);

        const string Expected = """{"SampleEnum":"Value1","SampleText":"test-value","Values":{"myKey":"my-value"},"NullableValue":null}""";
        Assert.Equal(Expected, await httpClient.GetStringAsync("/", XunitCancellationToken));
        Assert.Equal(Expected, await httpClient.GetStringAsync("/json-tests/payload", XunitCancellationToken));

        void Configure()
        {
            builder.Services.ConfigureHttpJsonOptions(options => ConfigureSerializer(options.SerializerOptions));
            builder.Services.AddControllers().AddJsonOptions(options => ConfigureSerializer(options.JsonSerializerOptions));
        }

        static void ConfigureSerializer(JsonSerializerOptions options)
        {
            options.PropertyNamingPolicy = null;
            options.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
            options.Converters.Add(new JsonStringEnumConverter());
        }
    }

    [Fact]
    public async Task JsonOptions_ConfigureJsonOptionsCanRemoveTheConverter()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions(options => options.ConfigureJsonOptions = json => json.Converters.Clear());

        await using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        Assert.Equal("1", JsonSerializer.Serialize(Sample.Value2, options));
    }

    [Theory]
    [InlineData(null, "service.name=from-env,service.version=9.9.9,service.instance.id=pod-1", "from-env", "9.9.9", "pod-1")]
    [InlineData("from-name", "service.name=from-env", "from-name", null, null)]
    [InlineData(" ", null, "MyApp", null, null)]
    [InlineData(null, null, "MyApp", null, null)]
    public async Task OpenTelemetry_UsesTheStandardResourceVariables(string? serviceName, string? resourceAttributes, string expectedName, string? expectedVersion, string? expectedInstanceId)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "MyApp" });

        // OpenTelemetry reads the variables from the configuration, which contains the environment variables
        builder.Configuration["OTEL_SERVICE_NAME"] = serviceName;
        builder.Configuration["OTEL_RESOURCE_ATTRIBUTES"] = resourceAttributes;
        builder.UseMeziantouConventions();

        await using var app = builder.Build();
        var attributes = app.Services.GetRequiredService<TracerProvider>().GetResource().Attributes.ToDictionary(attribute => attribute.Key, attribute => attribute.Value, StringComparer.Ordinal);
        Assert.Equal(expectedName, attributes["service.name"]);
        Assert.Equal(expectedVersion ?? System.Reflection.Assembly.GetEntryAssembly()!.GetName().Version!.ToString(), attributes["service.version"]);
        if (expectedInstanceId is not null)
        {
            Assert.Equal(expectedInstanceId, attributes["service.instance.id"]);
        }
        else
        {
            Assert.True(Guid.TryParse((string)attributes["service.instance.id"], out _));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExceptionHandler_WithoutErrorPage_ReturnsProblemDetails(bool requireAuthenticatedUsers)
    {
        var builder = CreateAuthenticatedApplicationBuilder();
        if (requireAuthenticatedUsers)
        {
            builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        }

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/fail", string () => throw new InvalidOperationException("the message")).AllowAnonymous();
        app.MapGet("/bad", string () => throw new BadHttpRequestException("the message", StatusCodes.Status413PayloadTooLarge)).AllowAnonymous();
        using var httpClient = await StartAsync(app);

#if NET11_0_OR_GREATER
        const int BadRequestStatusCode = 413;
#else
        const int BadRequestStatusCode = 500; // The exception handler ignores the status code of BadHttpRequestException
#endif
        foreach (var (path, statusCode) in new[] { ("/fail", 500), ("/bad", BadRequestStatusCode) })
        {
            using var response = await httpClient.GetAsync(path, XunitCancellationToken);
            Assert.Equal(statusCode, (int)response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

            var body = await response.Content.ReadAsStringAsync(XunitCancellationToken);
            Assert.Equal(statusCode, JsonDocument.Parse(body).RootElement.GetProperty("status").GetInt32());
            Assert.DoesNotContain("the message", body);
        }
    }

    [Theory]
    [InlineData(false)]
#if NET11_0_OR_GREATER
    // On .NET 10, AddValidation makes the route handlers return an empty response when the status code is already an error
    [InlineData(true)]
#endif
    public async Task ExceptionHandler_WithErrorPage_RendersThePage(bool useEndpoint)
    {
        var builder = CreateAuthenticatedApplicationBuilder();

        await using var app = builder.Build();
        app.MapMeziantouDefaultEndpoints();
        app.MapGet("/fail", string () => throw new InvalidOperationException("the message"));
                if (useEndpoint)
        {
            app.MapGet("/Error", WriteErrorPage);
        }
        else
        {
            app.Map("/Error", branch => branch.Run(WriteErrorPage));
        }

        using var httpClient = await StartAsync(app);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/fail");
        request.Headers.Authorization = new AuthenticationHeaderValue("Test", "alice");
        using var response = await httpClient.SendAsync(request, XunitCancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("error page alice", await response.Content.ReadAsStringAsync(XunitCancellationToken));

        using var notFoundResponse = await httpClient.GetAsync("/not-found", XunitCancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, notFoundResponse.StatusCode);
        Assert.Empty(await notFoundResponse.Content.ReadAsStringAsync(XunitCancellationToken));

        static Task WriteErrorPage(HttpContext context) => context.Response.WriteAsync("error page " + context.User.Identity?.Name);
    }

    private static WebApplicationBuilder CreateAuthenticatedApplicationBuilder()
    {
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", configureOptions: null);
        builder.Services.AddAuthorization();
        return builder;
    }

    private static WebApplicationBuilder CreateOtlpApplicationBuilder()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.1:1";
        builder.Configuration["OTEL_EXPORTER_OTLP_TIMEOUT"] = "1";
        return builder;
    }

    private static async Task<HttpClient> StartAsync(WebApplication app)
    {
        await app.StartAsync(XunitCancellationToken);
#pragma warning disable CA2000 // The client disposes the handler
        return new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: true) { BaseAddress = new Uri(GetServerAddress(app)) };
#pragma warning restore CA2000
    }

    // Authenticates the user named in the Authorization header, and keeps what the handler sees of the request
    private sealed class TestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header) || header.Parameter is null)
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.Name, header.Parameter),
                    new Claim(ClaimTypes.NameIdentifier, header.Parameter),
                    new Claim("origin", $"{Request.Scheme}://{Request.Host} {Context.Connection.RemoteIpAddress}"),
                ], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private sealed class NoopStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => next;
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

        // The server span ends after the client received the response. The listeners are process-wide, so the processor also
        // gets the requests of the tests that run in parallel: the port identifies the application
        public async Task<Activity> WaitForServerActivity(Uri address, string path)
        {
            while (true)
            {
                var activity = Activities.FirstOrDefault(activity => activity.Kind is ActivityKind.Server && path.Equals(activity.GetTagItem("url.path")) && address.Port.Equals(activity.GetTagItem("server.port")));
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
