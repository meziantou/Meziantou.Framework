using Meziantou.Framework.Versioning;

namespace Meziantou.Framework.DependencyScanning.Tool;

internal sealed class NpmVersioningStrategy : VersioningStrategy
{
    // The update keeps the prefix and replaces the version with the new one, so only the operators whose range still
    // contains the new version are supported. '>' would exclude it (">1.0.0" would become ">3.1.0", which no published
    // version satisfies), and '<' and '<=' set an upper bound on purpose, so these ranges are not updated.
    private static readonly string[] VersionPrefixes = ["~", "^", ">=", "="];

    public static NpmVersioningStrategy Instance { get; } = new();

    private NpmVersioningStrategy()
    {
    }

    public override bool IsSupportedVersion(string? version)
    {
        return TryGetSemanticVersion(version, out _, out _, out _);
    }

    public override int CompareVersions(string? x, string? y)
    {
        if (!TryGetSemanticVersion(x, out var left, out _, out _))
            throw new ArgumentException($"Version '{x}' is not a valid npm semantic version", nameof(x));

        if (!TryGetSemanticVersion(y, out var right, out _, out _))
            throw new ArgumentException($"Version '{y}' is not a valid npm semantic version", nameof(y));

        return left!.CompareTo(right);
    }

    public override bool IsCompatibleVersion(string? currentVersion, string candidateVersion)
    {
        if (!TryGetSemanticVersion(currentVersion, out var current, out _, out _))
            return false;

        if (!TryGetSemanticVersion(candidateVersion, out var candidate, out _, out _))
            return false;

        if (current is null || candidate is null)
            return false;

        if (candidate <= current)
            return false;

        if (!current.IsPrerelease && candidate.IsPrerelease)
            return false;

        if (candidate.IsPrerelease && current.IsPrerelease && (candidate.Major, candidate.Minor, candidate.Patch) != (current.Major, current.Minor, current.Patch))
            return false;

        return true;
    }

    public override string GetUpdateReferenceText(string? currentVersion, string newVersion)
    {
        if (!TryGetSemanticVersion(currentVersion, out _, out var currentPrefix, out var componentCount) || !TryGetSemanticVersion(newVersion, out var version, out _, out _))
            return newVersion;

        // '1' and '=1' mean '>=1.0.0 <2.0.0', but '2.0.0' and '=2.0.0' only mean this version. The number of components is
        // kept, so that the new text is still a range. The other operators make a range from a complete version.
        if (currentPrefix is null or "=" && componentCount < 3 && version is { IsPrerelease: false })
        {
            newVersion = componentCount is 1
                ? string.Create(CultureInfo.InvariantCulture, $"{version.Major}")
                : string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}");
        }

        return currentPrefix + newVersion;
    }

    private static bool TryGetSemanticVersion(string? value, out SemanticVersion? semanticVersion, out string? prefix, out int componentCount)
    {
        semanticVersion = null;
        prefix = null;
        componentCount = 0;

        if (string.IsNullOrEmpty(value))
            return false;

        if (TryParseVersion(value, out semanticVersion, out componentCount))
            return true;

        foreach (var knownPrefix in VersionPrefixes)
        {
            if (!value.StartsWith(knownPrefix, StringComparison.Ordinal))
                continue;

            var unprefixedVersion = value[knownPrefix.Length..];
            if (TryParseVersion(unprefixedVersion, out semanticVersion, out componentCount))
            {
                prefix = knownPrefix;
                return true;
            }
        }

        return false;
    }

    private static bool TryParseVersion(string value, out SemanticVersion? semanticVersion, out int componentCount)
    {
        if (value is ['v' or 'V', .. var suffix])
        {
            value = suffix;
        }

        // Ranges such as '^1.1' or '~7' omit components. Unlike Docker tags the shape is not preserved when
        // there is an operator: registry versions are always complete, and 'npm update --save' also writes the full version back.
        return PartialSemanticVersion.TryParse(value, out semanticVersion, out componentCount);
    }
}
