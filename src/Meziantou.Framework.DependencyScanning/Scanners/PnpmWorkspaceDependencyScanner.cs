using Meziantou.Framework.DependencyScanning.Internals;
using Meziantou.Framework.Yaml.Nodes;
using static Meziantou.Framework.DependencyScanning.Internals.YamlParserUtilities;

namespace Meziantou.Framework.DependencyScanning.Scanners;

/// <summary>Scans <c>pnpm-workspace.yaml</c> files for the versions of the catalogs, which the <c>package.json</c> files use with <c>catalog:</c>, and for the overrides.</summary>
public sealed class PnpmWorkspaceDependencyScanner : DependencyScanner
{
    protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.Npm];

    protected override bool ShouldScanFileCore(CandidateFileContext context)
    {
        return context.HasFileName("pnpm-workspace.yaml", ignoreCase: false);
    }

    public override ValueTask ScanAsync(ScanFileContext context)
    {
        var yaml = LoadYamlFile(context);
        if (yaml is null)
            return ValueTask.CompletedTask;

        foreach (var document in yaml.Stream)
        {
            // https://pnpm.io/catalogs
            ScanVersions(yaml, GetProperty(document.Contents, "catalog", StringComparison.Ordinal), isOverride: false);
            if (GetProperty(document.Contents, "catalogs", StringComparison.Ordinal) is YamlMapping catalogs)
            {
                foreach (var catalog in catalogs)
                {
                    ScanVersions(yaml, catalog.Value, isOverride: false);
                }
            }

            // https://pnpm.io/settings#overrides
            ScanVersions(yaml, GetProperty(document.Contents, "overrides", StringComparison.Ordinal), isOverride: true);
        }

        return ValueTask.CompletedTask;
    }

    private void ScanVersions(YamlFile yaml, YamlNode? node, bool isOverride)
    {
        if (node is not YamlMapping versions)
            return;

        foreach (var (key, value) in versions)
        {
            var name = GetScalarValue(key);
            var version = GetScalarValue(value);
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(version))
                continue;

            if (isOverride)
            {
                // pnpm removes a dependency overridden with "-"
                name = NpmPackageSpecifier.GetPnpmOverridePackageName(name);
                if (name.Length is 0 || version is "-")
                    continue;
            }

            // Several packages can share a version with an anchor, and an alias of a whole catalog holds the same packages
            if (yaml.TryMarkAsReported(key, value))
            {
                NpmPackageSpecifier.ReportDeclaredPackage(this, yaml.Context, name, version, (start, length) => yaml.GetLocation(value, start, length));
            }
        }
    }
}
