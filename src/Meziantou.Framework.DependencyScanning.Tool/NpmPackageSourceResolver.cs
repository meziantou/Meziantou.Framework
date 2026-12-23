using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.DependencyScanning.Tool;

internal static partial class NpmPackageSourceResolver
{
    private const string RegistryKey = "registry";
    private const string ScopedRegistrySuffix = ":registry";

    private static readonly (string Name, string Scheme)[] CredentialNames = [("_authToken", "Bearer"), ("_auth", "Basic")];

    /// <summary>Resolves the registry of a package, preferring the registry declared next to the dependency, such as by a plugin marketplace, over the .npmrc files.</summary>
    public static NpmPackageSource Resolve(FullPath dependencyFile, string packageName, string? declaredRegistry, ConfigurationFilePolicy policy)
    {
        return Resolve(EnumerateNpmrcFiles(dependencyFile.Parent).Reverse().Select(static file => (file, File.ReadLines(file))), packageName, declaredRegistry, policy);
    }

    /// <summary>Resolves the registry of a package from the content of the .npmrc files, the ones of the parent folders first.</summary>
    internal static NpmPackageSource Resolve(IEnumerable<(FullPath Path, IEnumerable<string> Lines)> npmrcFiles, string packageName, string? declaredRegistry, ConfigurationFilePolicy policy)
    {
        var configuration = new Dictionary<string, NpmrcValue>(StringComparer.Ordinal);
        foreach (var (path, lines) in npmrcFiles)
        {
            ParseNpmrcFile(path, lines, policy, configuration);
        }

        var packageUri = new Uri(ResolveRegistry(configuration, packageName, declaredRegistry), packageName);
        var (authorization, credentialsError) = ResolveCredentials(configuration, packageUri);
        return new NpmPackageSource(packageUri, authorization, credentialsError);
    }

    private static Uri ResolveRegistry(Dictionary<string, NpmrcValue> configuration, string packageName, string? declaredRegistry)
    {
        if (!string.IsNullOrWhiteSpace(declaredRegistry) && Uri.TryCreate(declaredRegistry.EndsWith('/', StringComparison.Ordinal) ? declaredRegistry : declaredRegistry + "/", UriKind.Absolute, out var registry))
            return registry;

        if (TryGetScope(packageName) is { } scope && configuration.TryGetValue(GetScopedRegistryKey(scope), out var scopedRegistry))
            return NormalizeRegistry(scopedRegistry);

        if (configuration.TryGetValue(RegistryKey, out var defaultRegistry))
            return NormalizeRegistry(defaultRegistry);

        return new Uri("https://registry.npmjs.org/");
    }

    /// <summary>
    /// Finds the credentials of a URL as npm does: a credential belongs to a host and a path, such as
    /// <c>//example.com/npm/:_authToken</c>, and the one with the longest path is used.
    /// </summary>
    private static (AuthenticationHeaderValue? Authorization, string? Error) ResolveCredentials(Dictionary<string, NpmrcValue> configuration, Uri uri)
    {
        var location = "//" + uri.Authority + uri.AbsolutePath;
        while (location.Length > 2)
        {
            foreach (var (name, scheme) in CredentialNames)
            {
                if (!configuration.TryGetValue(location + ":" + name, out var value))
                    continue;

                return value.Error is null
                    ? (new AuthenticationHeaderValue(scheme, value.Value), null)
                    : (null, $"The credentials of '{location}' are not sent because {value.Error}");
            }

            // The credentials can be declared for '//host/path/' and for '//host/path'
            location = location.EndsWith('/', StringComparison.Ordinal) ? location[..^1] : location[..(location.LastIndexOf('/', StringComparison.Ordinal) + 1)];
        }

        return (null, null);
    }

    private static IEnumerable<FullPath> EnumerateNpmrcFiles(FullPath startDirectory)
    {
        var current = startDirectory;
        while (!current.IsEmpty)
        {
            var npmrc = current / ".npmrc";
            if (File.Exists(npmrc))
            {
                yield return npmrc;
            }

            current = current.Parent;
        }
    }

    private static void ParseNpmrcFile(FullPath filePath, IEnumerable<string> lines, ConfigurationFilePolicy policy, Dictionary<string, NpmrcValue> configuration)
    {
        foreach (var line in lines)
        {
            var span = line.AsSpan().Trim();
            if (span.IsEmpty || span[0] is '#' or ';')
                continue;

            var index = span.IndexOf('=');
            if (index <= 0)
                continue;

            var key = span[..index].Trim().ToString();
            var value = span[(index + 1)..].Trim().ToString();
            if ((value.Length >= 2 && value[0] == '"' && value[^1] == '"') || (value.Length >= 2 && value[0] == '\'' && value[^1] == '\''))
            {
                value = value[1..^1];
            }

            // npm replaces the variables of the names too, for instance to declare the credentials of a host that is in a variable
            var expandedKey = ExpandEnvironmentVariables(key, filePath, policy);
            if (expandedKey.Error is not null)
                continue;

            var normalizedKey = NormalizeKey(expandedKey.Value);
            var expandedValue = ExpandEnvironmentVariables(value, filePath, policy);
            if (expandedValue.Error is null && string.IsNullOrWhiteSpace(expandedValue.Value))
            {
                // An empty value removes the one of the parent folders
                configuration.Remove(normalizedKey);
            }
            else
            {
                configuration[normalizedKey] = expandedValue;
            }
        }
    }

    private static string NormalizeKey(string key)
    {
        if (key.Equals(RegistryKey, StringComparison.OrdinalIgnoreCase))
            return RegistryKey;

        if (key.EndsWith(ScopedRegistrySuffix, StringComparison.OrdinalIgnoreCase))
        {
            var scope = key[..^ScopedRegistrySuffix.Length];
            return GetScopedRegistryKey(scope.StartsWith('@', StringComparison.Ordinal) ? scope : "@" + scope);
        }

        return key;
    }

    // The case of the scopes is ignored on Windows
    private static string GetScopedRegistryKey(string scope) => (OperatingSystem.IsWindows() ? scope.ToUpperInvariant() : scope) + ScopedRegistrySuffix;

    /// <summary>Replaces the variables of a value with the syntax of npm: <c>${NAME}</c>, and <c>${NAME?}</c> for a variable that is optional.</summary>
    private static NpmrcValue ExpandEnvironmentVariables(string value, FullPath filePath, ConfigurationFilePolicy policy)
    {
        var isRepositoryFile = policy.IsRepositoryFile(filePath);
        var notAllowedVariables = new List<string>();
        string? error = null;
        var result = EnvironmentVariableRegex.Replace(value, match =>
        {
            // An odd number of backslashes escapes the variable
            var escape = match.Groups["escape"].Value;
            if (escape.Length % 2 is 1)
                return match.Value[((escape.Length + 1) / 2)..];

            var name = match.Groups["name"].Value;
            if (isRepositoryFile && !policy.IsAllowedVariable(name))
            {
                notAllowedVariables.Add(name);
                return "";
            }

            var variable = Environment.GetEnvironmentVariable(name);
            if (variable is null && !match.Groups["optional"].Success)
            {
                error ??= $"the environment variable '{name}' that '{filePath}' uses is not set";
            }

            return escape[(escape.Length / 2)..] + variable;
        });

        if (notAllowedVariables.Count > 0)
        {
            error = ConfigurationFilePolicy.GetNotAllowedMessage([.. notAllowedVariables.Distinct(StringComparer.Ordinal)]);
        }

        return new NpmrcValue(result, error);
    }

    [GeneratedRegex(@"(?<!\\)(?<escape>\\*)\$\{(?<name>[^${}?]+)(?<optional>\?)?\}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EnvironmentVariableRegex { get; }

    private static string? TryGetScope(string packageName)
    {
        if (!packageName.StartsWith('@', StringComparison.Ordinal))
            return null;

        var index = packageName.IndexOf('/', StringComparison.Ordinal);
        if (index <= 1)
            return null;

        return packageName[..index];
    }

    private static Uri NormalizeRegistry(NpmrcValue value)
    {
        if (value.Error is not null)
            throw new InvalidOperationException($"The npm registry of the '.npmrc' files is not used because {value.Error}");

        var registry = value.Value;
        if (!registry.EndsWith('/', StringComparison.Ordinal))
        {
            registry += "/";
        }

        if (!Uri.TryCreate(registry, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException($"The npm registry '{value.Value}' of the '.npmrc' files is not a valid URL");

        return uri;
    }

    /// <param name="Value">The value, with its environment variables replaced.</param>
    /// <param name="Error">Why the value cannot be used, when it uses an environment variable that is not allowed or not set.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct NpmrcValue(string Value, string? Error);
}
