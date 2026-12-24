using System.Text.Json;

namespace Meziantou.AspNetCore.ServiceDefaults;

public sealed class MeziantouServiceDefaultsOptions
{
    // Set when MapMeziantouDefaultEndpoints is called
    internal DefaultMiddlewarePipeline? Pipeline { get; set; }

    public bool ValidateDependencyContainersOnStartup { get; set; } = true;

    public MeziantouHttpsConfiguration Https { get; } = new();
    public MeziantouOpenApiConfiguration OpenApi { get; } = new();
    public MeziantouOpenTelemetryConfiguration OpenTelemetry { get; } = new();
    public Action<JsonSerializerOptions>? ConfigureJsonOptions { get; set; }
    public MeziantouAntiForgeryConfiguration AntiForgery { get; } = new();
    public MeziantouStaticAssetsConfiguration StaticAssets { get; } = new();
    public MeziantouForwardedHeadersConfiguration ForwardedHeaders { get; } = new();
    public MeziantouCachingConfiguration Caching { get; } = new();
}
