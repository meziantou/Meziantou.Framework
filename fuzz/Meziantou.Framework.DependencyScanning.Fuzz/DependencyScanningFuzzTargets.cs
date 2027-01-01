using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Yaml;

namespace Meziantou.Framework.DependencyScanning.Fuzz;

/// <summary>
/// The default scanners scan a file of an in-memory repository. A scanner may only fail on a document it cannot parse
/// (<see cref="XmlException"/>, <see cref="JsonException"/>, <see cref="YamlException"/>); any other exception reported to
/// <see cref="ScannerOptions.OnFileScanFailed"/> is a failure. A dependency with a name or a version has a location for it,
/// the line of a location is in the file, and updating an updatable location to the value it holds succeeds and leaves
/// the file unchanged: otherwise the reported value is not at the reported location. Updating a location to another value
/// writes this value and nothing else, the updates of several locations of one scan give the same file in any order, the in-memory overloads, the dependency type filters, and the directory and file
/// list scans agree with the scan of the file, and an update the file cannot take is refused as documented. The version
/// is the resolved version when there is one, and the raw version otherwise, the version location is the resolved version
/// location, the raw version location holds the raw version, and the dependencies that share a version location, such as
/// the definition of a property, have the same version. The Python manifests only report exact versions, never a prefix
/// match such as 1.2.*.
/// </summary>
public static partial class DependencyScanningFuzzTargets
{
    private const string Root = "/repo";

    // Updating a location reads and rewrites the whole file, so only the first ones are checked
    private const int MaxCheckedUpdates = 32;

    // Each update to other values scans the file three times
    private const int MaxCheckedValueChanges = 8;

    // Each type is scanned twice: included, then excluded
    private const int MaxCheckedDependencyTypes = 4;

    // The characters that JSON strings and XML values escape
    private const string EscapedCharacters = "\"'<&> \t\n\\";

    private static readonly IReadOnlyList<DependencyScanner> DefaultScanners = new ScannerOptions().Scanners;

    private static readonly SearchValues<char> AsciiLetters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");
    private static readonly SearchValues<char> NameCharacters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._/");

    // Separates the files of a scenario that reads several files
    private static readonly byte[] FileSeparator = "\0--next-file--\0"u8.ToArray();

    /// <summary>The file the input is written to, and the other files that the scanners of this file read, filled from the rest of the input.</summary>
    private static readonly Scenario[] Scenarios =
    [
        new("Cargo.toml"),
        new("Cargo.lock"),
        new("composer.json"),
        new("composer.lock"),
        new("compose.yaml"),
        new("docker-compose.yml"),
        new("Dockerfile"),
        new("app.Containerfile"),
        new("app.cs"),
        new("global.json"),
        new(".config/dotnet-tools.json"),
        new(".github/workflows/actions.lock"),
        new(".github/workflows/ci.yml"),
        new("actions/build/action.yml"),
        new(".gitmodules", ".git/index", ".git/config"),
        new("go.mod"),
        new("go.sum"),
        new("Chart.yaml"),
        new("Chart.lock"),
        new("v1/requirements.yaml"),
        new("v1/requirements.lock"),
        new("pom.xml"),
        new("build.gradle"),
        new("build.gradle.kts"),
        new("gradle/libs.versions.toml"),
        new("k8s/manifests.yaml"),
        new("test.csproj"),
        new("Directory.Packages.props"),
        new("package.json"),
        new("package-lock.json"),
        new("npm-shrinkwrap.json"),
        new("pnpm-lock.yaml"),
        new("yarn.lock"),
        new("bun.lock"),
        new("packages.lock.json"),
        new("test.nuspec"),
        new("packages.config", "test.csproj"),
        new("obj/project.assets.json"),
        new("project.json"),
        new("requirements.txt"),
        new("pyproject.toml"),
        new("Pipfile"),
        new("poetry.lock"),
        new("uv.lock"),
        new("Pipfile.lock"),
        new("renovate.json"),
        new(".github/renovate.json5"),
        new("Gemfile"),
        new("sample.gemspec"),
        new("Gemfile.lock"),
        new("Package.swift"),
        new("Package@swift-5.9.swift"),
        new("Package.resolved"),
        new(".claude/settings.json"),
        new(".claude-plugin/marketplace.json"),
        new("azure-pipelines.yml"),
        new("sample.yml"),
        new("Native.vcxproj"),
        new("packages.Project.config", "Project.csproj"),
        new(".github/workflows/sample.yml"),
        new("pnpm-workspace.yaml"),
        new("renovate.jsonc"),
    ];

    private static readonly string[] Tokens =
    [
        "\0--next-file--\0", "{", "}", "[", "]", ":", ",", "\"", "'", "=", "==", ">=", "<=", "~=", "!=", "^", "~>", "@", "#", "/", "\\", "\n", "\r\n", "\t", "  ", "- ", "\"version\"", "\"dependencies\"", "\"devDependencies\"", "\"packages\"",
        "\"name\"", "\"source\"", "\"resolved\"", "\"integrity\"", "\"lockfileVersion\"", "\"sdk\"", "\"tools\"", "\"require\"", "\"extends\"", "\"plugins\"", "\"repo\"", "\"ref\"", "<?xml version=\"1.0\" encoding=\"utf-8\"?>",
        "<Project Sdk=\"Microsoft.NET.Sdk\">", "<PackageReference Include=\"", "Version=\"", "<PackageVersion Include=\"", "<package id=\"", "version=\"", "<dependency>", "<groupId>", "<artifactId>", "<version>", "<parent>", "<properties>", "${",
        "<dependency id=\"", "&amp;", "&#x41;", "<!--", "-->", "<![CDATA[", "]]>", "/>", "</", "FROM ", " AS ", "ARG ", "--platform=", "image: ", "uses: ", "@v4", "@sha256:", "services:", "steps:", "jobs:", "container:", "resources:", "repositories:", "template: ",
        "[dependencies]", "[dev-dependencies]", "[workspace.dependencies]", "[[package]]", "[versions]", "[libraries]", "[project]", "[tool.poetry.dependencies]", "[packages]", "version = ", "name = ", "require (", "module ", "go ", "replace ", " => ", "h1:",
        "gem ", "source ", "specs:", "GEM", "DEPENDENCIES", ".package(url: ", "from: ", "exact: ", "implementation ", "implementation(\"", "#:package ", "#:sdk ", "lockfileVersion: ", "__metadata:", "resolution: ", "  version ", "npm:", "workspace:", "file:", "link:", "snapshots:", "(", ")", "_", "[submodule \"", "path = ", "url = ", "DIRC", "-r ", "--hash=", "; python_version",
        "$(", "<PropertyGroup>", "</PropertyGroup>", " Condition=\"", "#:property ", "def ", "val ", "ext.", "ext {", "extra[", " by extra(", "version: ", "version.ref = ", "$", "${project.ext.",
        "catalog:", "catalogs:", "overrides:", "\"catalog\"", "\"catalogs\"", "\"workspaces\"", "\"overrides\"", ">", "@>=", "<<: ", "<<: [", "&a ", "*a", "${{ if a }}:", "${{ else }}:", "${{ each a in b }}:", "${{ a }}", "$[ a ]",
        "parameters:", "type: stepList", "default:", "extends:", "pool:", "vmImage: ", "task: ", "stages:", "<Analyzer Include=\"", "<PackageDownload Include=\"", "<DotNetCliToolReference Include=\"", "];[", "<TargetFrameworks>", "#!", "# syntax=", "--from=\"",
        "%r{", "?\"", "{ |s| ", "when ", "s.add_dependency ", "~/", "$/", "/$", "+=", "dependencies {", "constraints {", "project(", "url ", "!!", "latest.release", "[tool.uv]", "build-constraint-dependencies = ", "[[tool.poetry.dependencies.a]]", "[package.dependencies]", "::__archiveUrl=",
        "git = ", "registry = ", "\"packageManager\"", "https://", "+sha512.", "- &a ", "- *a", ": &a ", ": *a", "<<: *a", "alias: ", "\\x69", "==1.*", " \\\n", "<artifactId>${", "</properties>",
    ];

    /// <summary>The first byte selects the scenario, the rest is the content of its files.</summary>
    [FuzzTarget("dependency-scan")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Scan(byte scenarioIndex, ReadOnlySpan<byte> data)
    {
        var scenario = FuzzReader.Pick(Scenarios, scenarioIndex);
        var fileSystem = new InMemoryFileSystem();
        var filePath = Root + "/" + scenario.Path;
        fileSystem.AddFile(filePath, (scenario.ExtraFiles.Length is 0 ? data : ReadFile(ref data)).ToArray());
        foreach (var extraFile in scenario.ExtraFiles)
        {
            fileSystem.AddFile(Root + "/" + extraFile, ReadFile(ref data).ToArray());
        }

        var files = fileSystem.Snapshot();
        var dependencies = ScanFile(fileSystem, filePath, out var hasFailures);
        foreach (var dependency in dependencies)
        {
            FuzzAssert.True(dependency.Name is null || dependency.NameLocation is not null, $"The name of {dependency} has no location");
            FuzzAssert.True(dependency.Version is null || dependency.VersionLocation is not null, $"The version of {dependency} has no location");
            CheckLineInfo(fileSystem, dependency, dependency.NameLocation);
            CheckLineInfo(fileSystem, dependency, dependency.VersionLocation);
            CheckLineInfo(fileSystem, dependency, dependency.RawVersionLocation);
            CheckLineInfo(fileSystem, dependency, dependency.ResolvedVersionLocation);
            CheckNotUpdatable(dependency, dependency.NameLocation);
            CheckNotUpdatable(dependency, dependency.VersionLocation);
            CheckNotUpdatable(dependency, dependency.RawVersionLocation);
            CheckNotUpdatable(dependency, dependency.ResolvedVersionLocation);
            FuzzAssert.Equal(dependency.ResolvedVersion ?? dependency.RawVersion, dependency.Version, $"The version of {dependency} is neither its resolved version nor its raw version");
            FuzzAssert.True(dependency.RawVersion is null || dependency.RawVersionLocation is not null, $"The raw version of {dependency} has no location");
            FuzzAssert.True(scenario.Path is not ("requirements.txt" or "pyproject.toml" or "Pipfile") || dependency.Version?.Contains('*', StringComparison.Ordinal) is not true, $"The version of {dependency} is a prefix match");
            FuzzAssert.True(dependency.ResolvedVersionLocation is null || ReferenceEquals(dependency.ResolvedVersionLocation, dependency.VersionLocation), $"The version location of {dependency} is not its resolved version location");
        }

        CheckSharedVersionLocations(dependencies);

        CheckInMemoryScan(scenario, fileSystem, filePath, dependencies);
        CheckDependencyTypeFilters(fileSystem, filePath, dependencies, hasFailures);
        CheckMultipleFileScans(fileSystem, filePath, dependencies);
        CheckAsynchronousStreams(fileSystem, filePath, dependencies);
        CheckUpdatesToSameValue(fileSystem, filePath, dependencies);
        CheckUpdatesToNewValues(fileSystem, filePath, files);
        CheckSeveralUpdates(fileSystem, filePath, files);
    }

    /// <summary>Scans a file with the default scanners, and checks that the scanners only failed on a document they cannot parse.</summary>
    private static IReadOnlyCollection<Dependency> ScanFile(InMemoryFileSystem fileSystem, string filePath, out bool hasFailures, Action<ScannerOptions>? configure = null)
    {
        var failures = new List<(string Path, Exception Exception)>();
        var options = CreateOptions(fileSystem, failures);
        configure?.Invoke(options);
        var dependencies = DependencyScanner.ScanFileAsync(Root, filePath, options).GetAwaiter().GetResult();
        CheckFailures(failures);
        hasFailures = failures.Count > 0;
        return dependencies;
    }

    private static ScannerOptions CreateOptions(InMemoryFileSystem fileSystem, List<(string Path, Exception Exception)> failures)
    {
        return new ScannerOptions
        {
            FileSystem = fileSystem,
            DegreeOfParallelism = 1,
            OnFileScanFailed = (path, exception) =>
            {
                lock (failures)
                {
                    failures.Add((path, exception));
                }
            },
        };
    }

    private static void CheckFailures(List<(string Path, Exception Exception)> failures)
    {
        foreach (var (path, exception) in failures)
        {
            if (exception is not XmlException and not JsonException and not YamlException)
                throw new FuzzAssertionException($"A scanner failed on {path}", exception);
        }
    }

    /// <summary>The dependencies that share an updatable version location, such as the definition of a property, have the same version, which the location holds.</summary>
    private static void CheckSharedVersionLocations(IReadOnlyCollection<Dependency> dependencies)
    {
        foreach (var group in dependencies.Where(dependency => dependency.VersionLocation is { IsUpdatable: true }).GroupBy(dependency => dependency.VersionLocation, ReferenceEqualityComparer.Instance))
        {
            var versions = group.Select(dependency => dependency.Version).Distinct(StringComparer.Ordinal).ToArray();
            FuzzAssert.True(versions.Length is 1, $"The dependencies that share the location {group.Key} have different versions: {string.Join(", ", versions.Select(FuzzAssert.Format))}");
        }
    }

    /// <summary>A location that is not updatable refuses to write, as documented, rather than failing in another way.</summary>
    private static void CheckNotUpdatable(Dependency dependency, Location? location)
    {
        if (location is null || location.IsUpdatable)
            return;

        try
        {
            location.UpdateAsync("1.0.0").GetAwaiter().GetResult();
        }
        catch (InvalidOperationException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new FuzzAssertionException($"Updating the location {location} of {dependency}, which is not updatable, did not throw an {nameof(InvalidOperationException)}", ex);
        }

        FuzzAssert.Fail($"Updating the location {location} of {dependency}, which is not updatable, succeeded");
    }

    /// <summary>Scanning the content of the file from memory finds the same dependencies as scanning the file, and none of their locations is updatable.</summary>
    private static void CheckInMemoryScan(Scenario scenario, InMemoryFileSystem fileSystem, string filePath, IReadOnlyCollection<Dependency> dependencies)
    {
        var content = fileSystem.GetContent(filePath)!;
        var expected = dependencies;
        if (scenario.ExtraFiles.Length > 0)
        {
            // The in-memory content is the only file the scanners can read
            var singleFileSystem = new InMemoryFileSystem();
            singleFileSystem.AddFile(filePath, content);
            expected = ScanFile(singleFileSystem, filePath, out _);
        }

        var actual = content.Length % 2 is 0
            ? DependencyScanner.ScanFileAsync(Root, filePath, content).GetAwaiter().GetResult()
            : DependencyScanner.ScanFileAsync(Root, filePath, content, DefaultScanners).GetAwaiter().GetResult();
        FuzzAssert.Equal(Describe(expected), Describe(actual), "Scanning the content from memory found other dependencies than scanning the file");
        foreach (var dependency in actual)
        {
            foreach (var location in (ReadOnlySpan<Location?>)[dependency.NameLocation, dependency.VersionLocation, dependency.RawVersionLocation])
            {
                FuzzAssert.True(location is null || !location.IsUpdatable, $"The location {location} of {dependency} scanned from memory is updatable");
                CheckNotUpdatable(dependency, location);
            }
        }
    }

    /// <summary>Including or excluding a dependency type finds the dependencies of the full scan that have, or do not have, this type.</summary>
    private static void CheckDependencyTypeFilters(InMemoryFileSystem fileSystem, string filePath, IReadOnlyCollection<Dependency> dependencies, bool hasFailures)
    {
        // A failure skips the scanners after the one that failed, which a filter may not even run
        if (hasFailures)
            return;

        foreach (var type in dependencies.Select(dependency => dependency.Type).Distinct().Order().Take(MaxCheckedDependencyTypes))
        {
            var included = ScanFile(fileSystem, filePath, out _, options => options.IncludedDependencyTypes = [type]);
            FuzzAssert.Equal(Describe(dependencies.Where(dependency => dependency.Type == type)), Describe(included), $"Including the {type} dependencies found other dependencies than the full scan");

            var excluded = ScanFile(fileSystem, filePath, out _, options => options.ExcludedDependencyTypes = [type]);
            FuzzAssert.Equal(Describe(dependencies.Where(dependency => dependency.Type != type)), Describe(excluded), $"Excluding the {type} dependencies found other dependencies than the full scan");
        }
    }

    /// <summary>Scanning the directory or the list of its files finds the dependencies of each file scanned on its own.</summary>
    private static void CheckMultipleFileScans(InMemoryFileSystem fileSystem, string filePath, IReadOnlyCollection<Dependency> dependencies)
    {
        var paths = fileSystem.Paths;
        var expected = new List<Dependency>();
        foreach (var path in paths)
        {
            expected.AddRange(path == filePath ? dependencies : ScanFile(fileSystem, path, out _));
        }

        var failures = new List<(string Path, Exception Exception)>();
        var directory = DependencyScanner.ScanDirectoryAsync(Root, CreateOptions(fileSystem, failures)).GetAwaiter().GetResult();
        var list = DependencyScanner.ScanFilesAsync(Root, paths, CreateOptions(fileSystem, failures)).GetAwaiter().GetResult();
        CheckFailures(failures);
        FuzzAssert.Equal(Describe(expected), Describe(directory), "Scanning the directory found other dependencies than scanning its files one at a time");
        FuzzAssert.Equal(Describe(expected), Describe(list), "Scanning the list of files found other dependencies than scanning them one at a time");
    }

    /// <summary>The paths that require a stream that reads synchronously find the dependencies that the other paths find.</summary>
    private static void CheckAsynchronousStreams(InMemoryFileSystem fileSystem, string filePath, IReadOnlyCollection<Dependency> dependencies)
    {
        fileSystem.UseAsynchronousStreams = true;
        var actual = ScanFile(fileSystem, filePath, out _);
        fileSystem.UseAsynchronousStreams = false;
        FuzzAssert.Equal(Describe(dependencies), Describe(actual), "Scanning an asynchronous stream found other dependencies than scanning a synchronous one");
    }

    /// <summary>Updating a location to the value it holds succeeds, and leaves the file unchanged or holding the same dependencies.</summary>
    private static void CheckUpdatesToSameValue(InMemoryFileSystem fileSystem, string filePath, IReadOnlyCollection<Dependency> dependencies)
    {
        var checkedUpdates = 0;
        foreach (var dependency in dependencies)
        {
            foreach (var (location, value) in (ReadOnlySpan<(Location?, string?)>)[(dependency.NameLocation, dependency.Name), (dependency.VersionLocation, dependency.Version), (dependency.RawVersionLocation, dependency.RawVersion)])
            {
                // A git submodule commit is updated by running git
                if (location is null || value is null || !location.IsUpdatable || location.GetType().Name is "GitSubmoduleVersionLocation")
                    continue;

                if (checkedUpdates++ >= MaxCheckedUpdates)
                    return;

                var original = fileSystem.GetContent(location.FilePath);
                FuzzAssert.True(original is not null, $"The location {location} is not in a file of the input");
                try
                {
                    location.UpdateAsync(value, value).GetAwaiter().GetResult();
                }
                catch (DependencyScannerException ex) when (IsUnsupportedUpdate(ex))
                {
                    continue;
                }
                catch (Exception ex)
                {
                    throw new FuzzAssertionException($"Updating {dependency} at {location} to the value it holds ({FuzzAssert.Format(value)}) failed", ex);
                }

                var updated = fileSystem.GetContent(location.FilePath)!;
                if (!original.AsSpan().SequenceEqual(updated))
                {
                    // The value may be written with another escaping than the original text, such as '>' as "&gt;" in an
                    // XML attribute: the file must still hold the same dependencies
                    var rescanned = ScanFile(fileSystem, filePath, out _);
                    FuzzAssert.Equal(Describe(dependencies), Describe(rescanned), $"Updating {dependency} at {location} to the value it holds ({FuzzAssert.Format(value)}) changed the dependencies of the file: {FuzzAssert.Format(Encoding.UTF8.GetString(updated))}");

                    // The other locations were recorded on the original text
                    fileSystem.AddFile(location.FilePath, original);
                }
            }
        }
    }

    /// <summary>
    /// Updating a location to another value writes this value: scanning the file again finds it in place of the old
    /// one, and the other dependencies of the file are unchanged. A second update without an expected value replaces the
    /// value written by the first one, and an update that expects a value the file does not hold, or that writes a value
    /// the file cannot hold (an unpaired surrogate, a line break in a line of text, a control character in XML), is refused.
    /// </summary>
    private static void CheckUpdatesToNewValues(InMemoryFileSystem fileSystem, string filePath, Dictionary<string, byte[]> files)
    {
        for (var index = 0; index < MaxCheckedValueChanges; index++)
        {
            // An update moves the locations that follow it in the same value, so each one starts from the original files
            // and their locations
            fileSystem.Restore(files);
            var dependencies = ScanFile(fileSystem, filePath, out _);
            var change = GetValueChanges(dependencies).ElementAtOrDefault(index);
            if (change is null)
                break;

            CheckUpdateToNewValue(fileSystem, filePath, dependencies, change);
        }

        fileSystem.Restore(files);
    }

    /// <summary>
    /// The locations of one scan follow the updates of each other, so updating them from the first one to the last one
    /// gives the same files as updating them from the last one to the first one, where an update never moves the locations
    /// that are not updated yet. An update is only refused when a value contains another one, such as an argument of a
    /// Dockerfile used both as an image and as a tag: updating one of them can change the other one.
    /// </summary>
    private static void CheckSeveralUpdates(InMemoryFileSystem fileSystem, string filePath, Dictionary<string, byte[]> files)
    {
        var forward = UpdateLocations(reverse: false);
        var backward = UpdateLocations(reverse: true);
        fileSystem.Restore(files);
        if (forward is null || backward is null)
            return;

        if (!forward.Value.HasNestedValues)
        {
            FuzzAssert.Equal(0, forward.Value.RefusedCount, "An update was refused after the ones of the previous locations");
            FuzzAssert.Equal(0, backward.Value.RefusedCount, "An update was refused after the ones of the next locations");
        }

        if (forward.Value.RefusedCount is 0 && backward.Value.RefusedCount is 0)
        {
            FuzzAssert.Equal(backward.Value.Content, forward.Value.Content, "The order of the updates changes the files");
        }

        (int RefusedCount, bool HasNestedValues, string Content)? UpdateLocations(bool reverse)
        {
            fileSystem.Restore(files);
            var dependencies = ScanFile(fileSystem, filePath, out _);

            // Two locations at the same place hold the value of the last update
            var changes = GetValueChanges(dependencies).DistinctBy(change => $"{change.Location} {Math.Max(0, GetStartPosition(change.Location) as int? ?? 0)}", StringComparer.Ordinal).Take(MaxCheckedValueChanges).ToArray();
            var refusedCount = 0;
            for (var i = 0; i < changes.Length; i++)
            {
                var index = reverse ? changes.Length - 1 - i : i;
                var change = changes[index];

                // The values have other lengths, so that the updates move the locations that follow them
                var newValue = change.NewValue + new string('1', index % 3);
                var content = fileSystem.GetContent(change.Location.FilePath);
                try
                {
                    change.Location.UpdateAsync(newValue).GetAwaiter().GetResult();
                }
                catch (DependencyScannerException ex) when (IsUnsupportedUpdate(ex))
                {
                    return null;
                }
                catch (DependencyScannerException)
                {
                    refusedCount++;
                    FuzzAssert.True(content.AsSpan().SequenceEqual(fileSystem.GetContent(change.Location.FilePath)), $"Updating {change.Dependency} at {change.Location} was refused, but changed the file");
                }
            }


            // An update also checks the other values of the dependency, which may not be updated here
            var values = GetValues(dependencies);
            var hasNestedValues = values.Any(value => values.Any(other => other.Length > value.Length && other.Contains(value, StringComparison.Ordinal)));
            return (refusedCount, hasNestedValues, string.Join("\n---\n", fileSystem.Paths.Order(StringComparer.Ordinal).Select(path => Encoding.UTF8.GetString(fileSystem.GetContent(path)!))));
        }
    }

    private static IEnumerable<ValueChange> GetValueChanges(IReadOnlyCollection<Dependency> dependencies)
    {
        var values = GetValues(dependencies);
        foreach (var dependency in dependencies)
        {
            foreach (var (location, value) in new[] { (dependency.NameLocation, dependency.Name), (dependency.VersionLocation, dependency.Version) })
            {
                // A git submodule commit is updated by running git, and an assembly version is normalized when it is written
                if (location is null || value is null || !location.IsUpdatable || location.GetType().Name is "GitSubmoduleVersionLocation" or "AssemblyVersionXmlLocation")
                    continue;

                var newValue = ChangeValue(value, values);
                if (newValue is not null)
                    yield return new ValueChange(dependency, location, value, newValue);
            }
        }
    }

    private static void CheckUpdateToNewValue(InMemoryFileSystem fileSystem, string filePath, IReadOnlyCollection<Dependency> dependencies, ValueChange change)
    {
        var (dependency, location, value, newValue) = change;

        // An update moves the locations that follow it in the same value, so they are identified by where they were scanned
        var keys = new Dictionary<Location, string>(ReferenceEqualityComparer.Instance);
        foreach (var other in dependencies)
        {
            foreach (var otherLocation in (ReadOnlySpan<Location?>)[other.NameLocation, other.VersionLocation])
            {
                if (otherLocation is not null)
                {
                    keys.TryAdd(otherLocation, GetLocationKey(otherLocation));
                }
            }
        }

        if (!TryUpdate(dependency, location, value, newValue))
            return;

        CheckUpdatedDependencies(fileSystem, filePath, dependencies, keys, change, newValue);

        // Without an expected value, the update expects the value written by the previous one
        var secondValue = GetValueToEscape(location, newValue) ?? ChangeValue(newValue, GetValues(dependencies));
        if (secondValue is null || !TryUpdate(dependency, location, oldValue: null, secondValue))
            return;

        CheckUpdatedDependencies(fileSystem, filePath, dependencies, keys, change, secondValue);

        // An update that expects a value the file does not hold, or that writes a value the file cannot hold, is refused
        CheckRefusedUpdate(fileSystem, dependency, location, "\uFFFF" + secondValue, value, isMismatch: true);
        CheckRefusedUpdate(fileSystem, dependency, location, oldValue: null, secondValue + "\uD800", isMismatch: false);
        switch (location.GetType().Name)
        {
            case "TextLocation":
                CheckRefusedUpdate(fileSystem, dependency, location, oldValue: null, secondValue + "\n", isMismatch: false);
                break;
            case "XmlLocation":
                CheckRefusedUpdate(fileSystem, dependency, location, oldValue: null, secondValue + "\u0001", isMismatch: false);
                break;
        }
    }

    /// <summary>Checks that the update is refused as documented, and leaves the file as it was.</summary>
    private static void CheckRefusedUpdate(InMemoryFileSystem fileSystem, Dependency dependency, Location location, string? oldValue, string newValue, bool isMismatch)
    {
        var content = fileSystem.GetContent(location.FilePath);
        var description = $"Updating {dependency} at {location} from {FuzzAssert.Format(oldValue)} to {FuzzAssert.Format(newValue)}";
        try
        {
            location.UpdateAsync(oldValue, newValue).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (isMismatch ? ex is DependencyScannerException : ex is ArgumentException or DependencyScannerException { InnerException: EncoderFallbackException })
        {
            FuzzAssert.True(content.AsSpan().SequenceEqual(fileSystem.GetContent(location.FilePath)), $"{description} was refused, but changed the file");
            return;
        }
        catch (Exception ex)
        {
            throw new FuzzAssertionException($"{description} was not refused as documented", ex);
        }

        FuzzAssert.Fail(isMismatch ? $"{description} succeeded, but the file does not hold the old value" : $"{description} succeeded, but the file cannot hold the new value");
    }

    /// <summary>Updates the location, and returns <see langword="false"/> when it refuses to write the value, as documented.</summary>
    private static bool TryUpdate(Dependency dependency, Location location, string? oldValue, string newValue)
    {
        try
        {
            location.UpdateAsync(oldValue, newValue).GetAwaiter().GetResult();
            return true;
        }
        catch (DependencyScannerException ex) when (IsUnsupportedUpdate(ex))
        {
            return false;
        }
        catch (Exception ex)
        {
            throw new FuzzAssertionException($"Updating {dependency} at {location} from {FuzzAssert.Format(oldValue)} to {FuzzAssert.Format(newValue)} failed", ex);
        }
    }

    /// <summary>Checks that the file holds the dependencies it held, with the new value in place of the old one at the updated location.</summary>
    private static void CheckUpdatedDependencies(InMemoryFileSystem fileSystem, string filePath, IReadOnlyCollection<Dependency> dependencies, Dictionary<Location, string> keys, ValueChange change, string newValue)
    {
        var updatedKey = keys[change.Location];
        var updatedFilePath = change.Location.FilePath;

        // The dependencies found in another file, such as a project that references the packages of a packages.config,
        // may depend on the updated value
        var originalDependencies = dependencies.Where(dependency => IsInFile(dependency, updatedFilePath)).ToArray();
        var expected = originalDependencies.Select(dependency => (dependency.Type, Name: Replace(dependency.Name, dependency.NameLocation), Version: Replace(dependency.Version, dependency.VersionLocation))).ToArray();
        var actual = ScanFile(fileSystem, filePath, out _)
            .Where(dependency => IsInFile(dependency, updatedFilePath))
            .Select(dependency => (dependency.Type, dependency.Name, dependency.Version))
            .ToArray();

        // A value that contains the updated text may follow it, such as the coordinates "group:name:version" of which
        // the version is also reported on its own
        var remaining = actual.ToList();
        var unmatched = expected.Where(dependency => !remaining.Remove(dependency)).ToArray();
        var mismatch = unmatched.Any(dependency => !GetReplacements(dependency.Name).Any(name => GetReplacements(dependency.Version).Any(version => remaining.Remove((dependency.Type, name, version)))) && !RemoveMavenReplacement(dependency));
        if (mismatch || remaining.Count > 0)
        {
            var content = fileSystem.GetContent(updatedFilePath)!;
            FuzzAssert.Equal(Describe(expected), Describe(actual), $"Updating {change.Dependency} at {change.Location} from {FuzzAssert.Format(change.Value)} to {FuzzAssert.Format(newValue)} did not only change this value: {FuzzAssert.Format(Encoding.UTF8.GetString(content))}");
        }

        // Several dependencies can share the updated location, such as two scanners reporting the same value
        string? Replace(string? value, Location? location)
        {
            return location is not null && value == change.Value && keys.TryGetValue(location, out var key) && key == updatedKey ? newValue : value;
        }

        // The value may also contain the same text elsewhere, such as the version "1.0-1.0.2" made of two variables (fuzz
        // regression), so either all the occurrences are replaced or a single one
        IEnumerable<string?> GetReplacements(string? value)
        {
            yield return value?.Replace(change.Value, newValue, StringComparison.Ordinal);
            if (value is null || change.Value.Length is 0)
                yield break;

            for (var index = value.IndexOf(change.Value, StringComparison.Ordinal); index >= 0; index = value.IndexOf(change.Value, index + 1, StringComparison.Ordinal))
            {
                yield return string.Concat(value.AsSpan(0, index), newValue, value.AsSpan(index + change.Value.Length));
            }

            // The updated value may contain this one, such as a tag "name:version" that is an image on its own (fuzz regression)
            if (value.Length is 0)
                yield break;

            for (var index = change.Value.IndexOf(value, StringComparison.Ordinal); index >= 0; index = change.Value.IndexOf(value, index + 1, StringComparison.Ordinal))
            {
                var end = newValue.Length - (change.Value.Length - index - value.Length);
                if (end > index)
                {
                    yield return newValue[index..end];
                }
            }
        }

        // A property of a pom can be used several times in the coordinates, next to the same text written literally, such as
        // a1-${v}-${v}, so any of the occurrences are replaced
        bool RemoveMavenReplacement((DependencyType Type, string? Name, string? Version) dependency)
        {
            if (!filePath.EndsWith("/pom.xml", StringComparison.Ordinal))
                return false;

            var index = remaining.FindIndex(other => other.Type == dependency.Type && HasReplacements(dependency.Name, other.Name) && HasReplacements(dependency.Version, other.Version));
            if (index < 0)
                return false;

            remaining.RemoveAt(index);
            return true;
        }

        // The old and the new values have the same length, so the two texts are compared at the same positions
        bool HasReplacements(string? value, string? updated)
        {
            if (value == updated)
                return true;

            if (value is null || updated is null || value.Length != updated.Length || change.Value.Length is 0 || change.Value.Length != newValue.Length)
                return false;

            var isReachable = new bool[value.Length + 1];
            isReachable[0] = true;
            for (var i = 0; i < value.Length; i++)
            {
                if (!isReachable[i])
                    continue;

                if (value[i] == updated[i])
                {
                    isReachable[i + 1] = true;
                }

                if (value.AsSpan(i).StartsWith(change.Value, StringComparison.Ordinal) && updated.AsSpan(i).StartsWith(newValue, StringComparison.Ordinal))
                {
                    isReachable[i + change.Value.Length] = true;
                }
            }

            return isReachable[^1];
        }

        static bool IsInFile(Dependency dependency, string path)
        {
            return (dependency.NameLocation is null || dependency.NameLocation.FilePath == path)
                && (dependency.VersionLocation is null || dependency.VersionLocation.FilePath == path);
        }
    }

    /// <summary>Identifies a location by its file, its value and the part of the value it was scanned at.</summary>
    private static string GetLocationKey(Location location)
    {
        // Several locations can share a JSON or an XML value, such as the name and the version of "name#version"
        return $"{location.GetType().FullName} {location} {GetStartPosition(location)}";
    }

    private static HashSet<string> GetValues(IReadOnlyCollection<Dependency> dependencies)
    {
        return [.. dependencies.SelectMany(dependency => (string?[])[dependency.Name, dependency.Version]).OfType<string>()];
    }

    private static object? GetStartPosition(Location location) => location.GetType().GetProperty("StartPosition")?.GetValue(location);

    /// <summary>
    /// Changes the last digit of the value, or its last letter when it has none, to another character of the same class
    /// (a non-zero digit, a hexadecimal letter, another letter of the same case), so that the scanners still read it as a
    /// value of the same kind. Returns <see langword="null"/> when the value has no such character, or when the new value
    /// is the name or the version of a dependency of the file: two dependencies with the same name may be merged.
    /// </summary>
    private static string? ChangeValue(string value, HashSet<string> values)
    {
        var index = value.AsSpan().LastIndexOfAnyInRange('0', '9');
        if (index < 0)
        {
            // A letter of a value such as 'from: ""' may be part of a keyword rather than of a name
            index = value.AsSpan().LastIndexOfAny(AsciiLetters);
            if (index < 0 || value.AsSpan().ContainsAnyExcept(NameCharacters))
                return null;
        }

        var replacement = value[index] switch
        {
            '9' => '1',
            'f' => 'a',
            'z' => 'g',
            'F' => 'A',
            'Z' => 'G',
            var c => (char)(c + 1),
        };

        var result = string.Concat(value.AsSpan(0, index), [replacement], value.AsSpan(index + 1));

        // The python key of the Poetry dependencies is the version of Python, not a package: a package renamed to it is no longer
        // a dependency (fuzz regression: pythol renamed to pythom, then to python)
        if (result.Equals("python", StringComparison.OrdinalIgnoreCase))
            return null;

        return values.Contains(result) ? null : result;
    }

    /// <summary>
    /// Inserts the characters that a JSON string or an XML value escapes in a value that is a whole JSON string or XML
    /// value, which the scanners do not split. Returns <see langword="null"/> for any other location.
    /// </summary>
    private static string? GetValueToEscape(Location location, string value)
    {
        if (location.GetType().Name is not ("XmlLocation" or "JsonLocation") || GetStartPosition(location) is not < 0)
            return null;

        return string.Concat(value.AsSpan(0, 1), EscapedCharacters, value.AsSpan(1));
    }

    private static string Describe(IEnumerable<Dependency> dependencies)
    {
        return Describe(dependencies.Select(dependency => (dependency.Type, dependency.Name, dependency.Version)));
    }

    private static string Describe(IEnumerable<(DependencyType Type, string? Name, string? Version)> dependencies)
    {
        return string.Join('\n', dependencies.Select(Describe).Order(StringComparer.Ordinal));
    }

    private static string Describe((DependencyType Type, string? Name, string? Version) dependency)
    {
        return $"{dependency.Type} {FuzzAssert.Format(dependency.Name)} {FuzzAssert.Format(dependency.Version)}";
    }

    /// <summary>The update refuses to write, as documented, rather than finding another value than the reported one.</summary>
    private static bool IsUnsupportedUpdate(DependencyScannerException exception)
    {
        // The file is not valid in its encoding: rewriting it would change the bytes that cannot be decoded
        if (exception.InnerException is DecoderFallbackException or EncoderFallbackException)
            return true;

        // An XML value is only updated when it is a single run of text whose references can be mapped back onto the file
        var message = exception.Message;
        return message.StartsWith("Cannot update value of a self-closing XML element", StringComparison.Ordinal)
            || message.StartsWith("Cannot update the value of the XML element", StringComparison.Ordinal)
            || message.Contains("contains an entity reference that cannot be resolved", StringComparison.Ordinal)
            || message.StartsWith("The recorded location splits a character reference", StringComparison.Ordinal);
    }

    private static void CheckLineInfo(InMemoryFileSystem fileSystem, Dependency dependency, Location? location)
    {
        if (location is not ILocationLineInfo lineInfo)
            return;

        // 0,0 means that the location has no line information
        if (lineInfo is { LineNumber: 0, LinePosition: 0 })
            return;

        FuzzAssert.True(lineInfo.LineNumber >= 1 && lineInfo.LinePosition >= 1, $"Invalid line information {lineInfo.LineNumber},{lineInfo.LinePosition} for {dependency}");
        var content = fileSystem.GetContent(location.FilePath);
        FuzzAssert.True(content is not null, $"The location {location} is not in a file of the input");
        var lineCount = CountLines(content);
        FuzzAssert.True(lineInfo.LineNumber <= lineCount, $"The location {location} of {dependency} is after the last line ({lineCount})");
    }

    /// <summary>Counts the lines of the text the way the most lenient of the parsers does: \r\n, \r, \n, NEL, LS and PS each end a line.</summary>
    private static int CountLines(byte[] content)
    {
        string text;
        using (var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            text = reader.ReadToEnd();
        }

        var count = 1;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\r' when i + 1 < text.Length && text[i + 1] == '\n':
                    break;
                case '\r' or '\n' or '\u0085' or '\u2028' or '\u2029':
                    count++;
                    break;
            }
        }

        return count;
    }

    private static ReadOnlySpan<byte> ReadFile(ref ReadOnlySpan<byte> data)
    {
        var index = data.IndexOf(FileSeparator);
        if (index < 0)
        {
            var all = data;
            data = default;
            return all;
        }

        var result = data[..index];
        data = data[(index + FileSeparator.Length)..];
        return result;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        foreach (var (path, content) in TestFiles.Read(FuzzResources.ReadText(typeof(DependencyScanningFuzzTargets).Assembly, "ScannerTests.cs")))
        {
            var index = FindScenario(path);
            if (index < 0)
                continue;

            yield return ("test-" + path, CreateInput(index, Encoding.UTF8.GetBytes(content)));
        }

        yield return ("gitmodules-with-index", CreateInput(
            FindScenario(".gitmodules"),
            """
            [submodule "lib"]
                path = lib
                url = https://github.com/meziantou/lib.git
                branch = main
            [submodule "relative"]
                path = deps/relative
                url = ../relative.git
            """u8.ToArray(),
            CreateGitIndex(("lib", 0xAB), ("deps/relative", 0xCD), ("readme.md", 0x00)),
            """
            [core]
                repositoryformatversion = 0
            [remote "origin"]
                url = https://github.com/meziantou/repo.git
            """u8.ToArray()));

        yield return ("packages-config-with-project", CreateInput(
            FindScenario("packages.config"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <packages>
              <package id="Newtonsoft.Json" version="12.0.1" targetFramework="net452" />
              <package id="NUnit" version="3.11.0" targetFramework="net452" />
            </packages>
            """u8.ToArray(),
            """
            <Project ToolsVersion="15.0">
              <ItemGroup>
                <Reference Include="Newtonsoft.Json, Version=12.0.0.0, Culture=neutral, PublicKeyToken=30ad4fe6b2a6aeed">
                  <HintPath>..\packages\Newtonsoft.Json.12.0.1\lib\net45\Newtonsoft.Json.dll</HintPath>
                </Reference>
              </ItemGroup>
              <Import Project="..\packages\NUnit.3.11.0\build\NUnit.props" Condition="Exists('..\packages\NUnit.3.11.0\build\NUnit.props')" />
            </Project>
            """u8.ToArray()));

        yield return ("project-packages-config-with-project", CreateInput(
            FindScenario("packages.Project.config"),
            "<packages>\n  <package id=\"Microsoft.Net.Compilers\" version=\"2.10.0\" developmentDependency=\"true\" />\n</packages>\n"u8.ToArray(),
            "<Project>\n  <Import Project=\"..\\packages\\Microsoft.Net.Compilers.2.10.0\\build\\Microsoft.Net.Compilers.props\" />\n  <Error Condition=\"!Exists('..\\packages\\Microsoft.Net.Compilers.2.10.0\\build\\Microsoft.Net.Compilers.props')\" Text=\"Missing\" />\n</Project>\n"u8.ToArray()));

        // More references to one definition than the locations that are searched in a list
        yield return ("dockerfile-shared-argument", CreateInput(FindScenario("Dockerfile"), Encoding.UTF8.GetBytes("ARG A=1\n" + string.Concat(Enumerable.Range(0, 20).Select(i => string.Create(CultureInfo.InvariantCulture, $"FROM image{i}:$A\n"))))));
        yield return ("csproj-shared-property", CreateInput(FindScenario("sample.csproj"), Encoding.UTF8.GetBytes("<Project>\n  <PropertyGroup><V>1.0</V></PropertyGroup>\n  <ItemGroup>\n" + string.Concat(Enumerable.Range(0, 20).Select(i => string.Create(CultureInfo.InvariantCulture, $"    <PackageReference Include=\"P{i}\" Version=\"$(V)\" />\n"))) + "  </ItemGroup>\n</Project>\n")));

        // The name of the dependency holds the value of the property that is also its version, next to the same text written literally
        yield return ("pom-property-in-name-and-version", CreateInput(FindScenario("pom.xml"), "<project>\n  <properties><v>1</v></properties>\n  <dependencies>\n    <dependency><groupId>g</groupId><artifactId>a1-${v}-${v}</artifactId><version>${v}</version></dependency>\n  </dependencies>\n</project>\n"u8.ToArray()));
        yield return ("utf16-package-json", CreateInput(FindScenario("package.json"), [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("""{ "dependencies": { "react": "^18.2.0" } }""")]));
        yield return ("renovate", CreateInput(FindScenario("renovate.json"), """{ "extends": ["config:recommended", "github>meziantou/renovate-config#v1.0.0"] }"""u8.ToArray()));
        yield return ("compose", CreateInput(FindScenario("compose.yaml"), "services:\n  web:\n    image: nginx:1.25\n  db:\n    image: \"postgres:16@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\"\n"u8.ToArray()));
        yield return ("directory-packages-props", CreateInput(FindScenario("Directory.Packages.props"), "<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"xunit\" Version=\"2.9.0\" />\n    <GlobalPackageReference Include=\"Meziantou.Analyzer\" Version=\"2.0.1\" />\n  </ItemGroup>\n</Project>\n"u8.ToArray()));
    }

    private static int FindScenario(string path)
    {
        var index = Array.FindIndex(Scenarios, scenario => scenario.Path == path);
        if (index >= 0)
            return index;

        // A file with the same name is scanned by the same scanners, unless they filter on the directory
        var fileName = Path.GetFileName(path);
        index = Array.FindIndex(Scenarios, scenario => Path.GetFileName(scenario.Path) == fileName);
        if (index >= 0)
            return index;

        var extension = Path.GetExtension(path);
        return extension is ".yml" or ".yaml" or ".csproj" or ".cs" ? Array.FindIndex(Scenarios, scenario => Path.GetExtension(scenario.Path) == extension) : -1;
    }

    private static byte[] CreateInput(int scenario, params byte[][] files)
    {
        var result = new List<byte> { (byte)scenario };
        for (var i = 0; i < files.Length; i++)
        {
            if (i > 0)
            {
                result.AddRange(FileSeparator);
            }

            result.AddRange(files[i]);
        }

        return [.. result];
    }

    /// <summary>A version 2 git index: entries sorted by path, gitlinks (mode 160000) for the submodules, then the checksum.</summary>
    private static byte[] CreateGitIndex(params (string Path, byte HashByte)[] entries)
    {
        var result = new List<byte>();
        result.AddRange("DIRC"u8);
        AddUInt32(result, 2);
        AddUInt32(result, (uint)entries.Length);
        foreach (var (path, hashByte) in entries.OrderBy(entry => entry.Path, StringComparer.Ordinal))
        {
            var entryStart = result.Count;
            result.AddRange(new byte[24]); // ctime, mtime, dev, ino
            AddUInt32(result, hashByte is 0 ? 0x81A4u : 0xE000u); // regular file or gitlink
            result.AddRange(new byte[12]); // uid, gid, size
            result.AddRange(Enumerable.Repeat(hashByte, 20));
            var name = Encoding.UTF8.GetBytes(path);
            result.Add((byte)(name.Length >> 8));
            result.Add((byte)name.Length);
            result.AddRange(name);
            do
            {
                result.Add(0);
            }
            while ((result.Count - entryStart) % 8 != 0);
        }

        result.AddRange(new byte[20]);
        return [.. result];

        static void AddUInt32(List<byte> list, uint value)
        {
            list.Add((byte)(value >> 24));
            list.Add((byte)(value >> 16));
            list.Add((byte)(value >> 8));
            list.Add((byte)value);
        }
    }

    private sealed record Scenario(string Path, params string[] ExtraFiles);

    private sealed record ValueChange(Dependency Dependency, Location Location, string Value, string NewValue);
}
