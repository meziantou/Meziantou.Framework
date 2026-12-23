using System.ComponentModel;

namespace Meziantou.Framework.DependencyScanning.Tool;

internal abstract class PackageUpdater(UpdaterContext context)
{
    public abstract VersioningStrategy VersioningStrategy { get; set; }

    protected UpdaterContext Context { get; } = context;

    /// <summary>
    /// Whether this source reports a publication date for its versions. When it does, a version that comes
    /// back without one means the age could not be verified, so <see cref="UpdaterContext.MinimumAge"/> must reject it
    /// rather than silently let it through.
    /// </summary>
    protected virtual bool VersionsHavePublicationDates => true;

    public virtual async Task<string?> UpdateAsync(Dependency dependency, CancellationToken cancellationToken)
    {
        var updatedVersion = await GetUpdatedVersionAsync(dependency, cancellationToken).ConfigureAwait(false);
        if (updatedVersion is null)
            return null;

        await dependency.UpdateVersionAsync(updatedVersion, cancellationToken).ConfigureAwait(false);
        return updatedVersion;
    }

    public async Task<string?> GetUpdatedVersionAsync(Dependency dependency, CancellationToken cancellationToken)
    {
        if (!IsSupported(dependency))
            return null;

        if (!VersioningStrategy.IsSupportedVersion(dependency.Version))
            return null;

        var versions = await GetVersionsAsync(dependency, cancellationToken).ConfigureAwait(false);
        var version = await SelectVersionAsync(dependency, versions, cancellationToken).ConfigureAwait(false);
        if (version is null)
            return null;

        var updatedReference = VersioningStrategy.GetUpdateReferenceText(dependency.Version, version);
        if (string.Equals(updatedReference, dependency.Version, StringComparison.Ordinal))
            return null;

        return updatedReference;
    }

    private async Task<string?> SelectVersionAsync(Dependency dependency, PackageVersionList versions, CancellationToken cancellationToken)
    {
        var minimumAge = Context.MinimumAge > 0 ? TimeSpan.FromDays(Context.MinimumAge) : (TimeSpan?)null;
        var now = Context.Services.TimeProvider.GetUtcNow().UtcDateTime;

        string? versionWithoutDate = null;
        string? result = null;
        foreach (var version in GetCandidateVersions(dependency, versions))
        {
            if (minimumAge.HasValue)
            {
                var publishedDate = version.PublishedDate ?? await GetPublishedDateAsync(dependency, version, cancellationToken).ConfigureAwait(false);
                if (publishedDate.HasValue)
                {
                    if (now - publishedDate.Value < minimumAge.Value)
                        continue;
                }
                else if (VersionsHavePublicationDates)
                {
                    versionWithoutDate ??= version.Version;
                    continue;
                }
            }

            result = version.Version;
            break;
        }

        if (versionWithoutDate is not null)
        {
            Context.Diagnostics.ReportWarning($"The version {versionWithoutDate} of {dependency} was skipped because its publication date is unknown. Use '--minimum-age 0' to ignore the age of the versions.");
        }

        return result;
    }

    /// <summary>Gets the versions that the dependency can use, whatever their age, from the greatest to the lowest.</summary>
    private IEnumerable<PackageVersion> GetCandidateVersions(Dependency dependency, PackageVersionList versions)
    {
        var versioningStrategy = VersioningStrategy;

        // Several sources can have the same version, and only some of them tell that it is deprecated
        var deprecatedVersions = versions.Versions.Where(static version => version.IsDeprecated).Select(static version => version.Version).ToHashSet(StringComparer.Ordinal);

        var latestVersion = versions.LatestVersion;
        if (!versioningStrategy.IsSupportedVersion(latestVersion) || versioningStrategy.CompareVersions(dependency.Version, latestVersion) > 0)
        {
            latestVersion = null;
        }

        return versions.Versions
            .Where(version => !deprecatedVersions.Contains(version.Version))
            .Where(version => versioningStrategy.IsSupportedVersion(version.Version) && versioningStrategy.IsCompatibleVersion(dependency.Version, version.Version))
            .Where(version => latestVersion is null || versioningStrategy.CompareVersions(version.Version, latestVersion) <= 0)
            .OrderByDescending(static version => version.Version, Comparer<string>.Create(versioningStrategy.CompareVersions));
    }

    protected abstract Task<PackageVersionList> GetVersionsAsync(Dependency dependency, CancellationToken cancellationToken);

    /// <summary>Gets the publication date of a version whose <see cref="PackageVersion.PublishedDate"/> is not set, when the source needs a request for each date.</summary>
    protected virtual Task<DateTime?> GetPublishedDateAsync(Dependency dependency, PackageVersion version, CancellationToken cancellationToken) => Task.FromResult<DateTime?>(null);

    /// <summary>Updates the lock files, and reports the ones that cannot be updated to the diagnostics of the context.</summary>
    /// <param name="rootDirectory">The folder that was scanned.</param>
    /// <param name="repositoryRoot">The last parent folder where a lock file can be: the root of the Git repository that contains <paramref name="rootDirectory"/>, or <paramref name="rootDirectory"/>.</param>
    public abstract Task UpdateLockFileAsync(FullPath rootDirectory, FullPath repositoryRoot, IEnumerable<Dependency> updatedDependencies, CancellationToken cancellationToken);

    protected abstract bool IsSupported(Dependency dependency);

    /// <summary>Finds a file in a folder or its parents, without leaving <paramref name="repositoryRoot"/>.</summary>
    protected static FullPath TryFindFileInParents(FullPath directory, FullPath repositoryRoot, string relativePath)
    {
        while (!directory.IsEmpty && (directory == repositoryRoot || directory.IsChildOf(repositoryRoot)))
        {
            var filePath = directory / relativePath;
            if (File.Exists(filePath))
                return filePath;

            directory = directory.Parent;
        }

        return FullPath.Empty;
    }

    protected async Task RunLockFileCommandAsync(FullPath lockFile, string fileName, string[] arguments, FullPath? workingDirectory, CancellationToken cancellationToken)
    {
        var process = ProcessWrapper.Create(fileName)
            .WithArguments(arguments)
            .WithValidation(ProcessValidationMode.None)
            .WithProcessFactory(Context.Services.ProcessFactory);
        if (workingDirectory is not null)
        {
            process = process.WithWorkingDirectory(workingDirectory.Value);
        }

        try
        {
            var result = await process.ExecuteBufferedAsync(cancellationToken);
            if (!result.ExitCode.IsSuccess)
            {
                Context.Diagnostics.ReportFailure($"Unable to update lock file '{lockFile}': '{fileName}' exited with code {result.ExitCode}\n{result.Output}");
            }
        }
        catch (Win32Exception ex)
        {
            Context.Diagnostics.ReportFailure($"Unable to run '{fileName}' to update lock file '{lockFile}': {ex.Message}");
        }
    }
}
