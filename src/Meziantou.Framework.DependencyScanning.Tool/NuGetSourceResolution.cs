using NuGet.Configuration;

namespace Meziantou.Framework.DependencyScanning.Tool;

/// <param name="PackageSources">The sources to search the package on.</param>
/// <param name="AllConfiguredSources">The sources of the configuration files that can be used, whatever the package.</param>
/// <param name="HasSourceMappings">Whether the configuration files map the packages to the sources.</param>
/// <param name="SkippedSources">For each source of the package that is not used because of the environment variables it reads, the message to show.</param>
internal sealed record NuGetSourceResolution(IReadOnlyList<PackageSource> PackageSources, IReadOnlyList<PackageSource> AllConfiguredSources, bool HasSourceMappings, IReadOnlyList<string> SkippedSources);
