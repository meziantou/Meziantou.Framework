using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Meziantou.AspNetCore.ServiceDefaults;

public static class MeziantouServiceDefaults
{
    public static TBuilder TryUseMeziantouConventions<TBuilder>(this TBuilder builder, Action<MeziantouServiceDefaultsOptions>? configure = null) where TBuilder : IHostApplicationBuilder
    {
        if (HasMeziantouConventions(builder.Services))
            return builder;

        return builder.UseMeziantouConventions(configure);
    }

    private static bool HasMeziantouConventions(IServiceCollection services)
    {
        foreach (var service in services)
        {
            if (service.ServiceType == typeof(MeziantouServiceDefaultsOptions))
                return true;
        }

        return false;
    }

    public static TBuilder UseMeziantouConventions<TBuilder>(this TBuilder builder, Action<MeziantouServiceDefaultsOptions>? configure = null) where TBuilder : IHostApplicationBuilder
    {
        if (HasMeziantouConventions(builder.Services))
            throw new InvalidOperationException($"The conventions are already registered. Call {nameof(UseMeziantouConventions)} only once, or call {nameof(TryUseMeziantouConventions)} to register them only when they are not.");

        var options = new MeziantouServiceDefaultsOptions();
        configure?.Invoke(options);

        if (options.ValidateDependencyContainersOnStartup)
        {
            builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions() { ValidateOnBuild = true, ValidateScopes = true }));
        }

        ConfigureDefaults<KestrelServerOptions>(builder.Services, options =>
        {
            options.AddServerHeader = false;
        });

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, ValidationStartupFilter>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<MatcherPolicy, DefaultEndpointMatcherPolicy>());
        builder.Services.AddSingleton(options);
        if (options.AntiForgery.Enabled)
        {
            builder.Services.AddAntiforgery();
        }

        builder.ConfigureOpenTelemetry(options);
        builder.AddDefaultHealthChecks();

        if (options.OpenApi.Enabled)
        {
            builder.Services.AddOpenApi(options.OpenApi.ConfigureOpenApi ?? (_ => { }));
            if (options.OpenApi.CacheEnabled)
            {
                builder.Services.AddOutputCache();
            }
        }

        var userAgent = UserAgent.Create(builder.Environment.ApplicationName, Assembly.GetEntryAssembly()?.GetName().Version?.ToString());
        builder.Services.AddServiceDiscovery();
        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            http.AddStandardResilienceHandler();
            http.AddServiceDiscovery();
            if (userAgent is not null)
            {
                http.ConfigureHttpClient(client => client.DefaultRequestHeaders.UserAgent.Add(userAgent));
            }
        });

        builder.Services.AddJsonConventions<Microsoft.AspNetCore.Mvc.JsonOptions>(static jsonOptions => jsonOptions.JsonSerializerOptions, options);
        builder.Services.AddJsonConventions<Microsoft.AspNetCore.Http.Json.JsonOptions>(static jsonOptions => jsonOptions.SerializerOptions, options);

        builder.Services.AddProblemDetails();
        builder.Services.AddValidation();
        return builder;
    }

    // The options are configured in the order of the registrations. The defaults go first, so that the application can change
    // them wherever it configures the same options.
    private static void ConfigureDefaults<TOptions>(IServiceCollection services, Action<TOptions> configure) where TOptions : class
    {
        services.AddOptions();
        services.Insert(0, ServiceDescriptor.Singleton<IConfigureOptions<TOptions>>(new ConfigureNamedOptions<TOptions>(Options.DefaultName, configure)));
    }

    private static void AddJsonConventions<TOptions>(this IServiceCollection services, Func<TOptions, JsonSerializerOptions> getSerializerOptions, MeziantouServiceDefaultsOptions options) where TOptions : class
    {
        var enumConverter = new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true);

        ConfigureDefaults<TOptions>(services, value =>
        {
            var jsonOptions = getSerializerOptions(value);
            jsonOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            jsonOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
            jsonOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            jsonOptions.RespectNullableAnnotations = true;
            jsonOptions.RespectRequiredConstructorParameters = true;
            jsonOptions.Converters.Add(enumConverter);
        });

        if (options.ConfigureJsonOptions is { } configureJsonOptions)
        {
            services.Configure<TOptions>(value => configureJsonOptions(getSerializerOptions(value)));
        }

        // The serializer uses the first converter that handles a type, so the converters of the application go first.
        // The application may also have removed the converter.
        services.PostConfigure<TOptions>(value =>
        {
            var jsonOptions = getSerializerOptions(value);
            if (!jsonOptions.IsReadOnly && jsonOptions.Converters.Remove(enumConverter))
            {
                jsonOptions.Converters.Add(enumConverter);
            }
        });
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
                var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";
                x.AddService(builder.Environment.ApplicationName, serviceVersion: version);

                // The last value wins: OTEL_SERVICE_NAME and OTEL_RESOURCE_ATTRIBUTES replace the attributes of the application
                x.AddEnvironmentVariableDetector();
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

        var useOtlpExporter = options.OpenTelemetry.UseOtlpExporter && !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        if (useOtlpExporter && !HasOtlpExporter(builder.Services))
        {
            // The exporter supports only one call. The application can also call UseOtlpExporter after this method, and the
            // message of OpenTelemetry does not tell where the other call is. The callbacks run in the order of the registrations.
            builder.Services.ConfigureOpenTelemetryLoggerProvider((_, _) => ValidateOtlpExporter(builder.Services));
            builder.Services.AddOpenTelemetry().UseOtlpExporter();
        }

        return builder;
    }

    private static bool HasOtlpExporter(IServiceCollection services) => services.Any(IsOtlpExporterRegistration);

    // UseOtlpExporter registers an instance of this internal type at each call
    private static bool IsOtlpExporterRegistration(ServiceDescriptor service)
    {
        return service.ServiceType.Name is "UseOtlpExporterRegistration" && service.ServiceType.Assembly == typeof(OtlpExporterOptions).Assembly;
    }

    private static void ValidateOtlpExporter(IServiceCollection services)
    {
        if (services.Count(IsOtlpExporterRegistration) > 1)
            throw new InvalidOperationException($"UseOtlpExporter is called by the application and by {nameof(UseMeziantouConventions)}, which calls it when OTEL_EXPORTER_OTLP_ENDPOINT is set. Remove the call of the application, or set {nameof(MeziantouServiceDefaultsOptions.OpenTelemetry)}.{nameof(MeziantouOpenTelemetryConfiguration.UseOtlpExporter)} to false in the options of {nameof(UseMeziantouConventions)}.");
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
        builder.Services.AddHealthChecks();

        // The names of the checks must be unique, and the application can add its own "self" check after this method
        builder.Services.PostConfigure<HealthCheckServiceOptions>(options =>
        {
            const string Name = "self";
            if (!options.Registrations.Any(registration => string.Equals(registration.Name, Name, StringComparison.OrdinalIgnoreCase)))
            {
                options.Registrations.Add(new HealthCheckRegistration(Name, new SelfHealthCheck(), failureStatus: null, tags: ["live"]));
            }
        });

        return builder;
    }

    public static void MapMeziantouDefaultEndpoints(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<MeziantouServiceDefaultsOptions>();
        if (options.Pipeline is not null)
            return;

        var pipeline = new DefaultMiddlewarePipeline(app, options.AntiForgery.Enabled);
        options.Pipeline = pipeline;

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
            app.Use(WriteProblemDetailsWithoutErrorPage);

            if (options.Https.Enabled && options.Https.HstsEnabled)
            {
                app.UseHsts();
            }
        }

        pipeline.UseImplicitAuthentication();

        if (options.AntiForgery.Enabled)
        {
            app.UseAntiforgery();
        }

        DefaultEndpointMatcherPolicy.AddMetadata(app.MapHealthChecks("/health"));
        DefaultEndpointMatcherPolicy.AddMetadata(app.MapHealthChecks("/alive", new HealthCheckOptions
        {
            Predicate = r => r.Tags.Contains("live"),
        }));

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
            var openApi = app.MapOpenApi(options.OpenApi.RoutePattern);
            DefaultEndpointMatcherPolicy.AddMetadata(openApi);
            if (options.OpenApi.CacheEnabled)
            {
                CacheEndpoint(app, openApi);
            }
        }
    }

    // The middleware is only added to the endpoint, so that the conventions do not turn on the cache of the other endpoints
    private static void CacheEndpoint(WebApplication app, IEndpointConventionBuilder endpoint)
    {
        // The document contains the address of the server, so the default policy, which caches a response for each host, is
        // needed. The query string does not change the document: a client must not be able to use it to avoid the cache.
        endpoint.CacheOutput(policy => policy.SetVaryByQuery([]));
        endpoint.Add(builder =>
        {
            var handler = builder.RequestDelegate;
            if (handler is null)
                return;

            var pipeline = new ApplicationBuilder(app.Services);
            pipeline.UseOutputCache();
            pipeline.Run(handler);
            var cachedHandler = pipeline.Build();

            // A request can only go through one output cache middleware. When the application adds it, it applies the policy of the endpoint.
            builder.RequestDelegate = context => context.Features.Get<IOutputCacheFeature>() is null ? cachedHandler(context) : handler(context);
        });
    }

    // The exception handler executes the request again on the error page, which most of the APIs do not have
    private static async Task WriteProblemDetailsWithoutErrorPage(HttpContext context, RequestDelegate next)
    {
        if (context.Features.Get<IExceptionHandlerPathFeature>() is not { } exceptionFeature)
        {
            await next(context);
            return;
        }

        var statusCode = context.Response.StatusCode;
        await next(context);
        if (context.Response.HasStarted || context.Response.StatusCode is not StatusCodes.Status404NotFound)
            return;

        context.Response.StatusCode = statusCode;
        await context.RequestServices.GetRequiredService<IProblemDetailsService>().TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            AdditionalMetadata = exceptionFeature.Endpoint?.Metadata,
            ProblemDetails = { Status = statusCode },
            Exception = exceptionFeature.Error,
        });
    }
}
