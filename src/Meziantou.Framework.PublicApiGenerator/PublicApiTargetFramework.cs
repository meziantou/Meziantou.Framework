using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.PublicApiGenerator;

internal static partial class PublicApiTargetFramework
{
    public static string GetTargetFrameworkFromAssembly(string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(assemblyPath);

        return PublicApiModelReader.ReadFile(assemblyPath, peReader =>
        {
            var metadataReader = MetadataModule.GetMetadataReader(peReader);
            var frameworkMoniker = GetFrameworkMonikerFromMetadata(metadataReader);
            if (string.IsNullOrEmpty(frameworkMoniker))
                throw new InvalidOperationException($"Cannot infer target framework from '{assemblyPath}'. Set AssemblySource.TargetFrameworkMoniker.");

            return ConvertFrameworkMonikerToTargetFramework(frameworkMoniker, GetTargetPlatformFromMetadata(metadataReader));
        });
    }

    public static string GetTargetFrameworkFromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var targetFrameworkAttribute = assembly.GetCustomAttribute<TargetFrameworkAttribute>();
        if (!string.IsNullOrEmpty(targetFrameworkAttribute?.FrameworkName))
        {
            return ConvertFrameworkMonikerToTargetFramework(targetFrameworkAttribute.FrameworkName, assembly.GetCustomAttribute<TargetPlatformAttribute>()?.PlatformName);
        }

        if (!string.IsNullOrEmpty(assembly.Location))
        {
            return GetTargetFrameworkFromAssembly(assembly.Location);
        }

        throw new InvalidOperationException($"Cannot infer target framework from assembly '{assembly.FullName}'. Set AssemblySource.TargetFrameworkMoniker.");
    }

    public static string ToTargetFramework(string targetFrameworkMoniker)
    {
        ArgumentException.ThrowIfNullOrEmpty(targetFrameworkMoniker);

        if (targetFrameworkMoniker.Contains(',', StringComparison.Ordinal))
        {
            return ConvertFrameworkMonikerToTargetFramework(targetFrameworkMoniker, targetPlatform: null);
        }

        return Normalize(targetFrameworkMoniker);
    }

    /// <summary>
    /// Gets a preprocessor condition for each target framework, which is only true for this target framework. It is the symbol of its version,
    /// followed by the symbols of the platforms when several target frameworks have the same version (e.g. <c>NET10_0 &amp;&amp; WINDOWS</c>).
    /// </summary>
    public static ImmutableArray<string> GetPreprocessorConditions(IReadOnlyList<string> targetFrameworks, string parameterName)
    {
        var items = targetFrameworks.Select(targetFramework =>
        {
            var normalizedTargetFramework = ToTargetFramework(targetFramework);
            if (!TryGetPreprocessorSymbol(normalizedTargetFramework, out var symbol, out var platform))
                throw new ArgumentException($"The target framework '{targetFramework}' is not supported when there are several assembly sources.", parameterName);

            return (TargetFramework: normalizedTargetFramework, Symbol: symbol, Platform: platform);
        }).ToArray();

        var conditions = ImmutableArray.CreateBuilder<string>(items.Length);
        foreach (var (targetFramework, symbol, platform) in items)
        {
            var others = items.Where(item => string.Equals(item.Symbol, symbol, StringComparison.Ordinal) && !string.Equals(item.TargetFramework, targetFramework, StringComparison.Ordinal)).ToArray();
            if (items.Count(item => string.Equals(item.Symbol, symbol, StringComparison.Ordinal)) != others.Length + 1)
                throw new ArgumentException($"Multiple assembly sources have the target framework '{targetFramework}'.", parameterName);

            if (others.Length == 0)
            {
                conditions.Add(symbol);
                continue;
            }

            string[] terms;
            if (platform is null)
            {
                // Two names of the same version (e.g. net10.0 and net10.0.1)
                if (others.Any(static item => item.Platform is null))
                    throw new ArgumentException($"The target framework '{targetFramework}' cannot be distinguished from another target framework: they define the same preprocessor symbols.", parameterName);

                terms = [symbol, .. others.Select(static item => "!" + ToPlatformSymbol(item.Platform)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            }
            else
            {
                // The SDK defines a symbol for the platform, and another one for the platform and its version
                var platformSymbol = ToPlatformSymbol(platform)!;
                var otherVersions = others.Where(item => string.Equals(ToPlatformSymbol(item.Platform), platformSymbol, StringComparison.Ordinal)).Select(static item => ToPlatformVersionSymbol(item.Platform!)).ToArray();
                if (otherVersions.Contains(ToPlatformVersionSymbol(platform), StringComparer.Ordinal))
                    throw new ArgumentException($"The target framework '{targetFramework}' cannot be distinguished from another target framework: they define the same preprocessor symbols.", parameterName);

                if (otherVersions.Length == 0)
                {
                    terms = [symbol, platformSymbol];
                }
                else if (ToPlatformVersionSymbol(platform) is { } platformVersionSymbol)
                {
                    terms = [symbol, platformVersionSymbol];
                }
                else
                {
                    terms = [symbol, platformSymbol, .. otherVersions.Select(static version => "!" + version).Order(StringComparer.Ordinal)];
                }
            }

            conditions.Add(string.Join(" && ", terms));
        }

        return conditions.MoveToImmutable();
    }

    private static bool TryGetPreprocessorSymbol(string targetFramework, out string symbol, out Match? platform)
    {
        var platformSeparatorIndex = targetFramework.IndexOf('-', StringComparison.Ordinal);
        if (platformSeparatorIndex >= 0)
        {
            platform = PlatformRegex().Match(targetFramework[(platformSeparatorIndex + 1)..]);
            return TryMapNetCoreOrDotNetSymbol(targetFramework[..platformSeparatorIndex], out symbol) && platform.Success;
        }

        platform = null;
        return TryMapNetCoreOrDotNetSymbol(targetFramework, out symbol) ||
               TryMapNetStandardSymbol(targetFramework, out symbol) ||
               TryMapNetFrameworkSymbol(targetFramework, out symbol);
    }

    private static string? ToPlatformSymbol(Match? platform) => platform?.Groups["name"].Value.ToUpperInvariant();

    private static string? ToPlatformVersionSymbol(Match platform)
    {
        var version = platform.Groups["version"].Value;

        // The target platform is Windows 7.0 when the version is not set
        if (version.Length == 0 && platform.Groups["name"].Value is "windows")
        {
            version = "7.0";
        }

        return version.Length == 0 ? null : ToPlatformSymbol(platform) + version.Replace('.', '_');
    }

    [GeneratedRegex(@"\A(?<name>[a-z]+)(?<version>[0-9]+(\.[0-9]+){0,3})?\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: -1)]
    private static partial Regex PlatformRegex();

    private static string Normalize(string targetFramework)
    {
        var normalized = targetFramework.Trim().ToLowerInvariant();
        var platformSeparatorIndex = normalized.IndexOf('-', StringComparison.Ordinal);
        if (platformSeparatorIndex < 0)
            return normalized;

        // Before .NET 5, it is not a platform but a profile (e.g. net40-client)
        var version = normalized[..platformSeparatorIndex].TrimEnd();
        if (!TryMapNetCoreOrDotNetSymbol(version, out var symbol) || symbol.StartsWith("NETCOREAPP", StringComparison.Ordinal))
            return version;

        return version + "-" + NormalizePlatform(normalized[(platformSeparatorIndex + 1)..]);
    }

    /// <summary>Gives the same name to the platforms that define the same preprocessor symbols (e.g. <c>windows</c> and <c>windows7.0</c>).</summary>
    private static string NormalizePlatform(string platform)
    {
        var match = PlatformRegex().Match(platform);
        if (!match.Success || !match.Groups["version"].Success)
            return platform;

        // As the .NET SDK, the versions have 2 parts, or 4 parts from Windows 10
        var name = match.Groups["name"].Value;
        var version = match.Groups["version"].Value;
        var isWindows10 = name is "windows" && int.TryParse(version.Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) && major >= 10;
        for (var i = version.Count(static character => character == '.') + 1; i < (isWindows10 ? 4 : 2); i++)
        {
            version += ".0";
        }

        return name is "windows" && version is "7.0" ? name : name + version;
    }

    private static bool IsVersioningAttribute(MetadataReader metadataReader, CustomAttribute customAttribute, string attributeName)
    {
        var constructor = customAttribute.Constructor;
        switch (constructor.Kind)
        {
            case HandleKind.MemberReference:
                {
                    var memberReference = metadataReader.GetMemberReference((MemberReferenceHandle)constructor);
                    var parent = memberReference.Parent;
                    if (parent.Kind == HandleKind.TypeReference)
                    {
                        var typeReference = metadataReader.GetTypeReference((TypeReferenceHandle)parent);
                        return string.Equals(metadataReader.GetString(typeReference.Namespace), "System.Runtime.Versioning", StringComparison.Ordinal)
                               && string.Equals(metadataReader.GetString(typeReference.Name), attributeName, StringComparison.Ordinal);
                    }

                    if (parent.Kind == HandleKind.TypeDefinition)
                    {
                        var typeDefinition = metadataReader.GetTypeDefinition((TypeDefinitionHandle)parent);
                        return string.Equals(metadataReader.GetString(typeDefinition.Namespace), "System.Runtime.Versioning", StringComparison.Ordinal)
                               && string.Equals(metadataReader.GetString(typeDefinition.Name), attributeName, StringComparison.Ordinal);
                    }

                    return false;
                }
            case HandleKind.MethodDefinition:
                {
                    var methodDefinition = metadataReader.GetMethodDefinition((MethodDefinitionHandle)constructor);
                    var declaringType = metadataReader.GetTypeDefinition(methodDefinition.GetDeclaringType());
                    return string.Equals(metadataReader.GetString(declaringType.Namespace), "System.Runtime.Versioning", StringComparison.Ordinal)
                           && string.Equals(metadataReader.GetString(declaringType.Name), attributeName, StringComparison.Ordinal);
                }
            default:
                return false;
        }
    }

    public static string? GetFrameworkMonikerFromMetadata(MetadataReader metadataReader) => GetAttributeValue(metadataReader, nameof(TargetFrameworkAttribute));

    /// <summary>Gets the platform of the target framework (e.g. <c>Windows10.0.19041.0</c>), or <see langword="null"/> when it has none.</summary>
    public static string? GetTargetPlatformFromMetadata(MetadataReader metadataReader) => GetAttributeValue(metadataReader, nameof(TargetPlatformAttribute));

    private static string? GetAttributeValue(MetadataReader metadataReader, string attributeName)
    {
        // The attribute is declared on the assembly, so a module without an assembly manifest has none
        if (!metadataReader.IsAssembly)
            return null;

        var assemblyDefinition = metadataReader.GetAssemblyDefinition();
        foreach (var customAttributeHandle in assemblyDefinition.GetCustomAttributes())
        {
            var customAttribute = metadataReader.GetCustomAttribute(customAttributeHandle);
            if (!IsVersioningAttribute(metadataReader, customAttribute, attributeName))
            {
                continue;
            }

            var blobReader = metadataReader.GetBlobReader(customAttribute.Value);
            if (blobReader.ReadUInt16() != 0x0001)
            {
                continue;
            }

            var value = blobReader.ReadSerializedString();
            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return null;
    }

    public static string? TryConvertFrameworkMonikerToTargetFramework(string frameworkMoniker, string? targetPlatform)
    {
        try
        {
            return ConvertFrameworkMonikerToTargetFramework(frameworkMoniker, targetPlatform);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string ConvertFrameworkMonikerToTargetFramework(string frameworkMoniker, string? targetPlatform)
    {
        ArgumentException.ThrowIfNullOrEmpty(frameworkMoniker);

        var frameworkName = new FrameworkName(frameworkMoniker);
        var identifier = frameworkName.Identifier;
        var version = frameworkName.Version;
        if (string.Equals(identifier, ".NETCoreApp", StringComparison.Ordinal))
        {
            if (version.Major >= 5)
            {
                var targetFramework = string.Create(CultureInfo.InvariantCulture, $"net{version.Major}.{GetVersionComponent(version.Minor)}");
                return string.IsNullOrWhiteSpace(targetPlatform) ? targetFramework : Normalize(targetFramework + "-" + targetPlatform);
            }

            return string.Create(CultureInfo.InvariantCulture, $"netcoreapp{version.Major}.{GetVersionComponent(version.Minor)}");
        }

        if (string.Equals(identifier, ".NETStandard", StringComparison.Ordinal))
        {
            return string.Create(CultureInfo.InvariantCulture, $"netstandard{version.Major}.{GetVersionComponent(version.Minor)}");
        }

        if (string.Equals(identifier, ".NETFramework", StringComparison.Ordinal))
        {
            var patch = version.Build > 0 ? version.Build.ToString(CultureInfo.InvariantCulture) : string.Empty;
            return string.Create(CultureInfo.InvariantCulture, $"net{version.Major}{GetVersionComponent(version.Minor)}{patch}");
        }

        throw new InvalidOperationException($"Unsupported target framework moniker '{frameworkMoniker}'. Set AssemblySource.TargetFrameworkMoniker to a supported value.");
    }

    private static bool TryMapNetCoreOrDotNetSymbol(string targetFramework, out string symbol)
    {
        symbol = string.Empty;
        if (targetFramework.StartsWith("netcoreapp", StringComparison.Ordinal))
        {
            if (!TryParseVersion(targetFramework["netcoreapp".Length..], out var netCoreMajor, out var netCoreMinor))
            {
                return false;
            }

            symbol = FormattableString.Invariant($"NETCOREAPP{netCoreMajor}_{netCoreMinor}");
            return true;
        }

        if (!targetFramework.StartsWith("net", StringComparison.Ordinal))
        {
            return false;
        }

        if (!TryParseVersion(targetFramework["net".Length..], out var netMajor, out var netMinor))
        {
            return false;
        }

        if (netMajor >= 5)
        {
            symbol = FormattableString.Invariant($"NET{netMajor}_{netMinor}");
            return true;
        }

        return false;
    }

    private static bool TryMapNetStandardSymbol(string targetFramework, out string symbol)
    {
        symbol = string.Empty;
        if (!targetFramework.StartsWith("netstandard", StringComparison.Ordinal))
        {
            return false;
        }

        if (!TryParseVersion(targetFramework["netstandard".Length..], out var major, out var minor))
        {
            return false;
        }

        symbol = FormattableString.Invariant($"NETSTANDARD{major}_{minor}");
        return true;
    }

    private static bool TryMapNetFrameworkSymbol(string targetFramework, out string symbol)
    {
        symbol = string.Empty;
        if (!targetFramework.StartsWith("net", StringComparison.Ordinal))
        {
            return false;
        }

        if (!TryParseVersion(targetFramework["net".Length..], out var major, out var minor, out var patch))
        {
            return false;
        }

        if (major >= 5)
        {
            return false;
        }

        symbol = patch > 0
            ? FormattableString.Invariant($"NET{major}{minor}{patch}")
            : FormattableString.Invariant($"NET{major}{minor}");
        return true;
    }

    private static bool TryParseVersion(string value, out int major, out int minor)
    {
        var result = TryParseVersion(value, out major, out minor, out _);
        return result;
    }

    private static bool TryParseVersion(string value, out int major, out int minor, out int patch)
    {
        major = 0;
        minor = 0;
        patch = 0;

        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var versionWithoutProfile = value;
        var profileSeparatorIndex = versionWithoutProfile.IndexOf('+', StringComparison.Ordinal);
        if (profileSeparatorIndex >= 0)
        {
            versionWithoutProfile = versionWithoutProfile[..profileSeparatorIndex];
        }

        if (versionWithoutProfile.Contains('.', StringComparison.Ordinal))
        {
            var parts = versionWithoutProfile.Split('.');
            if (parts.Length < 1 || parts.Length > 3)
            {
                return false;
            }

            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out major))
            {
                return false;
            }

            if (parts.Length > 1 && !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor))
            {
                return false;
            }

            if (parts.Length > 2 && !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch))
            {
                return false;
            }

            return true;
        }

        if (!int.TryParse(versionWithoutProfile, NumberStyles.None, CultureInfo.InvariantCulture, out var compactVersion))
        {
            return false;
        }

        if (compactVersion >= 100)
        {
            major = compactVersion / 100;
            minor = (compactVersion / 10) % 10;
            patch = compactVersion % 10;
            return true;
        }

        if (compactVersion >= 10)
        {
            major = compactVersion / 10;
            minor = compactVersion % 10;
            patch = 0;
            return true;
        }

        major = compactVersion;
        minor = 0;
        patch = 0;
        return true;
    }

    private static int GetVersionComponent(int component)
    {
        return component < 0 ? 0 : component;
    }
}
