namespace Meziantou.Framework.DependencyScanning.Tool;

internal sealed record PackageVersion(string Version, DateTime? PublishedDate)
{
    public bool IsDeprecated { get; init; }

    /// <summary>Gets the commit of a version that is a Git tag.</summary>
    public string? CommitSha { get; init; }
}
