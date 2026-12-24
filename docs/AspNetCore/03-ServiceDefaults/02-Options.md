---
title: Options
description: Turn off or customize the features configured by the service defaults with MeziantouServiceDefaultsOptions.
---

Pass a delegate to [UseMeziantouConventions](cref:Meziantou.AspNetCore.ServiceDefaults.MeziantouServiceDefaults.UseMeziantouConventions) to change the defaults:

<!-- ref:../../../tests/Meziantou.AspNetCore.ServiceDefaults.Tests/ServiceDefaultTests.cs;region=ServiceDefaults_ConfigureOptions;format=md-fenced-code-block;dedent=true -->
```csharp
builder.UseMeziantouConventions(options =>
{
    options.OpenApi.RoutePattern = "/swagger/{documentName}.json";
    options.Https.HstsEnabled = false;
    options.AntiForgery.Enabled = false;
    options.ForwardedHeaders.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ConfigureJsonOptions = json => json.WriteIndented = true;
    options.OpenTelemetry.ConfigureTracing = tracing => tracing.AddSource("MyCompany.*");
});
```
<!-- endref -->

The delegate runs immediately, during the [UseMeziantouConventions](cref:Meziantou.AspNetCore.ServiceDefaults.MeziantouServiceDefaults.UseMeziantouConventions) call, and the resulting [MeziantouServiceDefaultsOptions](cref:Meziantou.AspNetCore.ServiceDefaults.MeziantouServiceDefaultsOptions) is registered as a singleton. [MapMeziantouDefaultEndpoints](cref:Meziantou.AspNetCore.ServiceDefaults.MeziantouServiceDefaults.MapMeziantouDefaultEndpoints) reads the same instance, so the options of the builder decide what the application maps.

## All options

| Option | Default | Effect |
| --- | --- | --- |
| [ValidateDependencyContainersOnStartup](cref:Meziantou.AspNetCore.ServiceDefaults.MeziantouServiceDefaultsOptions.ValidateDependencyContainersOnStartup) | `true` | Builds the service provider with `ValidateOnBuild` and `ValidateScopes` |
| `Https.Enabled` | `true` | Adds `UseHttpsRedirection` |
| `Https.HstsEnabled` | `true` | Adds `UseHsts` outside Development, when `Https.Enabled` is also `true` |
| `OpenApi.Enabled` | `true` | Registers OpenAPI and maps the document |
| `OpenApi.CacheEnabled` | `true` | Keeps the generated document in the output cache; see [OpenAPI document](03-DefaultEndpoints.md#openapi-document) |
| `OpenApi.ConfigureOpenApi` | `null` | Configures the `OpenApiOptions` of the document |
| `OpenApi.RoutePattern` | `/openapi/{documentName}.json` | The route of the OpenAPI document |
| `OpenTelemetry.UseOtlpExporter` | `true` | Adds the [OTLP exporter](#otlp-exporter) when `OTEL_EXPORTER_OTLP_ENDPOINT` is set |
| `OpenTelemetry.ConfigureLogging` | `null` | Configures the `OpenTelemetryLoggerOptions`, after the defaults |
| `OpenTelemetry.ConfigureMetrics` | `null` | Configures the `MeterProviderBuilder`, after the defaults |
| `OpenTelemetry.ConfigureTracing` | `null` | Configures the `TracerProviderBuilder`, after the defaults |
| [ConfigureJsonOptions](cref:Meziantou.AspNetCore.ServiceDefaults.MeziantouServiceDefaultsOptions.ConfigureJsonOptions) | `null` | Configures the `JsonSerializerOptions` of minimal APIs and controllers, after the [conventions](04-JsonConventions.md) |
| `AntiForgery.Enabled` | `true` | Registers antiforgery and adds `UseAntiforgery` |
| `StaticAssets.Enabled` | `true` | Maps the static assets when the project has some |
| `ForwardedHeaders.ForwardedHeaders` | `XForwardedFor`, `XForwardedProto` and `XForwardedHost` | The headers processed by the forwarded headers middleware |
| `Caching.SetNoCacheWhenMissingCacheHeaders` | `true` | Adds the [no-cache middleware](../04-Middleware/02-NoCache.md) |

## Common changes

- **The application runs behind a proxy that terminates TLS** and forwards plain HTTP: keep `Https.Enabled` and make sure the proxy sends `X-Forwarded-Proto`, or set `Https.Enabled = false` when the proxy already redirects to HTTPS.
- **The application is reachable without a proxy**: restrict `ForwardedHeaders.ForwardedHeaders` or set it to `ForwardedHeaders.None`; see [Forwarded headers](03-DefaultEndpoints.md#forwarded-headers).
- **Your own `ActivitySource` or `Meter`** has a name that does not start with `Meziantou.`: add it with [ConfigureTracing](cref:Meziantou.AspNetCore.ServiceDefaults.MeziantouOpenTelemetryConfiguration.ConfigureTracing) (`AddSource`) or [ConfigureMetrics](cref:Meziantou.AspNetCore.ServiceDefaults.MeziantouOpenTelemetryConfiguration.ConfigureMetrics) (`AddMeter`). The source named after the application (`IHostEnvironment.ApplicationName`) is already traced.
- **An API without OpenAPI**: set `OpenApi.Enabled = false`.
- **Long-lived cacheable responses everywhere**: set `Caching.SetNoCacheWhenMissingCacheHeaders = false`, or set `Cache-Control` on those responses.
- **Another dependency injection container**: set `ValidateDependencyContainersOnStartup = false`, or configure the container with `builder.Host.UseServiceProviderFactory`. The validation uses the default container, and replaces the one set with `ConfigureContainer`.
- **An OpenAPI document that depends on the request**, for instance with a transformer that reads the user or the query string: set `OpenApi.CacheEnabled = false`.
- **A registration that cannot be validated at startup**, such as a service built from a factory that needs a running host: set `ValidateDependencyContainersOnStartup = false`. Keep it on otherwise: it turns a missing registration into an error on startup instead of on the first request that needs it.

## OTLP exporter

The conventions call `UseOtlpExporter()` when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. OpenTelemetry supports only one call to this method, and does not allow the `AddOtlpExporter()` methods with it:

- When the application calls `UseOtlpExporter()` before [UseMeziantouConventions](cref:Meziantou.AspNetCore.ServiceDefaults.MeziantouServiceDefaults.UseMeziantouConventions), the conventions do not call it again.
- When the application calls it after, or calls `AddOtlpExporter()`, set `OpenTelemetry.UseOtlpExporter = false`. Otherwise, the application throws an exception when it starts.

## Built-in telemetry

The defaults collect the telemetry that .NET emits, without the `OpenTelemetry.Instrumentation.Http` and `OpenTelemetry.Instrumentation.Runtime` packages. `OpenTelemetry.Instrumentation.AspNetCore` is only used on .NET 10, because ASP.NET Core adds all the OpenTelemetry attributes to the request spans since .NET 11.

Reference an instrumentation package in your application and register it in [ConfigureTracing](cref:Meziantou.AspNetCore.ServiceDefaults.MeziantouOpenTelemetryConfiguration.ConfigureTracing) when you need what only the package provides:

- The options of the package, such as `RecordException`, the `Filter` and the `Enrich` callbacks, or its `OTEL_*` environment variables.
- The propagation of `OpenTelemetry.Baggage`, or a propagator set with `Sdk.SetDefaultTextMapPropagator`. .NET propagates the W3C trace context and the baggage of `Activity.Baggage`.
