using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Meziantou.Framework.DependencyScanning.Internals;
using Meziantou.Framework.DependencyScanning.Locations;

namespace Meziantou.Framework.DependencyScanning.Scanners;

/// <summary>Scans legacy packages.config and packages.&lt;project&gt;.config files for NuGet package dependencies.</summary>
public sealed partial class PackagesConfigDependencyScanner : DependencyScanner
{
    private const string AssemblyVersionMetadataName = "assemblyVersion";
    private const string AssemblyVersionLocationMetadataName = "assemblyVersionLocation";

    private static readonly XName PackageXName = XName.Get("package");
    private static readonly XName IdXName = XName.Get("id");
    private static readonly XName VersionXName = XName.Get("version");
    private static readonly XName IncludeXName = XName.Get("Include");
    private static readonly XName ProjectXName = XName.Get("Project");
    private static readonly XName ConditionXName = XName.Get("Condition");
    private static readonly XName TextXName = XName.Get("Text");

    private static readonly SearchValues<char> SegmentSeparators = SearchValues.Create("\\/'\";)");

    public bool SearchForReferencesInAssociatedCsprojFiles { get; set; } = true;

    protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.NuGet];

    protected override bool ShouldScanFileCore(CandidateFileContext context)
    {
        // A project can use packages.<project name>.config instead of packages.config, for instance when several projects share a directory
        return context.HasFileName("packages.config", ignoreCase: true)
            || (context.FileName.StartsWith("packages.", StringComparison.OrdinalIgnoreCase) && context.FileName.EndsWith(".config", StringComparison.OrdinalIgnoreCase) && context.FileName.Length > "packages..config".Length);
    }

    public override async ValueTask ScanAsync(ScanFileContext context)
    {
        var doc = await XmlUtilities.TryLoadDocumentAsync(context).ConfigureAwait(false);
        if (doc is null)
            return;

        var packages = new List<DependencyRoot>();
        foreach (var package in doc.Descendants(PackageXName))
        {
            var packageNameAttribute = package.Attribute(IdXName);
            var packageName = packageNameAttribute?.Value;
            var versionAttribute = package.Attribute(VersionXName);
            var version = versionAttribute?.Value;

            if (string.IsNullOrEmpty(packageName) || string.IsNullOrEmpty(version))
                continue;

            context.ReportDependency(this, packageName, version, DependencyType.NuGet,
                nameLocation: new XmlLocation(context.FileSystem, context.FullPath, package, packageNameAttribute),
                versionLocation: new XmlLocation(context.FileSystem, context.FullPath, package, versionAttribute));

            packages.Add(new DependencyRoot(packageName, version));
        }

        if (!SearchForReferencesInAssociatedCsprojFiles || packages.Count is 0)
            return;

        // A path is compared with all the packages at once, so the time does not depend on the number of packages times the number of paths
        var packageFolders = new Dictionary<string, DependencyRoot>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages)
        {
            packageFolders.TryAdd(package.Name + '.' + package.Version, package);
        }

        foreach (var project in await LoadAssociatedCsprojAsync(context).ConfigureAwait(false))
        {
            foreach (var (value, element, attribute) in project.Paths)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                foreach (var (package, index) in FindPackageFolders(value, packageFolders.GetAlternateLookup<ReadOnlySpan<char>>()))
                {
                    ReportPackageFolder(context, project.Path, value, element, attribute, package, index);
                }
            }
        }
    }

    private static async Task<IReadOnlyList<AssociatedProject>> LoadAssociatedCsprojAsync(ScanFileContext context)
    {
        var directory = Path.GetDirectoryName(context.FullPath);
        if (directory is null)
            return [];

        var result = new List<AssociatedProject>();
        foreach (var file in GetAssociatedProjectFiles(context, directory))
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            Stream stream;
            try
            {
                stream = context.FileSystem.OpenRead(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An unreadable project file (e.g. a dangling symbolic link) must not prevent reading the other ones
                continue;
            }

            try
            {
                var doc = await XmlUtilities.TryLoadDocumentWithoutClosingStream(stream, context.CancellationToken).ConfigureAwait(false);
                if (doc is null)
                    continue;

                result.Add(new AssociatedProject(file, doc));
            }
            finally
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }

        return result;
    }

    /// <summary>
    /// Gets the project files that use the scanned file. Like NuGet, a project uses packages.&lt;project name&gt;.config when it exists
    /// (spaces in the project name may be replaced by underscores), and packages.config otherwise.
    /// </summary>
    private static IEnumerable<string> GetAssociatedProjectFiles(ScanFileContext context, string directory)
    {
        // Updating a dependency writes to the project file, so the file must be one that the scan can read
        var projectFiles = ScannedDirectory.GetFiles(context, directory, "*proj")
            .Where(IsMsBuildProjectFile)
            .ToArray();
        if (projectFiles.Length == 0)
            return [];

        var configFileName = Path.GetFileName(context.FullPath);
        if (!configFileName.Equals("packages.config", StringComparison.OrdinalIgnoreCase))
        {
            var projectName = configFileName["packages.".Length..^".config".Length];
            return projectFiles.Where(file => IsPackagesConfigNameForProject(projectName, file));
        }

        var projectSpecificConfigNames = context.FileSystem.GetFiles(directory, "packages.*.config", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(name => name.Length > "packages..config".Length)
            .Select(name => name["packages.".Length..^".config".Length])
            .ToArray();
        return projectFiles.Where(file => !projectSpecificConfigNames.Any(projectName => IsPackagesConfigNameForProject(projectName, file)));

        static bool IsMsBuildProjectFile(string path)
        {
            var extension = Path.GetExtension(path);
            return extension.EndsWith("proj", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".pbxproj", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".vdproj", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsPackagesConfigNameForProject(string projectNameInConfigFileName, string projectPath)
        {
            var projectName = Path.GetFileNameWithoutExtension(projectPath);
            return projectName.Equals(projectNameInConfigFileName, StringComparison.OrdinalIgnoreCase)
                || projectName.Replace(' ', '_').Equals(projectNameInConfigFileName, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void ReportPackageFolder(ScanFileContext context, string projectPath, string value, XElement element, XAttribute? attribute, DependencyRoot package, int index)
    {
        // The name in the path is not updatable, but it tells whether the path still is the one of the package when the version is updated
        var nameLocation = new XmlLocation(context.FileSystem, projectPath, element, attribute, column: index, length: package.Name.Length);
        nameLocation.InitializeCurrentValue(value.Substring(index, package.Name.Length));
        context.TrackLocation(nameLocation);

        var versionLocation = new XmlLocation(context.FileSystem, projectPath, element, attribute, column: index + package.Name.Length + 1, length: package.Version.Length);
        versionLocation.LinkSibling(nameLocation);

        // The assembly version of the reference is not the package version, so it is reported as metadata. It is not
        // updated with the package version, as the assembly version of the new version of the package is unknown.
        KeyValuePair<string, object?>[] metadata = [];
        if (attribute is null && FindAssemblyVersion(context, projectPath, element.Parent?.Attribute(IncludeXName)) is var (assemblyVersionValue, assemblyVersionLocation))
        {
            metadata = [new(AssemblyVersionMetadataName, assemblyVersionValue), new(AssemblyVersionLocationMetadataName, assemblyVersionLocation)];
        }

        context.ReportDependency(this, package.Name, package.Version, DependencyType.NuGet, nameLocation: new NonUpdatableLocation(context), versionLocation, tags: [], metadata);
    }

    /// <summary>The paths of a project file that may contain the folder of a package.</summary>
    private sealed class AssociatedProject
    {
        public AssociatedProject(string path, XDocument document)
        {
            Path = path;

            // Item types and metadata names are case-insensitive, but MSBuild keywords such as Import, Target and Error are not
            foreach (var element in document.Descendants())
            {
                var name = element.Name.LocalName;
                if (name.Equals("HintPath", StringComparison.OrdinalIgnoreCase))
                {
                    if (element.Parent?.Name.LocalName.Equals("Reference", StringComparison.OrdinalIgnoreCase) is true)
                    {
                        Paths.Add((element.Value, element, null));
                    }
                }
                else if (name.Equals("Analyzer", StringComparison.OrdinalIgnoreCase))
                {
                    AddAttribute(element, IncludeXName);
                }
                else if (name is "Import")
                {
                    AddAttribute(element, ProjectXName);
                    AddAttribute(element, ConditionXName);
                }
                else if (name is "Error" && element.Parent?.Name.LocalName is "Target")
                {
                    AddAttribute(element, TextXName);
                    AddAttribute(element, ConditionXName);
                }
            }

            void AddAttribute(XElement element, XName attributeName)
            {
                if (element.Attribute(attributeName) is { } attribute)
                {
                    Paths.Add((attribute.Value, element, attribute));
                }
            }
        }

        public string Path { get; }
        public List<(string Value, XElement Element, XAttribute? Attribute)> Paths { get; } = [];
    }

    /// <summary>
    /// Finds the package folders, "&lt;id&gt;.&lt;version&gt;", in a path or in a condition. The folder name must be a whole path
    /// segment, so that package "Owin" 1.0 does not match the folder of package "Microsoft.Owin" 1.0. The first folder of each package is returned.
    /// </summary>
    private static List<(DependencyRoot Package, int Index)> FindPackageFolders(string value, Dictionary<string, DependencyRoot>.AlternateLookup<ReadOnlySpan<char>> packageFolders)
    {
        var result = new List<(DependencyRoot Package, int Index)>();
        HashSet<DependencyRoot>? packages = null;
        var start = 0;
        while (start < value.Length)
        {
            var length = value.AsSpan(start).IndexOfAny(SegmentSeparators);
            var end = length < 0 ? value.Length : start + length;

            // A closing parenthesis ends a property reference, as in $(SolutionDir)packages, but not a segment
            if ((end == value.Length || value[end] is not ')') && packageFolders.TryGetValue(value.AsSpan(start, end - start), out var package))
            {
                packages ??= [];
                if (packages.Add(package))
                {
                    result.Add((package, start));
                }
            }

            start = end + 1;
        }

        return result;
    }

    private static (string Version, Location Location)? FindAssemblyVersion(ScanFileContext context, string file, XAttribute? attribute)
    {
        if (attribute is null)
            return null;

        var match = VersionInAssemblyNameRegex().Match(attribute.Value);
        if (!match.Success || !Version.TryParse(match.Value, out _))
            return null;

        Debug.Assert(attribute.Parent is not null);
        return (match.Value, new AssemblyVersionXmlLocation(context.FileSystem, file, attribute.Parent, attribute, column: match.Index, length: match.Length));
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct DependencyRoot(string Name, string Version);

    [GeneratedRegex(@"(?<=,\s*Version\s*=\s*)[0-9]+(\.[0-9]+){1,3}(?![0-9.])", RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex VersionInAssemblyNameRegex();
}
