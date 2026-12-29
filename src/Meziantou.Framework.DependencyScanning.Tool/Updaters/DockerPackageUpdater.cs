using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.DependencyScanning.Tool;

internal sealed class DockerPackageUpdater(UpdaterContext context) : PackageUpdater(context)
{
    // Docker Hub answers with every tag at once, but GHCR, Harbor and ECR paginate; without following the
    // Link header only the first page of tags is ever considered. No explicit page size is requested, so
    // registries that already return everything keep doing so.
    private const int MaxPages = 100;

    private readonly DownloadCache<(string Registry, string Repository), PackageVersionList> _versions = new();

    public override VersioningStrategy VersioningStrategy { get; set; } = DockerVersioningStrategy.Instance;

    protected override bool IsSupported(Dependency dependency) => dependency.Type is DependencyType.DockerImage && dependency.Name is not null;

    // Registries expose no publication date for a tag, so --minimum-age cannot apply here
    protected override bool VersionsHavePublicationDates => false;

    protected override Task<PackageVersionList> GetVersionsAsync(Dependency dependency, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(dependency.Name))
            return Task.FromResult(PackageVersionList.Empty);

        var (registry, repository) = ParseImageName(NormalizePackageName(dependency.Name));
        return _versions.GetOrAddAsync((registry, repository), cancellationToken => DownloadVersionsAsync(registry, repository, cancellationToken), cancellationToken);
    }

    private async Task<PackageVersionList> DownloadVersionsAsync(string registry, string repository, CancellationToken cancellationToken)
    {
        // Docker registry API doesn't provide simple access to published dates
        // Return versions without metadata for now
        var versions = new List<PackageVersion>();
        var nextUri = new UriBuilder(Uri.UriSchemeHttps, registry) { Path = $"v2/{repository}/tags/list" }.Uri;
        string? accessToken = null;
        for (var page = 0; page < MaxPages && nextUri is not null; page++)
        {
            var result = await GetTagsPageAsync(nextUri, accessToken, cancellationToken).ConfigureAwait(false);
            if (result.Challenge is not null)
            {
                accessToken = await GetRegistryTokenAsync(nextUri, result.Challenge, repository, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrEmpty(accessToken))
                    throw new HttpRequestException($"The registry '{registry}' does not give an anonymous access to '{repository}'", inner: null, HttpStatusCode.Unauthorized);

                result = await GetTagsPageAsync(nextUri, accessToken, cancellationToken).ConfigureAwait(false);
                if (result.Challenge is not null)
                    throw new HttpRequestException($"The registry '{registry}' rejected the access token it delivered for '{repository}'", inner: null, HttpStatusCode.Unauthorized);
            }

            versions.AddRange(result.Tags.Select(static tag => new PackageVersion(tag, PublishedDate: null)));
            nextUri = result.NextPage;
        }

        return new PackageVersionList(versions);
    }

    private async Task<TagsPage> GetTagsPageAsync(Uri uri, string? accessToken, CancellationToken cancellationToken)
    {
        using var request = CreateTagsListRequest(uri, accessToken);
        return await Context.HttpClient.SendAsync(request, async (response, cancellationToken) =>
        {
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
                return new TagsPage([], NextPage: null, Challenge: null);

            if (response.StatusCode is HttpStatusCode.Unauthorized)
                return new TagsPage([], NextPage: null, [.. response.Headers.WwwAuthenticate]);

            response.EnsureSuccessStatusCode();
            return new TagsPage(await ReadTagsAsync(response, cancellationToken).ConfigureAwait(false), LinkHeader.TryGetNextPageUri(response, uri), Challenge: null);
        }, cancellationToken).ConfigureAwait(false);
    }

    public override Task UpdateLockFileAsync(FullPath rootDirectory, FullPath repositoryRoot, IEnumerable<Dependency> updatedDependencies, CancellationToken cancellationToken) => Task.CompletedTask;

    private static string NormalizePackageName(string packageName)
    {
        const string DockerPrefix = "docker://";
        if (packageName.StartsWith(DockerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            packageName = packageName[DockerPrefix.Length..];
        }

        var atIndex = packageName.LastIndexOf('@', StringComparison.Ordinal);
        if (atIndex > 0)
            return packageName[..atIndex];

        return packageName;
    }

    private static (string Registry, string Repository) ParseImageName(string packageName)
    {
        var slashIndex = packageName.IndexOf('/', StringComparison.Ordinal);
        if (slashIndex < 0)
            return ("registry-1.docker.io", $"library/{packageName}");

        var firstSegment = packageName[..slashIndex];
        var hasExplicitRegistry = firstSegment.Contains('.', StringComparison.Ordinal) || firstSegment.Contains(':', StringComparison.Ordinal) || firstSegment.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        if (hasExplicitRegistry)
            return (firstSegment, packageName[(slashIndex + 1)..]);

        return ("registry-1.docker.io", packageName);
    }

    private static HttpRequestMessage CreateTagsListRequest(Uri tagsListUri, string? accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, tagsListUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("Docker-Distribution-Api-Version", "registry/2.0");
        if (!string.IsNullOrEmpty(accessToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return request;
    }

    private static async Task<List<string>> ReadTagsAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var tags = new List<string>();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (document.RootElement.TryGetProperty("tags", out var tagsElement) && tagsElement.ValueKind is JsonValueKind.Array)
        {
            foreach (var tagElement in tagsElement.EnumerateArray())
            {
                var tag = tagElement.GetString();
                if (!string.IsNullOrEmpty(tag))
                {
                    tags.Add(tag);
                }
            }
        }

        return tags;
    }

    private async Task<string?> GetRegistryTokenAsync(Uri registryUri, IReadOnlyList<AuthenticationHeaderValue> challenges, string repository, CancellationToken cancellationToken)
    {
        var challenge = challenges.FirstOrDefault(static item => item.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase));
        if (challenge is null)
            return null;

        var challengeParameters = ParseChallengeParameters(challenge.Parameter);
        if (!challengeParameters.TryGetValue("realm", out var realm))
            return null;

        challengeParameters.TryGetValue("service", out var service);
        if (!challengeParameters.TryGetValue("scope", out var scope))
        {
            scope = $"repository:{repository}:pull";
        }

        var tokenUri = BuildTokenUri(realm, service, scope);
        var allowedAddresses = await RegistryTokenService.ValidateAsync(registryUri, tokenUri, Context.Services.ResolveHost, cancellationToken).ConfigureAwait(false);

        using var request = new HttpRequestMessage(HttpMethod.Get, tokenUri);
        var tokenResult = await Context.GetHttpClient(allowedAddresses).SendAsync(request, static (response, cancellationToken) =>
        {
            response.EnsureSuccessStatusCode();
            return response.Content.ReadFromJsonAsync<DockerRegistryToken>(cancellationToken);
        }, cancellationToken).ConfigureAwait(false);
        return tokenResult?.Token ?? tokenResult?.AccessToken;
    }

    private static Dictionary<string, string> ParseChallengeParameters(string? value)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(value))
            return result;

        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separatorIndex = part.IndexOf('=', StringComparison.Ordinal);
            if (separatorIndex <= 0 || separatorIndex >= part.Length - 1)
                continue;

            var key = part[..separatorIndex].Trim();
            var currentValue = part[(separatorIndex + 1)..].Trim();
            if (currentValue.Length >= 2 && currentValue[0] == '"' && currentValue[^1] == '"')
            {
                currentValue = currentValue[1..^1];
            }

            result[key] = currentValue;
        }

        return result;
    }

    private static Uri BuildTokenUri(string realm, string? service, string? scope)
    {
        var queryParameters = new List<string>(2);
        if (!string.IsNullOrEmpty(service))
        {
            queryParameters.Add($"service={Uri.EscapeDataString(service)}");
        }

        if (!string.IsNullOrEmpty(scope))
        {
            queryParameters.Add($"scope={Uri.EscapeDataString(scope)}");
        }

        if (queryParameters.Count is 0)
            return new Uri(realm, UriKind.Absolute);

        var separator = realm.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return new Uri($"{realm}{separator}{string.Join('&', queryParameters)}", UriKind.Absolute);
    }

    /// <param name="Tags">The tags of the page.</param>
    /// <param name="NextPage">The URL of the next page.</param>
    /// <param name="Challenge">The authentication that the registry asks for, when it rejected the request.</param>
    private sealed record TagsPage(List<string> Tags, Uri? NextPage, IReadOnlyList<AuthenticationHeaderValue>? Challenge);

    private sealed class DockerRegistryToken
    {
        [JsonPropertyName("token")]
        public string? Token { get; set; }

        [JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }
    }
}
