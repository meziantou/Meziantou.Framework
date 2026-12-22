using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.DependencyScanning.Tool;

internal sealed class NpmPackageUpdater(UpdaterContext context) : PackageUpdater(context)
{
    private readonly DownloadCache<NpmPackageSource, PackageVersionList> _versions = new();

    public override VersioningStrategy VersioningStrategy { get; set; } = NpmVersioningStrategy.Instance;

    protected override bool IsSupported(Dependency dependency) => dependency.Type is DependencyType.Npm && dependency.Name is not null;

    protected override Task<PackageVersionList> GetVersionsAsync(Dependency dependency, CancellationToken cancellationToken)
    {
        var dependencyLocation = dependency.VersionLocation?.FilePath ?? dependency.NameLocation?.FilePath;
        if (dependencyLocation is null || dependency.Name is null)
            return Task.FromResult(PackageVersionList.Empty);

        var packageName = dependency.Name;
        var declaredRegistry = dependency.Metadata.TryGetValue("registry", out var registryValue) ? registryValue as string : null;
        var source = NpmPackageSourceResolver.Resolve(FullPath.FromPath(dependencyLocation), packageName, declaredRegistry, Context.ConfigurationFilePolicy);
        return _versions.GetOrAddAsync(source, cancellationToken => DownloadVersionsAsync(source, packageName, cancellationToken), cancellationToken);
    }

    private async Task<PackageVersionList> DownloadVersionsAsync(NpmPackageSource source, string packageName, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, source.PackageUri);

        // HttpClient removes this header when it follows a redirection, so the credentials are only sent to the registry
        request.Headers.Authorization = source.Authorization;
        var package = await Context.HttpClient.SendAsync(request, async (response, cancellationToken) =>
        {
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                // A registry can hide the packages that the user cannot read
                if (source.CredentialsError is not null)
                {
                    Context.Diagnostics.ReportWarning($"The package '{packageName}' was not found on '{source.PackageUri}'. {source.CredentialsError}");
                }

                return null;
            }

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden && source.CredentialsError is not null)
                throw new HttpRequestException($"The registry returned {(int)response.StatusCode} for '{source.PackageUri}'. {source.CredentialsError}", inner: null, response.StatusCode);

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<NpmPackage>(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        if (package is null)
            return PackageVersionList.Empty;

        if (package.Versions is not { Count: > 0 })
        {
            // When all the versions are removed, only the dates remain
            if (package.Time?.ContainsKey("unpublished") is true)
                throw new InvalidOperationException($"The package '{packageName}' was unpublished from '{source.PackageUri}'");

            return PackageVersionList.Empty;
        }

        var versions = package.Versions.Select(version => new PackageVersion(version.Key, GetPublishedDate(package, version.Key))
        {
            IsDeprecated = IsDeprecated(version.Value.Deprecated),
        });
        return new PackageVersionList([.. versions], package.DistTags?.GetValueOrDefault("latest"));
    }

    private static DateTime? GetPublishedDate(NpmPackage package, string version)
    {
        if (package.Time is not null && package.Time.TryGetValue(version, out var element) && element.ValueKind is JsonValueKind.String && element.TryGetDateTimeOffset(out var date))
            return date.UtcDateTime;

        return null;
    }

    // The value is the message of the author. An empty message cancels the deprecation, and some registries write a boolean.
    private static bool IsDeprecated(JsonElement value) => value.ValueKind is JsonValueKind.True || (value.ValueKind is JsonValueKind.String && value.GetString() is not "");

    public override async Task UpdateLockFileAsync(FullPath rootDirectory, FullPath repositoryRoot, IEnumerable<Dependency> updatedDependencies, CancellationToken cancellationToken)
    {
        var lockFiles = new HashSet<FullPath>();
        foreach (var dependency in updatedDependencies)
        {
            // Only package.json dependencies are in a lock file, not npm plugins referenced by a plugin marketplace
            if (dependency.Type is not DependencyType.Npm || dependency.VersionLocation is null || !string.Equals(Path.GetFileName(dependency.VersionLocation.FilePath), "package.json", StringComparison.OrdinalIgnoreCase))
                continue;

            var lockFile = TryFindFileInParents(FullPath.FromPath(dependency.VersionLocation.FilePath).Parent, repositoryRoot, "package-lock.json");
            if (!lockFile.IsEmpty)
            {
                lockFiles.Add(lockFile);
            }
        }

        foreach (var lockFile in lockFiles)
        {
            // npm has to run where the lock file lives. In an npm-workspaces repository the lock file
            // sits at the root, and running in a sub-package would create a second one there.
            await RunLockFileCommandAsync(lockFile, OperatingSystem.IsWindows() ? "npm.cmd" : "npm", ["install", "--no-audit"], lockFile.Parent, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class NpmPackage
    {
        [JsonPropertyName("_id")]
        public string Id { get; set; } = null!;

        [JsonPropertyName("name")]
        public string Name { get; set; } = null!;

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("dist-tags")]
        public IReadOnlyDictionary<string, string>? DistTags { get; set; }

        [JsonPropertyName("readme")]
        public string? Readme { get; set; }

        [JsonPropertyName("homepage")]
        public string? Homepage { get; set; }

        [JsonPropertyName("versions")]
        public IReadOnlyDictionary<string, NpmPackageVersion>? Versions { get; set; }

        /// <summary>Gets or sets the date of each version, and other values such as the <c>unpublished</c> object.</summary>
        [JsonPropertyName("time")]
        public IReadOnlyDictionary<string, JsonElement>? Time { get; set; }

        public override string ToString()
        {
            return Id;
        }
    }

    private sealed class NpmPackageVersion
    {
        [JsonPropertyName("_id")]
        public string Id { get; set; } = null!;

        [JsonPropertyName("name")]
        public string Name { get; set; } = null!;

        [JsonPropertyName("version")]
        public string Version { get; set; } = null!;

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("deprecated")]
        public JsonElement Deprecated { get; set; }

        public override string ToString()
        {
            return Id;
        }
    }
}
