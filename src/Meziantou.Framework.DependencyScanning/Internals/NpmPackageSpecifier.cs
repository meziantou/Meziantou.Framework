using Meziantou.Framework.DependencyScanning.Locations;

namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>Reads the <c>name@specifier</c> values of the JavaScript package managers, such as <c>@scope/name@^1.0.0</c>.</summary>
internal static class NpmPackageSpecifier
{
    private const string AliasPrefix = "npm:";

    /// <summary>Gets the index of the <c>@</c> that follows a package name, which can start with one, as in <c>@scope/foo@1.0.0</c>.</summary>
    public static int IndexOfVersionSeparator(string value) => value.Length > 1 ? value.IndexOf('@', 1, StringComparison.Ordinal) : -1;

    /// <summary>Removes the version selector of a package, such as <c>@^1.0.0</c> in <c>@scope/foo@^1.0.0</c>.</summary>
    public static string RemoveVersionSelector(string value)
    {
        var index = IndexOfVersionSeparator(value);
        return index > 0 ? value[..index] : value;
    }

    /// <summary>Gets the package a pnpm override applies to, which is the last one of its path, such as <c>bar</c> in <c>foo@1>bar@^2</c>.</summary>
    /// <remarks>A <c>&gt;</c> that follows a space, <c>|</c> or <c>@</c> belongs to a range, as in <c>foo@>=1 &lt;2</c>, which is the rule of pnpm.</remarks>
    public static string GetPnpmOverridePackageName(string key)
    {
        for (var index = key.Length - 1; index > 0; index--)
        {
            if (key[index] is '>' && key[index - 1] is not (' ' or '|' or '@'))
                return RemoveVersionSelector(key[(index + 1)..]);
        }

        return RemoveVersionSelector(key);
    }

    /// <summary>Splits the value on the first <c>@</c> that does not start a scope.</summary>
    public static bool TrySplit(string value, [NotNullWhen(true)] out string? name, [NotNullWhen(true)] out string? specifier)
    {
        var index = IndexOfVersionSeparator(value);
        if (index <= 0)
        {
            name = null;
            specifier = null;
            return false;
        }

        name = value[..index];
        specifier = value[(index + 1)..];
        return true;
    }

    /// <summary>Gets the name of the install folder from the end of an install path, such as <c>@scope/b</c> in <c>a/@scope/b</c>.</summary>
    public static string GetFolderName(string path)
    {
        var index = path.LastIndexOf('/', StringComparison.Ordinal);
        if (index > 0)
        {
            var scopeIndex = path.LastIndexOf('/', index - 1, StringComparison.Ordinal);
            if (path[scopeIndex + 1] is '@')
                return path[(scopeIndex + 1)..];
        }

        return path[(index + 1)..];
    }

    /// <summary>Determines whether a version is one of the registry, which can be updated, rather than another kind of specifier.</summary>
    /// <remarks>
    /// Protocols (workspace:, catalog:, file:, link:, portal:, git+https:, github:, http(s)://...) and paths or GitHub shorthands (owner/repo#tag)
    /// are not registry versions, so they cannot be updated as such. Semver ranges never contain ':' or '/'. An override can also
    /// reference the version of a dependency, as in "$foo".
    /// </remarks>
    public static bool IsRegistryVersion(ReadOnlySpan<char> version) => !version.ContainsAny(':', '/') && !version.StartsWith('$');

    /// <summary>Reports a package declared with a range, an alias or another protocol, such as <c>"react": "^18.2.0"</c>.</summary>
    /// <param name="scanner">The scanner that found the package.</param>
    /// <param name="context">The context of the scanned file.</param>
    /// <param name="name">The name the package is declared with.</param>
    /// <param name="version">The version as written.</param>
    /// <param name="getLocation">Maps a (start, length) range of <paramref name="version"/> to a location.</param>
    public static void ReportDeclaredPackage(DependencyScanner scanner, ScanFileContext context, string name, string version, Func<int, int, Location?> getLocation)
    {
        // "alias": "npm:package@range" installs another package under the alias name
        if (version.StartsWith(AliasPrefix, StringComparison.Ordinal))
        {
            var aliased = version[AliasPrefix.Length..];
            var versionSeparator = aliased.LastIndexOf('@', StringComparison.Ordinal);
            if (versionSeparator > 0 && versionSeparator < aliased.Length - 1)
            {
                context.ReportDependency(scanner, aliased[..versionSeparator], aliased[(versionSeparator + 1)..], DependencyType.Npm,
                    nameLocation: new NonUpdatableLocation(context),
                    versionLocation: getLocation(AliasPrefix.Length + versionSeparator + 1, aliased.Length - versionSeparator - 1),
                    tags: [],
                    metadata: [KeyValuePair.Create<string, object?>("alias", name)]);
            }
            else if (aliased.Length > 0 && versionSeparator <= 0)
            {
                context.ReportDependency(scanner, aliased, version: null, DependencyType.Npm,
                    nameLocation: new NonUpdatableLocation(context),
                    versionLocation: null,
                    tags: [],
                    metadata: [KeyValuePair.Create<string, object?>("alias", name)]);
            }

            return;
        }

        context.ReportDependency(scanner, name, version, DependencyType.Npm,
            nameLocation: new NonUpdatableLocation(context),
            versionLocation: IsRegistryVersion(version) ? getLocation(0, version.Length) : new NonUpdatableLocation(context));
    }

    /// <summary>Reports a package of a lock file, whose name and version are not updatable.</summary>
    public static void ReportLockedPackage(DependencyScanner scanner, ScanFileContext context, string name, string version, string? alias)
    {
        context.ReportDependency(scanner, name, version, DependencyType.Npm,
            nameLocation: new NonUpdatableLocation(context),
            versionLocation: new NonUpdatableLocation(context),
            tags: [],
            metadata: alias is not null && !string.Equals(alias, name, StringComparison.Ordinal) ? [KeyValuePair.Create<string, object?>("alias", alias)] : []);
    }
}
