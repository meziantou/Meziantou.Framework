using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Meziantou.Framework.Collections;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Meziantou.Framework.ResxSourceGenerator;

internal static class ResxGeneratorCommon
{
    internal static bool IsResxFile(AdditionalText file)
    {
        return file.Path.EndsWith(".resx", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsNetFramework(Compilation compilation)
    {
        // The other frameworks declare the type in System.Runtime or netstandard
        return compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly?.Name is "mscorlib";
    }

    /// <summary>
    /// Groups the files by resource: (a.resx, a.en.resx, a.en-us.resx), (b.resx, b.en-us.resx). The neutral file comes first.
    /// </summary>
    internal static ImmutableArray<ResxGroup> GetResxGroups(IEnumerable<ResxInput> files, ResxGlobalOptions globalOptions)
    {
        var hintNames = new UniqueNameSet(StringComparer.OrdinalIgnoreCase);
        var result = ImmutableArray.CreateBuilder<ResxGroup>();
        foreach (var group in files
            .Select(file => (File: file, ResourcePath: GetResourcePath(file)))
            .GroupBy(item => item.ResourcePath, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var orderedFiles = group
                .OrderBy(item => IsNeutral(item.File, item.ResourcePath) ? 0 : 1)
                .ThenBy(item => item.File.Content.Path, StringComparer.Ordinal)
                .ToArray();

            var resourcePath = orderedFiles[0].ResourcePath;
            var projectDir = GetMetadataValue(orderedFiles.Select(item => item.File.Options.ProjectDir)) ?? globalOptions.ProjectDir ?? "";
            result.Add(new ResxGroup(
                resourcePath,
                hintNames.Add(ComputeHintName(projectDir, resourcePath)) + ".resx.g.cs",
                globalOptions,
                orderedFiles.Select(item => item.File).ToImmutableEquatableArray()));
        }

        return result.ToImmutable();

        static bool IsNeutral(ResxInput file, string resourcePath) => GetPathWithoutExtension(file.Content.Path).Length == resourcePath.Length;
        static string? GetMetadataValue(IEnumerable<string?> values) => values.FirstOrDefault(value => value is not null);
    }

    internal static ResxFileOptions GetFileOptions(AnalyzerConfigOptions options)
    {
        // Keep in sync with the build/Meziantou.Framework.ResxSourceGenerator.props file
        return new ResxFileOptions(
            RootNamespace: Get("RootNamespace"),
            ProjectDir: Get("ProjectDir"),
            Namespace: Get("Namespace"),
            DefaultResourceName: Get("DefaultResourceName"),
            ResourceName: Get("ResourceName"),
            ClassName: Get("ClassName"),
            Visibility: Get("Visibility"),
            GenerateKeyNamesType: Get("GenerateKeyNamesType"),
            GenerateResourcesType: Get("GenerateResourcesType"),
            WithCulture: Get("WithCulture"),
            Culture: Get("Culture"));

        // An unset metadata is reported as an empty value, so it must not be considered as a different value
        string? Get(string name) => options.TryGetValue("build_metadata.AdditionalFiles." + name, out var value) && !string.IsNullOrEmpty(value) ? value : null;
    }

    internal static ResxGlobalOptions GetGlobalOptions(AnalyzerConfigOptions options)
    {
        return new ResxGlobalOptions(
            RootNamespace: Get("RootNamespace"),
            ProjectDir: Get("ProjectDir"),
            DefaultResourcesNamespace: Get("DefaultResourcesNamespace"),
            DefaultResourcesVisibility: Get("DefaultResourcesVisibility"));

        string? Get(string name) => options.TryGetValue("build_property." + name, out var value) && !string.IsNullOrEmpty(value) ? value : null;
    }

    /// <summary>
    /// Computes the values used to generate the code of a resource.
    /// </summary>
    /// <returns><see langword="null"/> when a file or a metadata is not valid.</returns>
    internal static ResxGroupSettings? GetSettings(ResxGroup group, string? assemblyName, ResxDiagnosticReporter? report)
    {
        var hasError = false;

        // The names are the ones of the metadata and of the properties, as the diagnostics give them to the user
        var rootNamespaceConfiguration = GetMetadataValue("RootNamespace", static options => options.RootNamespace) ?? group.GlobalOptions.RootNamespace;
        var projectDirConfiguration = GetMetadataValue("ProjectDir", static options => options.ProjectDir) ?? group.GlobalOptions.ProjectDir;
        var namespaceMetadata = GetMetadataValue("Namespace", static options => options.Namespace);
        var defaultResourceNameConfiguration = GetMetadataValue("DefaultResourceName", static options => options.DefaultResourceName);
        var resourceNameConfiguration = GetMetadataValue("ResourceName", static options => options.ResourceName);
        var classNameConfiguration = GetMetadataValue("ClassName", static options => options.ClassName);
        var visibilityConfiguration = GetMetadataValue("Visibility", static options => options.Visibility) ?? group.GlobalOptions.DefaultResourcesVisibility;
        var generateKeyNamesTypeConfiguration = GetMetadataValue("GenerateKeyNamesType", static options => options.GenerateKeyNamesType);
        var generateResourcesTypeConfiguration = GetMetadataValue("GenerateResourcesType", static options => options.GenerateResourcesType);

        var rootNamespace = rootNamespaceConfiguration ?? assemblyName ?? "";
        var projectDir = projectDirConfiguration ?? "";

        var namespaceConfiguration = namespaceMetadata ?? group.GlobalOptions.DefaultResourcesNamespace;
        string? ns;
        if (namespaceConfiguration is null)
        {
            ns = CSharpText.ToNamespace(ComputeNamespace(rootNamespace, projectDir, group.ResourcePath) ?? rootNamespace);
        }
        else
        {
            ns = CSharpText.ParseNamespace(namespaceConfiguration);
            if (ns is null)
            {
                ReportInvalidName(namespaceConfiguration, namespaceMetadata is null ? "DefaultResourcesNamespace" : "Namespace");
            }
        }

        string? className;
        if (classNameConfiguration is null)
        {
            className = CSharpText.ToIdentifier(Path.GetFileName(group.ResourcePath));
        }
        else
        {
            className = CSharpText.ParseIdentifier(classNameConfiguration);
            if (className is null)
            {
                ReportInvalidName(classNameConfiguration, "ClassName");
            }
        }

        var defaultResourceName = defaultResourceNameConfiguration ?? ComputeResourceName(rootNamespace, projectDir, group.ResourcePath);
        var resourceName = resourceNameConfiguration ?? defaultResourceName;
        var generateResourcesType = ParseBoolean(generateResourcesTypeConfiguration, defaultValue: true);
        if (resourceName is null && generateResourcesType)
        {
            hasError = true;
            report?.Invoke(ResxGeneratorAnalyzer.InvalidPropertiesForResourceName, group.Files[0].Content.Path, default, group.Files[0].Content.Path);
        }

        foreach (var file in group.Files)
        {
            if (file.Content.Error is { } error)
            {
                hasError = true;
                report?.Invoke(ResxGeneratorAnalyzer.InvalidResx, file.Content.Path, error.Position, file.Content.Path, error.Message);
            }
        }

        if (hasError)
            return null;

        return new ResxGroupSettings(
            RootNamespace: rootNamespace,
            Namespace: string.IsNullOrEmpty(ns) ? null : ns,
            ClassName: className!,
            DefaultResourceName: defaultResourceName,
            ResourceName: resourceName,
            Visibility: string.Equals(visibilityConfiguration, "public", StringComparison.OrdinalIgnoreCase) ? "public" : "internal",
            GenerateKeyNamesType: ParseBoolean(generateKeyNamesTypeConfiguration, defaultValue: true),
            GenerateResourcesType: generateResourcesType,
            Files: string.Join(", ", group.Files.Select(file => GetProjectRelativePath(projectDir, file.Content.Path).Replace('\\', '/'))));

        string? GetMetadataValue(string name, Func<ResxFileOptions, string?> getValue)
        {
            string? result = null;
            foreach (var file in group.Files)
            {
                var value = getValue(file.Options);
                if (value is null)
                    continue;

                if (result is not null && value != result)
                {
                    hasError = true;
                    report?.Invoke(ResxGeneratorAnalyzer.InconsistentProperties, file.Content.Path, default, name, file.Content.Path);
                    return null;
                }

                result = value;
            }

            return result;
        }

        void ReportInvalidName(string value, string propertyName)
        {
            hasError = true;
            report?.Invoke(ResxGeneratorAnalyzer.InvalidName, group.Files[0].Content.Path, default, value, propertyName, group.Files[0].Content.Path);
        }
    }

    /// <summary>
    /// Merges the entries of the files of a resource. The localized texts do not change the generated members, except to
    /// add the arguments that they need.
    /// </summary>
    internal static List<ResxResource> GetResources(ResxGroup group, bool isNetFramework, ResxDiagnosticReporter? report)
    {
        var resources = new Dictionary<string, ResxResource>(StringComparer.Ordinal);
        var invalidFormats = new List<(ResxResource Resource, ResxEntry Entry, string Path, FormatStringKind Kind)>();
        foreach (var file in group.Files)
        {
            var path = file.Content.Path;
            foreach (var entry in file.Content.Entries)
            {
                if (resources.TryGetValue(entry.Name, out var resource))
                {
                    if (resource.Parameters.Length == 0)
                    {
                        resource.Parameters = entry.Parameters;
                    }
                }
                else
                {
                    // The neutral file is the first one, so the value, the type and the comment are its own when it has the resource
                    resource = new ResxResource(entry);
                    resources.Add(entry.Name, resource);
                    if (!entry.IsText)
                    {
                        resource.TypeName = CSharpText.ParseAssemblyQualifiedTypeName(entry.DeclaredTypeName);
                        if (resource.TypeName is null)
                        {
                            report?.Invoke(ResxGeneratorAnalyzer.InvalidType, path, entry.Position, entry.DeclaredTypeName, entry.Name, path);
                        }
                    }
                }

                // The text of a file reference is not known
                if (!resource.Entry.IsText || resource.Entry.IsFileRef || !entry.IsText || entry.IsFileRef || entry.Value is null)
                    continue;

                var format = FormatStringParser.Parse(entry.Value, isNetFramework);
                if (format.Kind is FormatStringKind.Valid)
                {
                    resource.ArgumentCount = Math.Max(resource.ArgumentCount, format.ArgumentCount);
                    continue;
                }

                invalidFormats.Add((resource, entry, path, format.Kind));

                // Formatting the neutral text always throws, whatever the localized ones are
                if (ReferenceEquals(resource.Entry, entry))
                {
                    resource.IsFormat = false;
                }
            }
        }

        foreach (var (resource, entry, path, kind) in invalidFormats)
        {
            // Many texts have braces and are not format strings, but a Format method throws for them. All the files must be
            // read to know whether there is one, as any language can add arguments.
            if (kind is FormatStringKind.NotAFormat && !resource.HasFormatMethod)
                continue;

            var reason = kind is FormatStringKind.TooManyArguments
                ? $"the index of an argument is greater than {(FormatStringParser.MaxArgumentCount - 1).ToString(CultureInfo.InvariantCulture)}"
                : "a brace is not closed or not escaped";
            report?.Invoke(ResxGeneratorAnalyzer.InvalidFormat, path, entry.Position, entry.Name, path, reason);
        }

        return [.. resources.Values.OrderBy(resource => resource.Entry.Name, StringComparer.Ordinal)];
    }

    private static bool ParseBoolean(string? value, bool defaultValue)
    {
        if (bool.TryParse(value, out var result))
            return result;
        return defaultValue;
    }

    private static string? ComputeResourceName(string rootNamespace, string projectDir, string resourcePath)
    {
        if (TryGetFullDirectoryPath(projectDir) is not string fullProjectDir)
            return Path.GetFileNameWithoutExtension(resourcePath);

        var fullResourcePath = Path.GetFullPath(resourcePath);

        if (fullProjectDir == fullResourcePath)
            return rootNamespace;

        if (fullResourcePath.StartsWith(fullProjectDir, StringComparison.Ordinal))
        {
            var relativePath = fullResourcePath[fullProjectDir.Length..];
            return rootNamespace + '.' + relativePath.Replace('/', '.').Replace('\\', '.');
        }

        return Path.GetFileNameWithoutExtension(resourcePath);
    }

    private static string? ComputeNamespace(string rootNamespace, string projectDir, string resourcePath)
    {
        if (TryGetFullDirectoryPath(projectDir) is not string fullProjectDir)
            return null;

        // A path that is the root of the drive has no directory
        var fullPath = Path.GetFullPath(resourcePath);
        var fullResourcePath = EnsureEndSeparator(Path.GetDirectoryName(fullPath) ?? fullPath);

        if (fullProjectDir == fullResourcePath)
            return rootNamespace;

        if (fullResourcePath.StartsWith(fullProjectDir, StringComparison.Ordinal))
        {
            var relativePath = fullResourcePath[fullProjectDir.Length..];
            return rootNamespace + '.' + relativePath.Replace('/', '.').Replace('\\', '.').TrimEnd('.');
        }

        return null;
    }

    /// <summary>
    /// Gets the path relative to the project, or the name of a file that is not in the folder of the project. An absolute
    /// path in the generated code would make the build depend on the folder of the project.
    /// </summary>
    private static string GetProjectRelativePath(string projectDir, string path)
    {
        var fullProjectDir = TryGetFullDirectoryPath(projectDir);
        var fullPath = Path.GetFullPath(path);
        return fullProjectDir is not null && fullPath.StartsWith(fullProjectDir, StringComparison.Ordinal)
            ? fullPath[fullProjectDir.Length..]
            : Path.GetFileName(path);
    }

    /// <summary>
    /// Computes the base name of the generated file. Two resx files can share the same file name, so the path
    /// relative to the project is used to keep the name unique within the generator.
    /// </summary>
    private static string ComputeHintName(string projectDir, string resourcePath)
    {
        var name = GetProjectRelativePath(projectDir, resourcePath);
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            sb.Append(c switch
            {
                '/' or '\\' => '.',
                // Characters allowed in a hint name (Microsoft.CodeAnalysis.AdditionalSourcesCollection)
                '.' or ',' or '-' or '_' or ' ' or '(' or ')' or '[' or ']' => c,
                _ when char.IsLetterOrDigit(c) => c,
                _ => '_',
            });
        }

        return sb.ToString();
    }

    /// <summary>
    /// Resolves a directory to a rooted path ending with a separator, or returns <see langword="null"/> when the
    /// value cannot be one. The project directory is unset in projects that reference the analyzer directly
    /// instead of importing the props shipped in the package.
    /// </summary>
    private static string? TryGetFullDirectoryPath(string directory)
    {
        if (string.IsNullOrEmpty(directory))
            return null;

        try
        {
            return EnsureEndSeparator(Path.GetFullPath(directory));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string EnsureEndSeparator(string path)
    {
        if (path[^1] == Path.DirectorySeparatorChar)
            return path;

        return path + Path.DirectorySeparatorChar;
    }

    // Matches the shape of a BCP-47 culture name: a 2 or 3 letter language, an optional 4 letter script,
    // and an optional region that is either 2 letters or 3 digits (zh, fil, zh-Hans, fr-FR, sr-Latn-RS, es-419).
    // The shape is checked instead of asking CultureInfo so that grouping does not depend on the ICU version
    // of the machine running the compiler.
    private const string CultureNamePattern = "^[a-zA-Z]{2,3}(-[a-zA-Z]{4})?(-([a-zA-Z]{2}|[0-9]{3}))?$";

    private static string GetPathWithoutExtension(string path)
    {
        return Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>
    /// Gets the path of the resource a file belongs to: the path of the file, without its extension and its culture.
    /// </summary>
    private static string GetResourcePath(ResxInput file)
    {
        var pathWithoutExtension = GetPathWithoutExtension(file.Content.Path);

        // MSBuild decides which files are localized, as it embeds them in the satellite assemblies: "Messages.Web.resx"
        // has the shape of a localized file, but it is a neutral resource
        if (bool.TryParse(file.Options.WithCulture, out var withCulture))
        {
            var suffix = "." + file.Options.Culture;
            return withCulture && suffix.Length > 1 && pathWithoutExtension.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                ? pathWithoutExtension[..^suffix.Length]
                : pathWithoutExtension;
        }

        var indexOf = pathWithoutExtension.LastIndexOf('.', StringComparison.Ordinal);
        if (indexOf < 0)
            return pathWithoutExtension;

        return Regex.IsMatch(pathWithoutExtension[(indexOf + 1)..], CultureNamePattern, RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
            ? pathWithoutExtension[0..indexOf]
            : pathWithoutExtension;
    }
}
