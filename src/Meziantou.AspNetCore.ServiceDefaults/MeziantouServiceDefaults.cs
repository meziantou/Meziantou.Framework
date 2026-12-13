using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Meziantou.AspNetCore.ServiceDefaults;

public static class MeziantouServiceDefaults
{
    public static TBuilder TryUseMeziantouConventions<TBuilder>(this TBuilder builder, Action<MeziantouServiceDefaultsOptions>? configure = null) where TBuilder : IHostApplicationBuilder
    {
        foreach (var service in builder.Services)
        {
            if (service.ServiceType == typeof(MeziantouServiceDefaultsOptions))
                return builder;
        }

        return builder.UseMeziantouConventions(configure);
    }

    public static TBuilder UseMeziantouConventions<TBuilder>(this TBuilder builder, Action<MeziantouServiceDefaultsOptions>? configure = null) where TBuilder : IHostApplicationBuilder
    {
        var options = new MeziantouServiceDefaultsOptions();
        configure?.Invoke(options);

        if (options.ValidateDependencyContainersOnStartup)
        {
            builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions() { ValidateOnBuild = true, ValidateScopes = true }));
        }

        builder.Services.Configure<KestrelServerOptions>(options =>
        {
            options.AddServerHeader = false;
        });

        builder.Services.TryAddSingleton<IStartupFilter>(new ValidationStartupFilter());
        builder.Services.TryAddSingleton(options);
        if (options.AntiForgery.Enabled)
        {
            builder.Services.AddAntiforgery();
        }

        builder.ConfigureOpenTelemetry(options);
        builder.AddDefaultHealthChecks();

        if (options.OpenApi.Enabled)
        {
            builder.Services.AddOpenApi(options.OpenApi.ConfigureOpenApi ?? (_ => { }));
        }

        builder.Services.AddServiceDiscovery();
        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            http.AddStandardResilienceHandler();
            http.AddServiceDiscovery();
            http.ConfigureHttpClient((serviceProvider, client) =>
            {
                var hostEnvironment = serviceProvider.GetRequiredService<IHostEnvironment>();
                client.DefaultRequestHeaders.UserAgent.Add(new System.Net.Http.Headers.ProductInfoHeaderValue(hostEnvironment.ApplicationName, Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown"));
            });
        });

        builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(jsonOptions => ConfigureJsonOptions(jsonOptions.JsonSerializerOptions, options));
        builder.Services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(jsonOptions => ConfigureJsonOptions(jsonOptions.SerializerOptions, options));

        builder.Services.AddProblemDetails();
        builder.Services.AddValidation();
        return builder;
    }

    private static void ConfigureJsonOptions(JsonSerializerOptions jsonOptions, MeziantouServiceDefaultsOptions options)
    {
        jsonOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        jsonOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
        jsonOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        jsonOptions.RespectNullableAnnotations = true;
        jsonOptions.RespectRequiredConstructorParameters = true;
        jsonOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true));
        options.ConfigureJsonOptions?.Invoke(jsonOptions);
    }

    private static TBuilder ConfigureOpenTelemetry<TBuilder>(this TBuilder builder, MeziantouServiceDefaultsOptions options) where TBuilder : IHostApplicationBuilder
    {
        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
            options.OpenTelemetry.ConfigureLogging?.Invoke(logging);
        });

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(x =>
            {
                var name = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME");
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = builder.Environment.ApplicationName;
                }

                var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";
                x.AddService(name, serviceVersion: version);
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddAspNetCoreMeters()
                    .AddMeter("System.Net.Http", "System.Net.NameResolution", "System.Runtime", "Meziantou.*");

                options.OpenTelemetry.ConfigureMetrics?.Invoke(metrics);
            })
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(builder.Environment.ApplicationName)
                    .AddAspNetCoreSources()
                    .AddSource("System.Net.Http", "Meziantou.*");

                options.OpenTelemetry.ConfigureTracing?.Invoke(tracing);
            });

        var useOtlpExporter = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        if (useOtlpExporter)
        {
            builder.Services.AddOpenTelemetry().UseOtlpExporter();
        }

        return builder;
    }

#if NET11_0_OR_GREATER
    // ASP.NET Core 11 adds the OpenTelemetry attributes to the activities and the metrics,
    // so OpenTelemetry.Instrumentation.AspNetCore is not needed to collect them.
    private static MeterProviderBuilder AddAspNetCoreMeters(this MeterProviderBuilder metrics)
    {
        return metrics.AddMeter(
            "Microsoft.AspNetCore.Authentication",
            "Microsoft.AspNetCore.Authorization",
            "Microsoft.AspNetCore.Components",
            "Microsoft.AspNetCore.Components.Lifecycle",
            "Microsoft.AspNetCore.Components.Server.Circuits",
            "Microsoft.AspNetCore.Diagnostics",
            "Microsoft.AspNetCore.Hosting",
            "Microsoft.AspNetCore.Http.Connections",
            "Microsoft.AspNetCore.Identity",
            "Microsoft.AspNetCore.MemoryPool",
            "Microsoft.AspNetCore.RateLimiting",
            "Microsoft.AspNetCore.Routing",
            "Microsoft.AspNetCore.Server.Kestrel");
    }

    private static TracerProviderBuilder AddAspNetCoreSources(this TracerProviderBuilder tracing)
    {
        // ASP.NET Core creates the request activities with the ActivitySource of the service provider.
        // Its name is "Microsoft.AspNetCore", unless the application registers another one.
        if (tracing is IDeferredTracerProviderBuilder deferredBuilder)
        {
            deferredBuilder.Configure((serviceProvider, builder) =>
            {
                if (serviceProvider.GetService<ActivitySource>() is { } activitySource)
                {
                    builder.AddSource(activitySource.Name);
                }
            });
        }

        return tracing
            .AddSource(
                "Microsoft.AspNetCore",
                "Microsoft.AspNetCore.Components",
                "Microsoft.AspNetCore.Components.Server.Circuits",
                "Microsoft.AspNetCore.SignalR.Server")
            .AddProcessor<HealthEndpointsActivityFilter>();
    }
#else
    private static MeterProviderBuilder AddAspNetCoreMeters(this MeterProviderBuilder metrics)
    {
        return metrics.AddAspNetCoreInstrumentation();
    }

    private static TracerProviderBuilder AddAspNetCoreSources(this TracerProviderBuilder tracing)
    {
        return tracing.AddAspNetCoreInstrumentation(options =>
        {
            options.EnableAspNetCoreSignalRSupport = true;
            options.Filter = context => context.Request.Path != "/health" && context.Request.Path != "/alive";
        });
    }
#endif

    private static TBuilder AddDefaultHealthChecks<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);

        return builder;
    }

    public static void MapMeziantouDefaultEndpoints(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<MeziantouServiceDefaultsOptions>();
        if (options.MapCalled)
            return;

        options.MapCalled = true;

        var forwardedHeadersOptions = new ForwardedHeadersOptions
        {
            ForwardedHeaders = options.ForwardedHeaders.ForwardedHeaders,
        };

        forwardedHeadersOptions.KnownIPNetworks.Clear();
        forwardedHeadersOptions.KnownProxies.Clear();

        app.UseForwardedHeaders(forwardedHeadersOptions);

        if (options.Caching.SetNoCacheWhenMissingCacheHeaders)
        {
            app.UseMiddleware<NoCacheMiddleware>();
        }

        if (options.Https.Enabled)
        {
            app.UseHttpsRedirection();
        }

        var environment = app.Services.GetRequiredService<IWebHostEnvironment>();
        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Error", createScopeForErrors: true);

            if (options.Https.Enabled && options.Https.HstsEnabled)
            {
                app.UseHsts();
            }
        }

        if (options.AntiForgery.Enabled)
        {
            app.UseAntiforgery();
        }

        app.MapHealthChecks("/health");
        app.MapHealthChecks("/alive", new HealthCheckOptions
        {
            Predicate = r => r.Tags.Contains("live"),
        });

        if (options.StaticAssets.Enabled)
        {
            // Check if the static web assets manifest exists
            var staticAssetsManifestPath = $"{environment.ApplicationName}.staticwebassets.endpoints.json";

            staticAssetsManifestPath = !Path.IsPathRooted(staticAssetsManifestPath) ?
                Path.Combine(AppContext.BaseDirectory, staticAssetsManifestPath) :
                staticAssetsManifestPath;

            if (File.Exists(staticAssetsManifestPath))
            {
                app.MapStaticAssets();
            }
        }

        if (options.OpenApi.Enabled)
        {
            app.MapOpenApi(options.OpenApi.RoutePattern).CacheOutput();
        }
    }
}
