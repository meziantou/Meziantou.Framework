using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Meziantou.Framework.Yaml;
using Meziantou.Framework.Yaml.Nodes;

namespace Meziantou.Framework.DependencyScanning.Tool;

internal sealed class GitHubActionsUpdater(UpdaterContext context) : PackageUpdater(context)
{
    // Anonymous calls share a 60 requests/hour budget per IP, which a repository with a few dozen
    // actions exhausts in a single run. A token raises that to 5000.
    private static readonly string[] TokenEnvironmentVariables = ["GITHUB_TOKEN", "GH_TOKEN"];
    // GitHub does not document its tag ordering, so on a repository with more than one page of tags the
    // newest release can sit behind the Link header rather than in the first response.
    private const int MaxPages = 10;

    // The names of GitHub are not case-sensitive, so the keys are in upper case
    private readonly DownloadCache<string, PackageVersionList> _versions = new();
    private readonly DownloadCache<(string Repository, string CommitSha), DateTime?> _commitDates = new();

    public override VersioningStrategy VersioningStrategy { get; set; } = GitHubActionsVersioningStrategy.Instance;

    protected override bool IsSupported(Dependency dependency) => dependency.Type is DependencyType.GitHubActions && dependency.Name is not null;

    protected override Task<PackageVersionList> GetVersionsAsync(Dependency dependency, CancellationToken cancellationToken)
    {
        if (dependency.Name is null || !TryParseRepository(dependency.Name, out var owner, out var repository))
            return Task.FromResult(PackageVersionList.Empty);

        return _versions.GetOrAddAsync($"{owner}/{repository}".ToUpperInvariant(), cancellationToken => DownloadVersionsAsync(owner, repository, cancellationToken), cancellationToken);
    }

    private async Task<PackageVersionList> DownloadVersionsAsync(string owner, string repository, CancellationToken cancellationToken)
    {
        var versions = new List<PackageVersion>();
        var nextUri = new Uri($"https://api.github.com/repos/{owner}/{repository}/tags?per_page=100");
        for (var page = 0; page < MaxPages && nextUri is not null; page++)
        {
            var (tags, nextPage) = await DownloadTagsAsync(nextUri, cancellationToken).ConfigureAwait(false);
            versions.AddRange(tags);
            nextUri = nextPage;
        }

        return new PackageVersionList(versions);
    }

    /// <summary>Gets the date of the commit of a tag. The list of tags has no date, and the anonymous requests are limited, so this is only called for the tags that the update would use.</summary>
    protected override Task<DateTime?> GetPublishedDateAsync(Dependency dependency, PackageVersion version, CancellationToken cancellationToken)
    {
        if (dependency.Name is null || version.CommitSha is null || !TryParseRepository(dependency.Name, out var owner, out var repository))
            return Task.FromResult<DateTime?>(null);

        return _commitDates.GetOrAddAsync(
            ($"{owner}/{repository}".ToUpperInvariant(), version.CommitSha),
            cancellationToken => DownloadCommitDateAsync(new Uri($"https://api.github.com/repos/{owner}/{repository}/git/commits/{version.CommitSha}"), cancellationToken),
            cancellationToken);
    }

    private static HttpRequestMessage CreateRequest(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.UserAgent.ParseAdd("Meziantou.Framework.DependencyScanning.Tool");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (GetToken() is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    public override async Task UpdateLockFileAsync(FullPath rootDirectory, FullPath repositoryRoot, IEnumerable<Dependency> updatedDependencies, CancellationToken cancellationToken)
    {
        foreach (var update in GetLockFileUpdates(repositoryRoot, updatedDependencies))
        {
            // Only the workflows already in the lock file are passed: a full-directory run would also lock the
            // workflows the repository has not onboarded, which the runner would then enforce.
            // --no-narrow keeps the refs as the update wrote them, instead of rewriting "v5" to a full tag.
            await RunLockFileCommandAsync(update.LockFile, "gh", ["actions-lock", "--no-narrow", .. update.Workflows], update.RepositoryRoot, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Finds the <c>.github/workflows/actions.lock</c> files of the repositories whose workflows or actions were updated.</summary>
    internal static List<ActionsLockFileUpdate> GetLockFileUpdates(FullPath repositoryRoot, IEnumerable<Dependency> updatedDependencies)
    {
        var lockFiles = new HashSet<FullPath>();
        foreach (var dependency in updatedDependencies)
        {
            if (dependency.Type is not DependencyType.GitHubActions || dependency.VersionLocation is null)
                continue;

            // A workflow is in the .github/workflows folder of the repository. A composite action can be anywhere in it.
            var lockFile = TryFindFileInParents(FullPath.FromPath(dependency.VersionLocation.FilePath).Parent, repositoryRoot, ".github/workflows/actions.lock");
            if (!lockFile.IsEmpty)
            {
                lockFiles.Add(lockFile);
            }
        }

        var result = new List<ActionsLockFileUpdate>();
        foreach (var lockFile in lockFiles.OrderBy(path => path.Value, StringComparer.Ordinal))
        {
            var workflows = GetLockedWorkflows(lockFile);
            if (workflows.Length > 0)
            {
                result.Add(new ActionsLockFileUpdate(lockFile, lockFile.Parent.Parent.Parent, workflows));
            }
        }

        return result;
    }

    /// <summary>Reads the keys of the <c>workflows</c> section, which are the paths of the workflows the repository has onboarded.</summary>
    private static string[] GetLockedWorkflows(FullPath lockFile)
    {
        YamlStream stream;
        try
        {
            using var reader = File.OpenText(lockFile);
            stream = YamlStream.Load(reader);
        }
        catch (YamlException)
        {
            return [];
        }

        var workflows = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var document in stream)
        {
            if (document.Contents is not YamlMapping root || root["workflows"] is not YamlMapping workflowsSection)
                continue;

            foreach (var workflow in workflowsSection)
            {
                // The paths are passed to gh as arguments, so a value that is not a workflow path, such as an option, is ignored
                if (workflow.Key is YamlValue { Value: { } path } && IsWorkflowPath(path))
                {
                    workflows.Add(path);
                }
            }
        }

        return [.. workflows];
    }

    private static bool IsWorkflowPath(string path)
    {
        const string Prefix = ".github/workflows/";
        if (!path.StartsWith(Prefix, StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal))
            return false;

        return path.EndsWith(".yml", StringComparison.Ordinal) || path.EndsWith(".yaml", StringComparison.Ordinal);
    }

    private static bool TryParseRepository(string value, out string owner, out string repository)
    {
        owner = string.Empty;
        repository = string.Empty;

        var separatorIndex = value.IndexOf('/', StringComparison.Ordinal);
        if (separatorIndex <= 0 || separatorIndex >= value.Length - 1)
            return false;

        owner = value[..separatorIndex];
        var remaining = value[(separatorIndex + 1)..];
        var secondSeparatorIndex = remaining.IndexOf('/', StringComparison.Ordinal);
        if (secondSeparatorIndex < 0)
        {
            repository = remaining;
        }
        else
        {
            repository = remaining[..secondSeparatorIndex];
        }

        return !string.IsNullOrWhiteSpace(owner) && !string.IsNullOrWhiteSpace(repository);
    }

    private static string? GetToken()
    {
        foreach (var name in TokenEnvironmentVariables)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value))
                return value;
        }

        return null;
    }

    private async Task<(List<PackageVersion> Tags, Uri? NextPage)> DownloadTagsAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(uri);
        return await Context.HttpClient.SendAsync(request, async (response, cancellationToken) =>
        {
            var tags = new List<PackageVersion>();
            using var document = await ReadJsonAsync(response, uri, cancellationToken).ConfigureAwait(false);
            if (document is null || document.RootElement.ValueKind is not JsonValueKind.Array)
                return (tags, null);

            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var nameElement))
                    continue;

                var name = nameElement.GetString();
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                tags.Add(new PackageVersion(name, PublishedDate: null)
                {
                    CommitSha = item.TryGetProperty("commit", out var commit) && commit.TryGetProperty("sha", out var sha) ? sha.GetString() : null,
                });
            }

            return (tags, LinkHeader.TryGetNextPageUri(response, uri));
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<DateTime?> DownloadCommitDateAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(uri);
        return await Context.HttpClient.SendAsync(request, async (response, cancellationToken) =>
        {
            using var document = await ReadJsonAsync(response, uri, cancellationToken).ConfigureAwait(false);
            if (document is not null && document.RootElement.TryGetProperty("committer", out var committer) && committer.TryGetProperty("date", out var date) && date.TryGetDateTimeOffset(out var value))
                return value.UtcDateTime;

            return (DateTime?)null;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<JsonDocument?> ReadJsonAsync(HttpResponseMessage response, Uri uri, CancellationToken cancellationToken)
    {
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            return null;

        // Without this the user cannot tell "rate limited" from an error of the network
        if (response.StatusCode is HttpStatusCode.Unauthorized)
            throw new HttpRequestException($"GitHub API returned 401 for '{uri}'. Check the token of the {string.Join(" or ", TokenEnvironmentVariables)} environment variable.", inner: null, response.StatusCode);

        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new HttpRequestException($"GitHub API returned {(int)response.StatusCode} for '{uri}'. Set the {TokenEnvironmentVariables[0]} environment variable to raise the rate limit.", inner: null, response.StatusCode);

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
