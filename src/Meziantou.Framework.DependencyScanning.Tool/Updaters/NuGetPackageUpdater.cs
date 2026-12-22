using System.IO.Enumeration;
using NuGet.Common;
using NuGet.Configuration;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;

namespace Meziantou.Framework.DependencyScanning.Tool;

internal sealed class NuGetPackageUpdater(UpdaterContext context) : PackageUpdater(context)
{
    private static readonly PackageSource NuGetOrgSource = new("https://api.nuget.org/v3/index.json");

    private readonly DownloadCache<(string Sources, string PackageId), PackageVersionList> _versions = new();

    public override VersioningStrategy VersioningStrategy { get; set; } = NuGetVersioningStrategy.Instance;

    protected override bool IsSupported(Dependency dependency) => dependency.Type is DependencyType.NuGet && dependency.Name is not null;

    protected override Task<PackageVersionList> GetVersionsAsync(Dependency dependency, CancellationToken cancellationToken)
    {
        var dependencyLocation = dependency.VersionLocation?.FilePath ?? dependency.NameLocation?.FilePath;
        if (dependencyLocation is null || dependency.Name is null)
            return Task.FromResult(PackageVersionList.Empty);

        var resolution = NuGetPackageSourceResolver.Resolve(FullPath.FromPath(dependencyLocation), dependency.Name, Context.ConfigurationFilePolicy);
        IReadOnlyList<PackageSource> sources;
        if (resolution.PackageSources.Count > 0)
        {
            sources = resolution.PackageSources;
        }
        else if (resolution.SkippedSources.Count > 0)
        {
            // The package is not searched on nuget.org instead, as it could be another package with the same name
            throw new InvalidOperationException(string.Join(Environment.NewLine, resolution.SkippedSources));
        }
        else if (resolution.HasSourceMappings)
        {
            sources = [];
        }
        else if (resolution.AllConfiguredSources.Count > 0)
        {
            sources = resolution.AllConfiguredSources;
        }
        else
        {
            sources = [NuGetOrgSource];
        }

        foreach (var skippedSource in resolution.SkippedSources)
        {
            Context.Diagnostics.ReportFailureOnce(skippedSource);
        }

        var packageId = dependency.Name;
        var sourcesKey = string.Join('\n', sources.Select(static source => $"{source.Name}\t{source.Source}\t{source.Credentials?.Username}\t{source.Credentials?.PasswordText}"));
        return _versions.GetOrAddAsync((sourcesKey, packageId.ToUpperInvariant()), cancellationToken => DownloadVersionsAsync(sources, packageId, cancellationToken), cancellationToken);
    }

    private static async Task<PackageVersionList> DownloadVersionsAsync(IReadOnlyList<PackageSource> sources, string packageId, CancellationToken cancellationToken)
    {
        var versions = new List<PackageVersion>();
        foreach (var source in sources)
        {
            versions.AddRange(await DownloadVersionsAsync(source, packageId, cancellationToken).ConfigureAwait(false));
        }

        return new PackageVersionList(versions);
    }

    public override async Task UpdateLockFileAsync(FullPath rootDirectory, FullPath repositoryRoot, IEnumerable<Dependency> updatedDependencies, CancellationToken cancellationToken)
    {
        if (!updatedDependencies.Any(dep => dep.Type is DependencyType.NuGet))
            return;

        foreach (var lockFile in EnumerateLockFiles(rootDirectory))
        {
            // '*.*proj' rather than '*.csproj': F#, VB and the other MSBuild project types use lock files too.
            foreach (var project in Directory.EnumerateFiles(lockFile.Parent, "*.*proj", SearchOption.TopDirectoryOnly))
            {
                await RunLockFileCommandAsync(lockFile, "dotnet", ["restore", project, "--no-cache"], workingDirectory: null, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Enumerates the <c>packages.lock.json</c> files. As the scan does, it does not enter the folders that are links, which can leave the root or loop.</summary>
    private static FileSystemEnumerable<FullPath> EnumerateLockFiles(FullPath rootDirectory)
    {
        // Enumerated lazily and tolerantly: Directory.GetFiles materializes the whole tree eagerly and throws
        // on the first directory it cannot read, which aborted the restore pass over a single bad permission.
        var enumerationOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.None,
        };

        return new FileSystemEnumerable<FullPath>(rootDirectory, static (ref entry) => FullPath.FromPath(entry.ToFullPath()), enumerationOptions)
        {
            ShouldIncludePredicate = static (ref entry) => !entry.IsDirectory && FileSystemName.MatchesSimpleExpression("packages.lock.json", entry.FileName, ignoreCase: !FullPathComparer.Default.IsCaseSensitive),
            ShouldRecursePredicate = static (ref entry) => !entry.Attributes.HasFlag(FileAttributes.ReparsePoint),
        };
    }

    private static async Task<IReadOnlyList<PackageVersion>> DownloadVersionsAsync(PackageSource source, string packageId, CancellationToken cancellationToken)
    {
        using var cache = new SourceCacheContext { NoCache = true };

        // The PackageSource overload carries the credentials, client certificates and protocol settings
        // declared in the configuration file, so authenticated private feeds work.
        var repository = Repository.Factory.GetCoreV3(source);
        var metadataResource = await repository.GetResourceAsync<PackageMetadataResource>(cancellationToken).ConfigureAwait(false);

        IEnumerable<IPackageSearchMetadata>? metadata = null;
        if (metadataResource is not null)
        {
            try
            {
                metadata = await metadataResource.GetMetadataAsync(packageId, includePrerelease: true, includeUnlisted: false, cache, NullLogger.Instance, cancellationToken).ConfigureAwait(false);
            }
            catch (FatalProtocolException)
            {
                // The source has no usable metadata resource (a V2 feed, typically): fall back to the plain
                // version list. Narrow on purpose - a bare catch also swallowed cancellation, and it turned a
                // transient failure into a silent loss of publication dates, which disables --minimum-age.
            }
        }

        if (metadata is null)
        {
            var findResource = await repository.GetResourceAsync<FindPackageByIdResource>(cancellationToken).ConfigureAwait(false);
            if (findResource is null)
                return [];

            IEnumerable<NuGetVersion> versions = await findResource.GetAllVersionsAsync(packageId, cache, NullLogger.Instance, cancellationToken).ConfigureAwait(false);
            return [.. versions.Select(static version => new PackageVersion(version.ToString(), PublishedDate: null))];
        }

        var result = new List<PackageVersion>();
        foreach (var versionMetadata in metadata)
        {
            result.Add(new PackageVersion(versionMetadata.Identity.Version.ToString(), versionMetadata.Published?.UtcDateTime)
            {
                IsDeprecated = await versionMetadata.GetDeprecationMetadataAsync().ConfigureAwait(false) is not null,
            });
        }

        return result;
    }
}
