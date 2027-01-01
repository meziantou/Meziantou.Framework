using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.DependencyScanning.Internals;
using Meziantou.Framework.DependencyScanning.Locations;

namespace Meziantou.Framework.DependencyScanning.Scanners;

/// <summary>Scans npm package.json files for JavaScript package dependencies, including the Bun catalogs.</summary>
public sealed class NpmPackageJsonDependencyScanner : DependencyScanner
{
    private static readonly string[] DependencySectionPropertyNames =
    [
        "dependencies",
        "devDependencies",
        "peerDependencies",
        "optionalDependencies",
    ];


    protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.Npm];

    protected override bool ShouldScanFileCore(CandidateFileContext context)
    {
        return context.HasFileName("package.json", ignoreCase: false);
    }

    public override async ValueTask ScanAsync(ScanFileContext context)
    {
        try
        {
            var doc = await JsonNodeDocument.ParseAsync(context.Content, context.CancellationToken).ConfigureAwait(false);
            if (doc.GetRootObject() is not JsonObject root)
                return;

            foreach (var dependencySectionPropertyName in DependencySectionPropertyNames)
            {
                if (JsonNodeDocument.TryGetObject(root, dependencySectionPropertyName, out var deps))
                {
                    ScanDependencies(context, deps);
                }
            }

            ScanPackageManager(context, root);

            if (JsonNodeDocument.TryGetObject(root, "overrides", out var overrides))
            {
                ScanNpmOverrides(context, overrides);
            }

            if (JsonNodeDocument.TryGetObject(root, "resolutions", out var resolutions))
            {
                ScanOverrides(context, resolutions, GetYarnResolutionPackageName);
            }

            if (JsonNodeDocument.TryGetObject(root, "pnpm", out var pnpm) && JsonNodeDocument.TryGetObject(pnpm, "overrides", out var pnpmOverrides))
            {
                ScanOverrides(context, pnpmOverrides, NpmPackageSpecifier.GetPnpmOverridePackageName);
            }

            // https://bun.com/docs/pm/catalogs
            ScanCatalogs(context, root);
            if (JsonNodeDocument.TryGetObject(root, "workspaces", out var workspaces))
            {
                ScanCatalogs(context, workspaces);
            }
        }
        catch (JsonException ex)
        {
            context.ReportInvalidFile(ex);
        }
    }

    /// <summary>Scans the versions that the packages of a workspace use with <c>"react": "catalog:"</c>.</summary>
    private void ScanCatalogs(ScanFileContext context, JsonObject parent)
    {
        if (JsonNodeDocument.TryGetObject(parent, "catalog", out var catalog))
        {
            ScanDependencies(context, catalog);
        }

        if (JsonNodeDocument.TryGetObject(parent, "catalogs", out var catalogs))
        {
            foreach (var (_, value) in JsonNodeDocument.GetProperties(catalogs))
            {
                if (value is JsonObject namedCatalog)
                {
                    ScanDependencies(context, namedCatalog);
                }
            }
        }
    }

    private void ScanDependencies(ScanFileContext context, JsonObject deps)
    {
        foreach (var dep in deps)
        {
            if (dep.Value is null)
                continue;

            if (JsonNodeDocument.TryGetString(dep.Value, out var stringVersion))
            {
                ReportDependency(context, dep.Key, stringVersion, dep.Value);
            }
            else if (dep.Value is JsonObject dependencyObject)
            {
                if (JsonNodeDocument.TryGetProperty(dependencyObject, "version", out var versionNode) && versionNode is not null && JsonNodeDocument.TryGetString(versionNode, out var objectVersion))
                {
                    ReportDependency(context, dep.Key, objectVersion, versionNode);
                }
            }
        }
    }

    /// <summary>Scans <c>"packageManager": "pnpm@9.1.0+sha512.abc"</c>, the package manager Corepack installs.</summary>
    private void ScanPackageManager(ScanFileContext context, JsonObject root)
    {
        if (!JsonNodeDocument.TryGetProperty(root, "packageManager", out var node) || node is null || !JsonNodeDocument.TryGetString(node, out var value))
            return;

        var versionStart = NpmPackageSpecifier.IndexOfVersionSeparator(value);
        if (versionStart <= 0 || versionStart == value.Length - 1)
            return;

        versionStart++;
        if (!NpmPackageSpecifier.IsRegistryVersion(value.AsSpan(versionStart)))
        {
            // Corepack also accepts the URL of an archive, in which a '+' does not start a hash
            context.ReportDependency(this, value[..(versionStart - 1)], value[versionStart..], DependencyType.Npm,
                nameLocation: new NonUpdatableLocation(context),
                versionLocation: new NonUpdatableLocation(context));
            return;
        }

        var hashStart = value.IndexOf('+', versionStart, StringComparison.Ordinal);
        var versionEnd = hashStart < 0 ? value.Length : hashStart;
        if (versionEnd == versionStart)
            return;

        // Corepack checks the hash that follows the version, so a new version would not match it anymore
        context.ReportDependency(this, value[..(versionStart - 1)], value[versionStart..versionEnd], DependencyType.Npm,
            nameLocation: new NonUpdatableLocation(context),
            versionLocation: hashStart < 0 ? new JsonLocation(context, JsonNodeDocument.GetPath(node), versionStart, versionEnd - versionStart) : new NonUpdatableLocation(context));
    }

    /// <summary>Scans npm overrides, which nest: <c>"foo": { ".": "1.0.0", "bar": "2.0.0" }</c> overrides foo, and bar when foo depends on it.</summary>
    private void ScanNpmOverrides(ScanFileContext context, JsonObject overrides)
    {
        foreach (var (key, value) in JsonNodeDocument.GetProperties(overrides))
        {
            if (key is "." || value is null)
                continue;

            var packageName = NpmPackageSpecifier.RemoveVersionSelector(key);
            if (packageName.Length is 0)
                continue;

            if (JsonNodeDocument.TryGetString(value, out var version))
            {
                ReportDependency(context, packageName, version, value);
            }
            else if (value is JsonObject nestedOverrides)
            {
                if (JsonNodeDocument.TryGetProperty(nestedOverrides, ".", out var selfNode) && selfNode is not null && JsonNodeDocument.TryGetString(selfNode, out var selfVersion))
                {
                    ReportDependency(context, packageName, selfVersion, selfNode);
                }

                ScanNpmOverrides(context, nestedOverrides);
            }
        }
    }

    /// <summary>Scans a flat object whose keys select a package, such as Yarn resolutions or pnpm overrides.</summary>
    private void ScanOverrides(ScanFileContext context, JsonObject overrides, Func<string, string> getPackageName)
    {
        foreach (var (key, value) in JsonNodeDocument.GetProperties(overrides))
        {
            // pnpm removes a dependency overridden with "-"
            if (value is null || !JsonNodeDocument.TryGetString(value, out var version) || version is "-")
                continue;

            var packageName = getPackageName(key);
            if (packageName.Length is 0)
                continue;

            ReportDependency(context, packageName, version, value);
        }
    }

    private void ReportDependency(ScanFileContext context, string packageName, string version, JsonNode valueNode)
    {
        var valuePath = JsonNodeDocument.GetPath(valueNode);
        NpmPackageSpecifier.ReportDeclaredPackage(this, context, packageName, version,
            (start, length) => start is 0 && length == version.Length ? new JsonLocation(context, valuePath) : new JsonLocation(context, valuePath, start, length));
    }

    /// <summary>Gets the package a Yarn resolution applies to, which is the last one of its path, such as <c>c</c> in <c>a/**/@scope/b/c</c>.</summary>
    private static string GetYarnResolutionPackageName(string key)
    {
        var segments = key.Split('/');
        var name = segments.Length >= 2 && segments[^2].StartsWith('@', StringComparison.Ordinal) ? segments[^2] + "/" + segments[^1] : segments[^1];
        name = NpmPackageSpecifier.RemoveVersionSelector(name);
        return name is "**" or "*" ? "" : name;
    }
}
