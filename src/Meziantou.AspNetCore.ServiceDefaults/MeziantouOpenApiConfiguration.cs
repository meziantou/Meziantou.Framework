using Microsoft.AspNetCore.OpenApi;

namespace Meziantou.AspNetCore.ServiceDefaults;

public sealed class MeziantouOpenApiConfiguration
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the generated document is kept in the output cache, instead of being generated for each request.
    /// Set it to <see langword="false"/> when a transformer returns a different document for each request.
    /// </summary>
    /// <remarks>
    /// The document is cached for each scheme, host and path, during <c>OutputCacheOptions.DefaultExpirationTimeSpan</c>.
    /// The responses to the authenticated requests are not cached.
    /// </remarks>
    public bool CacheEnabled { get; set; } = true;

    public Action<OpenApiOptions>? ConfigureOpenApi { get; set; }
    [StringSyntax("Route")]
    public string RoutePattern { get; set; } = "/openapi/{documentName}.json";
}
