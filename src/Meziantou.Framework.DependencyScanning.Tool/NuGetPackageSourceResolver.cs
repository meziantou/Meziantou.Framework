using System.Xml;
using System.Xml.Linq;
using NuGet.Configuration;

namespace Meziantou.Framework.DependencyScanning.Tool;

internal static class NuGetPackageSourceResolver
{
    // The search pattern is matched case-sensitively on Unix, so 'NuGet.Config' would not match '*.config'.
    private static readonly EnumerationOptions ConfigFileEnumerationOptions = new() { MatchCasing = MatchCasing.CaseInsensitive };

    public static NuGetSourceResolution Resolve(FullPath dependencyFile, string packageName, ConfigurationFilePolicy policy)
    {
        // Only the configuration files in the folders above the dependency are considered. NuGet would also load
        // the user-wide and machine-wide files, but the tool must resolve the same sources whichever
        // machine it runs on.
        return Resolve(EnumerateConfigFiles(dependencyFile.Parent), packageName, policy);
    }

    /// <summary>Resolves the sources of a package from the configuration files, nearest first.</summary>
    internal static NuGetSourceResolution Resolve(List<string> configFiles, string packageName, ConfigurationFilePolicy policy)
    {
        if (configFiles.Count is 0)
            return new NuGetSourceResolution([], [], HasSourceMappings: false, []);

        var settings = LoadSettings(configFiles);
        var sourceProvider = new PackageSourceProvider(settings);
        var allSources = new List<PackageSource>();
        var skippedSources = new List<(string Name, string Message)>();
        foreach (var source in sourceProvider.LoadPackageSources())
        {
            if (!source.IsEnabled)
                continue;

            var notAllowedVariables = GetNotAllowedVariables(settings, source.Name, policy);
            if (notAllowedVariables.Length is 0)
            {
                allSources.Add(source);
            }
            else
            {
                skippedSources.Add((source.Name, $"The NuGet source '{source.Name}' is not used because {ConfigurationFilePolicy.GetNotAllowedMessage(notAllowedVariables)}"));
            }
        }

        // PackageSourceMapping is NuGet's own pattern matching, so the tool queries exactly the sources
        // a restore would. Matching a package against every source whose patterns happen to match would
        // send an internally-mapped package name to a wildcard-mapped public feed, which is exactly what
        // source mapping exists to prevent.
        var mapping = PackageSourceMapping.GetPackageSourceMapping(settings);
        if (!mapping.IsEnabled)
            return new NuGetSourceResolution(allSources, allSources, HasSourceMappings: false, [.. skippedSources.Select(static source => source.Message)]);

        var mappedNames = mapping.GetConfiguredPackageSources(packageName);
        var mappedSources = allSources.Where(source => IsMapped(source.Name)).ToArray();
        return new NuGetSourceResolution(mappedSources, allSources, HasSourceMappings: true, [.. skippedSources.Where(source => IsMapped(source.Name)).Select(static source => source.Message)]);

        bool IsMapped(string sourceName) => mappedNames.Contains(sourceName, StringComparer.OrdinalIgnoreCase);
    }

    private static ISettings LoadSettings(List<string> configFiles)
    {
        try
        {
            return Settings.LoadSettingsGivenConfigPaths(configFiles);
        }
        catch (KeyNotFoundException ex)
        {
            // NuGet reads the 'key' attribute of the duplicated elements of a section to report them, including the unknown elements that have none
            throw new NuGetConfigurationException($"A section has duplicated elements without a 'key' attribute in one of the NuGet configuration files: {string.Join(", ", configFiles)}", ex);
        }
    }

    /// <summary>
    /// Walks up from <paramref name="directory"/> and returns every NuGet configuration file, nearest first.
    /// That is the order <see cref="Settings.LoadSettingsGivenConfigPaths"/> expects: the closest file wins.
    /// </summary>
    private static List<string> EnumerateConfigFiles(FullPath directory)
    {
        var configFiles = new List<string>();
        var current = directory;
        while (!current.IsEmpty)
        {
            if (Directory.Exists(current))
            {
                // The file name is matched case-insensitively on every platform, the way NuGet does it,
                // so 'nuget.config' and 'NuGet.Config' both work on case-sensitive file systems. Sorted
                // because the enumeration order is undefined when a directory holds several casings.
                var matches = Directory.EnumerateFiles(current, "*.config", ConfigFileEnumerationOptions)
                    .Where(file => Path.GetFileName(file.AsSpan()).Equals(Settings.DefaultSettingsFileName, StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.Ordinal);

                configFiles.AddRange(matches);
            }

            current = current.Parent;
        }

        return configFiles;
    }

    /// <summary>
    /// Finds the environment variables that NuGet uses for the URL or the credentials of a source, and that the policy does not allow.
    /// A variable is allowed when the file that uses it and the file that sets the URL both belong to the user.
    /// </summary>
    private static string[] GetNotAllowedVariables(ISettings settings, string sourceName, ConfigurationFilePolicy policy)
    {
        var sources = GetItems<SourceItem>(settings, "packageSources").Where(item => string.Equals(item.Key, sourceName, StringComparison.OrdinalIgnoreCase)).ToArray();
        var isRepositorySource = sources.Any(IsRepositoryItem);

        var variables = sources
            .Where(item => isRepositorySource || IsRepositoryItem(item))
            .SelectMany(item => GetAttributeValues(item, "packageSources", element => string.Equals(GetAttribute(element, "key"), item.Key, StringComparison.Ordinal)))
            .Concat(GetItems<CredentialsItem>(settings, "packageSourceCredentials")
                .Where(item => string.Equals(item.ElementName, sourceName, StringComparison.OrdinalIgnoreCase))
                .Where(item => isRepositorySource || IsRepositoryItem(item))
                .SelectMany(item => GetAttributeValues(item, "packageSourceCredentials", element => string.Equals(XmlConvert.DecodeName(element.Name.LocalName), item.ElementName, StringComparison.Ordinal))))
            .SelectMany(GetEnvironmentVariables);

        // NuGet also reads the credentials of a source from a variable that has the name of the source
        var credentialsVariable = "NuGetPackageSourceCredentials_" + sourceName;
        if (isRepositorySource && Environment.GetEnvironmentVariable(credentialsVariable) is not null)
        {
            variables = variables.Append(credentialsVariable);
        }

        return [.. variables.Where(name => !policy.IsAllowedVariable(name)).Distinct(StringComparer.Ordinal)];

        bool IsRepositoryItem(SettingElement item) => item.ConfigPath is null || policy.IsRepositoryFile(FullPath.FromPath(item.ConfigPath));
    }

    private static IEnumerable<T> GetItems<T>(ISettings settings, string sectionName) => settings.GetSection(sectionName)?.Items.OfType<T>() ?? [];

    /// <summary>Reads the values of an item as they are written in its file. The API of NuGet only gives them with the environment variables replaced.</summary>
    private static IEnumerable<string> GetAttributeValues(SettingElement item, string sectionName, Func<XElement, bool> predicate)
    {
        if (item.ConfigPath is null)
            return [];

        // NuGet ignores the namespaces, and the case of the elements
        var document = XDocument.Load(item.ConfigPath);
        return document.Descendants()
            .Where(element => string.Equals(element.Parent?.Name.LocalName, sectionName, StringComparison.OrdinalIgnoreCase) && predicate(element))
            .SelectMany(static element => element.DescendantsAndSelf())
            .SelectMany(static element => element.Attributes())
            .Select(static attribute => attribute.Value);
    }

    private static string? GetAttribute(XElement element, string name)
    {
        return element.Attributes().FirstOrDefault(attribute => string.Equals(attribute.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value;
    }

    /// <summary>Gets the variables that <see cref="Environment.ExpandEnvironmentVariables(string)"/> can replace. A name that is not defined is not a variable, such as in <c>My%20Feed%20Name</c>.</summary>
    private static IEnumerable<string> GetEnvironmentVariables(string value)
    {
        // A '%' can be the end of a name and the start of the next one, so every pair is checked
        var parts = value.Split('%');
        for (var i = 1; i < parts.Length - 1; i++)
        {
            if (parts[i].Length > 0 && Environment.GetEnvironmentVariable(parts[i]) is not null)
                yield return parts[i];
        }
    }
}
