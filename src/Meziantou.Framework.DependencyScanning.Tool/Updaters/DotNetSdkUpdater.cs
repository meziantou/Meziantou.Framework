using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.DependencyScanning.Tool;

internal sealed class DotNetSdkUpdater(UpdaterContext context) : PackageUpdater(context)
{
    private static readonly Uri ReleaseIndexUri = new("https://raw.githubusercontent.com/dotnet/core/main/release-notes/releases-index.json");

    private readonly DownloadCache<Uri, PackageVersionList> _versions = new();

    public override VersioningStrategy VersioningStrategy { get; set; } = SemanticVersioningStrategy.Strict;

    protected override Task<PackageVersionList> GetVersionsAsync(Dependency dependency, CancellationToken cancellationToken)
    {
        return _versions.GetOrAddAsync(ReleaseIndexUri, DownloadVersionsAsync, cancellationToken);
    }

    private async Task<PackageVersionList> DownloadVersionsAsync(CancellationToken cancellationToken)
    {
        // Only get latest SDK
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseIndexUri);
        var index = await Context.HttpClient.SendAsync(request, static (response, cancellationToken) =>
        {
            response.EnsureSuccessStatusCode();
            return response.Content.ReadFromJsonAsync<DotNetReleaseIndex>(cancellationToken);
        }, cancellationToken).ConfigureAwait(false);
        if (index?.Releases is null)
            return PackageVersionList.Empty;

        // latest-release-date is the publication date of latest-sdk for the channel
        return new PackageVersionList([.. index.Releases
            .Where(static release => !string.IsNullOrEmpty(release.LatestSdk))
            .Select(static release => new PackageVersion(release.LatestSdk!, release.LatestReleaseDate)),]);
    }

    public override Task UpdateLockFileAsync(FullPath rootDirectory, FullPath repositoryRoot, IEnumerable<Dependency> updatedDependencies, CancellationToken cancellationToken) => Task.CompletedTask;

    protected override bool IsSupported(Dependency dependency) => dependency.Type is DependencyType.DotNetSdk;

    private sealed class DotNetReleaseIndex
    {
        [JsonPropertyName("releases-index")]
        public IReadOnlyCollection<DotNetReleaseEntry>? Releases { get; set; }
    }

    private sealed class DotNetReleaseEntry
    {
        [JsonPropertyName("channel-version")]
        public string? ChannelVersion { get; set; }

        [JsonPropertyName("latest-sdk")]
        public string? LatestSdk { get; set; }

        [JsonPropertyName("latest-release-date")]
        public DateTime? LatestReleaseDate { get; set; }
    }
}
