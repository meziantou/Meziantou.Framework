namespace Meziantou.Framework.DependencyScanning.Tool;

/// <param name="Versions">The versions of the package.</param>
/// <param name="LatestVersion">The version that the author recommends, such as the <c>latest</c> tag of npm, when the source has one.</param>
internal sealed record PackageVersionList(IReadOnlyList<PackageVersion> Versions, string? LatestVersion = null)
{
    public static PackageVersionList Empty { get; } = new([]);
}
