#!/usr/bin/env dotnet
#:sdk Meziantou.NET.Sdk
#:project ../src/Meziantou.Framework.FullPath/Meziantou.Framework.FullPath.csproj
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Meziantou.Framework;

var createPullRequest = false;
var forceBumpAll = false;
var since = "2 weeks ago";

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--help" or "-h":
            Console.WriteLine("Usage: dotnet run update-versions.cs [-- --create-pull-request --force-bump-all --since <date>]");
            Console.WriteLine("Bumps package versions based on git commit history.");
            Console.WriteLine("Options:");
            Console.WriteLine("  --create-pull-request      Create or update a GitHub pull request");
            Console.WriteLine("  --force-bump-all           Bump all packable package versions");
            Console.WriteLine("  --since <date>             Analyze every commit newer than <date> (default: 2 weeks ago)");
            return 0;
        case "--create-pull-request":
            createPullRequest = true;
            break;
        case "--force-bump-all":
            forceBumpAll = true;
            break;
        case "--since" when i + 1 < args.Length:
            since = args[++i];
            break;
    }
}

var skippedCommits = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "ef6862b9195bd864e1f449317edc85a19041149f",
    "c4ac0bdd868a37b37e2eddd6ae99b7b888f3fd29",
};

var rootPath = GetRepositoryRoot();
var srcPath = rootPath / "src";

// Get the commits made in the time window, from the newest to the oldest
var commits = RunAndCapture("git", ["log", "--pretty=format:%H", $"--since={since}"])
    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
    .Select(c => c.Trim().Trim('\''))
    .ToArray();
Console.WriteLine($"Commits loaded ({commits.Length} commits)");

// Initialize per-csproj tracking
var changesPerCsproj = new Dictionary<string, CsprojInfo>(StringComparer.OrdinalIgnoreCase);
var allCsprojFiles = new List<string>();
var packableProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

// Evaluating a project starts a dotnet process, which is by far the slowest step of the script, so evaluate them concurrently
var projectEvaluations = Directory.EnumerateFiles(srcPath, "*.csproj", SearchOption.AllDirectories)
    .AsParallel()
    .AsOrdered()
    .WithDegreeOfParallelism(Environment.ProcessorCount)
    .Select(EvaluateProject)
    .ToArray();

var projectReferences = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

// The files that a project compiles or embeds from outside its directory (e.g. <Compile Include="../Other/File.cs" />): a
// change to such a file changes the projects that include it, in addition to the project of its directory
var linkedFileProjects = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
foreach (var (file, isPackable, references, linkedFiles) in projectEvaluations)
{
    projectReferences[file] = references;
    foreach (var linkedFile in linkedFiles)
    {
        if (!linkedFileProjects.TryGetValue(linkedFile, out var projects))
        {
            projects = [];
            linkedFileProjects[linkedFile] = projects;
        }

        projects.Add(file);
    }

    if (!isPackable)
        continue;

    _ = packableProjects.Add(file);
    Console.WriteLine($"Project file detected: {file}");
    allCsprojFiles.Add(file);
    changesPerCsproj[file] = new CsprojInfo();
}

// Build dependency graph
Console.WriteLine("Building dependency graph...");
var dependencyGraph = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
var reverseDependencyGraph = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

foreach (var csproj in allCsprojFiles)
{
    dependencyGraph[csproj] = projectReferences[csproj];
    reverseDependencyGraph[csproj] = [];
}

foreach (var csproj in allCsprojFiles)
{
    foreach (var dependency in dependencyGraph[csproj])
    {
        if (reverseDependencyGraph.TryGetValue(dependency, out var list))
        {
            list.Add(csproj);
        }
    }
}

// A project that is not packable (an analyzer, a code fix, a source generator) carries no version of its own: it
// ships inside the packable projects that reference it with ProjectReference/ReferenceOutputAssembly=false. Map it
// to those packages so that a change confined to it still bumps the version of the package that ships it.
var shippedByPackages = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
foreach (var csproj in allCsprojFiles)
{
    foreach (var dependency in dependencyGraph[csproj])
    {
        if (packableProjects.Contains(dependency))
            continue;

        if (!shippedByPackages.TryGetValue(dependency, out var packages))
        {
            packages = [];
            shippedByPackages[dependency] = packages;
        }

        packages.Add(csproj);
    }
}

// Print dependency graph
Console.WriteLine("Dependency Graph:");
foreach (var csproj in dependencyGraph.Keys.OrderBy(k => k, StringComparer.Ordinal))
{
    var projectName = Path.GetFileNameWithoutExtension(csproj);
    var dependencies = dependencyGraph[csproj];
    if (dependencies.Count > 0)
    {
        foreach (var dependency in dependencies.OrderBy(d => d, StringComparer.Ordinal))
        {
            Console.WriteLine($"{projectName} -> {Path.GetFileNameWithoutExtension(dependency)}");
        }
    }
}

Console.WriteLine();

// Load the git data of all commits concurrently. The commits are still processed sequentially below because the
// processing depends on the order: a version change stops the processing of the older commits of a project.
// Note that the work must be done in Select: ParallelEnumerable.ToDictionary runs its selectors sequentially.
var changesPerCommit = commits
    .Where(commit => !skippedCommits.Contains(commit))
    .AsParallel()
    .WithDegreeOfParallelism(Environment.ProcessorCount)
    .Select(commit => (Commit: commit, Changes: RunAndCapture("git", ["diff", "--name-only", commit, $"{commit}~1"])
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Where(c => c.StartsWith("src/", StringComparison.Ordinal) || linkedFileProjects.ContainsKey(rootPath / c))
        .ToArray()))
    .ToDictionary(item => item.Commit, item => item.Changes, StringComparer.Ordinal);

var projectFileContents = changesPerCommit
    .SelectMany(kv => kv.Value.Where(c => c.EndsWith(".csproj", StringComparison.Ordinal)).Select(change => (Commit: kv.Key, Change: change)))
    .AsParallel()
    .WithDegreeOfParallelism(Environment.ProcessorCount)
    .Select(item =>
    {
        string previousContent;
        try
        {
            previousContent = RunAndCapture("git", ["show", $"{item.Commit}~1:{item.Change}"]);
        }
        catch
        {
            previousContent = "";
        }

        var currentContent = RunAndCapture("git", ["show", $"{item.Commit}:{item.Change}"]);
        return (Key: item, Contents: (PreviousContent: previousContent, CurrentContent: currentContent));
    })
    .ToDictionary(item => item.Key, item => item.Contents);

// Process commits
var i2 = 0;
foreach (var commit in commits)
{
    if (skippedCommits.Contains(commit))
    {
        Console.WriteLine($"Skipping commit {commit}");
        continue;
    }

    i2++;
    Console.WriteLine($"Processing commit {i2}/{commits.Length}: {commit}");

    var changes = changesPerCommit[commit];

    // Process csproj files first to check for version changes
    foreach (var change in changes.Where(c => c.EndsWith(".csproj", StringComparison.Ordinal)))
    {
        var (previousContent, currentContent) = projectFileContents[(commit, change)];

        Console.WriteLine($"Getting previous version of {change}");
        var previousVersion = GetVersion(previousContent);

        Console.WriteLine($"Getting current version of {change}");
        var currentVersion = GetVersion(currentContent);

        if (previousVersion != currentVersion)
        {
            var csproj = GetCsproj(change);
            if (csproj is null)
                continue;

            foreach (var versionedProject in GetVersionedProjects(csproj))
            {
                if (!changesPerCsproj.TryGetValue(versionedProject, out var info))
                {
                    info = new CsprojInfo();
                    changesPerCsproj[versionedProject] = info;
                }

                info.StopProcessing = true;
            }
        }
    }

    foreach (var change in changes)
    {
        foreach (var versionedProject in GetChangedProjects(change).SelectMany(csproj => GetVersionedProjects(csproj)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!changesPerCsproj.TryGetValue(versionedProject, out var info))
            {
                info = new CsprojInfo();
                changesPerCsproj[versionedProject] = info;
            }

            if (info.StopProcessing)
                continue;

            info.Commits.Add(commit);
        }
    }
}

var projectsToUpdate = new Dictionary<string, ProjectUpdateInfo>(StringComparer.OrdinalIgnoreCase);

// Mark all projects for update if --force-bump-all is specified
// The data can be overridden by direct changes to get better descriptions, but it ensures that all projects are included in the PR and transitive dependencies are correctly updated
if (forceBumpAll)
{
    foreach (var csproj in allCsprojFiles)
    {
        projectsToUpdate[csproj] = new ProjectUpdateInfo { ForceUpdated = true };
    }
}

// First pass: identify projects with direct changes
foreach (var (csproj, info) in changesPerCsproj.OrderBy(kv => kv.Key, StringComparer.Ordinal))
{
    if (info.Commits.Count > 0)
    {
        projectsToUpdate[csproj] = new ProjectUpdateInfo { Commits = info.Commits };
    }
}

// Second pass: identify transitive dependents
foreach (var csproj in projectsToUpdate.Keys.ToList())
{
    var dependents = GetTransitiveDependents(csproj);
    foreach (var dependent in dependents)
    {
        if (!projectsToUpdate.TryGetValue(dependent, out var existingInfo) || existingInfo.ForceUpdated)
        {
            Console.WriteLine($"Project {dependent} will be updated due to dependency on {csproj}");
            var packageName = Path.GetFileNameWithoutExtension(csproj);
            projectsToUpdate[dependent] = new ProjectUpdateInfo
            {
                UpdatedDueToDependency = true,
                DependencySource = packageName,
            };
        }
    }
}

var updated = false;
var prMessage = new StringBuilder();

foreach (var (csproj, info) in projectsToUpdate.OrderBy(kv => kv.Key, StringComparer.Ordinal))
{
    if (IncrementVersion(csproj))
    {
        updated = true;

        if (prMessage.Length > 0)
        {
            prMessage.Append('\n');
        }

        var packageName = Path.GetFileNameWithoutExtension(csproj);
        prMessage.Append($"## {packageName}\n");

        if (info.ForceUpdated)
        {
            prMessage.Append("- Forced version update\n");
        }
        else if (info.UpdatedDueToDependency)
        {
            prMessage.Append($"- Updated due to dependency on {info.DependencySource}\n");
        }
        else
        {
            foreach (var commit in info.Commits.Distinct(StringComparer.Ordinal))
            {
                // Only the subject: commit bodies are long enough that including them blows past the pull request body limit
                var message = RunAndCapture("git", ["log", "--format=%s", "-n", "1", commit]);
                message = Regex.Replace(message, @"\s+", " ", RegexOptions.NonBacktracking).Trim();
                prMessage.Append($"- {commit}: {message}\n");
            }
        }
    }
}

if (updated)
{
    var prBody = TruncatePullRequestBody(prMessage.ToString());
    Console.WriteLine(prBody);

    if (createPullRequest)
    {
        Console.WriteLine("Commiting changes");
        RunProcess("git", ["config", "--global", "user.email", "git@meziantou.net"]);
        RunProcess("git", ["config", "--global", "user.name", "meziantou"]);
        RunProcess("git", ["add", "."]);
        RunProcess("git", ["commit", "-m", $"Bump package versions\n\n{prBody}"]);

        Console.WriteLine("Pushing changes");
        RunProcess("git", ["push", "origin", "HEAD:generated/bump-package-versions", "--force"]);

        Thread.Sleep(10000);

        Console.WriteLine("Listing existing pull requests");
        var openPrJson = RunAndCapture("gh", ["pr", "list", "--repo", "meziantou/meziantou.framework", "--head", "generated/bump-package-versions", "--json", "number"]);

        // Simple JSON parsing — look for "number": <digits>
        var numberMatch = Regex.Match(openPrJson, @"""number""\s*:\s*(?<number>\d+)", RegexOptions.NonBacktracking | RegexOptions.ExplicitCapture);
        if (numberMatch.Success)
        {
            var prNumber = numberMatch.Groups["number"].Value;
            Console.WriteLine($"Editing existing pull request {prNumber}");
            RunProcess("gh", ["pr", "edit", prNumber, "--title", "Bump package versions", "--body", prBody]);
        }
        else
        {
            Console.WriteLine("Creating new pull request");
            RunProcess("gh", ["pr", "create", "--title", "Bump package versions", "--body", prBody, "--base", "main", "--head", "generated/bump-package-versions"]);
        }
    }
}
else
{
    Console.WriteLine("No version updated");
}

return 0;

// ── Helper methods ──

string? GetVersion(string fileContent)
{
    // Strip BOM-like artifacts
    fileContent = fileContent.Replace("\uFEFF", "", StringComparison.Ordinal);
    var xmlStart = fileContent.IndexOf('<', StringComparison.Ordinal);
    if (xmlStart > 0)
    {
        fileContent = fileContent[xmlStart..];
    }

    if (string.IsNullOrWhiteSpace(fileContent))
        return null;

    try
    {
        var doc = XDocument.Parse(fileContent);
        return doc.Root?.Descendants("Version").FirstOrDefault()?.Value;
    }
    catch
    {
        return null;
    }
}

bool IncrementVersion(string csprojPath)
{
    var doc = new XmlDocument { PreserveWhitespace = true };
    doc.Load(csprojPath);

    // Check for SkipAutoVersionUpdates
    var skipNodes = doc.GetElementsByTagName("SkipAutoVersionUpdates");
    if (skipNodes.Count > 0)
        return false;

    var versionNodes = doc.GetElementsByTagName("Version");
    if (versionNodes.Count == 0)
    {
        var projectElement = doc.DocumentElement ?? throw new InvalidOperationException("Invalid project file: missing root element");
        var namespaceUri = projectElement.NamespaceURI;

        var propertyGroupNode = doc.GetElementsByTagName("PropertyGroup").OfType<XmlNode>().FirstOrDefault();
        var propertyGroup = propertyGroupNode as XmlElement;
        if (propertyGroup is null)
        {
            propertyGroup = doc.CreateElement("PropertyGroup", namespaceUri);
            _ = projectElement.AppendChild(propertyGroup);
        }

        var newVersionNode = doc.CreateElement("Version", namespaceUri);
        newVersionNode.InnerText = "1.0.1";
        _ = propertyGroup.AppendChild(newVersionNode);
        doc.Save(csprojPath);
        return true;
    }

    var versionNode = versionNodes[0]!;
    var version = versionNode.InnerText;
    var parts = version.Split('.');
    parts[^1] = (int.Parse(parts[^1], CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
    versionNode.InnerText = string.Join('.', parts);

    doc.Save(csprojPath);
    return true;
}

// Returns the projects that a change to a file changes: the project of its directory, and the projects that include it
// from outside their directory
IEnumerable<string> GetChangedProjects(string relativePath)
{
    if (relativePath.StartsWith("src/", StringComparison.Ordinal) && GetCsproj(relativePath) is { } csproj)
        yield return csproj;

    if (linkedFileProjects.TryGetValue(rootPath / relativePath, out var projects))
    {
        foreach (var project in projects)
        {
            yield return project;
        }
    }
}

string? GetCsproj(string relativePath)
{
    var current = rootPath / relativePath;
    while (!current.IsEmpty)
    {
        var parent = current.Parent;
        if (!parent.IsEmpty && Directory.Exists(parent))
        {
            var csprojFiles = Directory.GetFiles(parent, "*.csproj");
            if (csprojFiles.Length > 0)
            {
                return csprojFiles[0];
            }
        }

        current = parent;
    }

    return null;
}

// Returns the projects whose version a change to csproj must bump: the project itself when it is packable,
// otherwise the packable projects that ship it through an explicit ProjectReference.
List<string> GetVersionedProjects(string csproj, HashSet<string>? visited = null)
{
    if (packableProjects.Contains(csproj))
        return [csproj];

    if (!shippedByPackages.TryGetValue(csproj, out var packages))
        return [];

    visited ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    if (!visited.Add(csproj))
        return [];

    var result = new List<string>();
    foreach (var package in packages)
    {
        result.AddRange(GetVersionedProjects(package, visited));
    }

    return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

List<string> GetTransitiveDependents(string csproj, HashSet<string>? visited = null)
{
    visited ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    if (!visited.Add(csproj))
        return [];

    var dependents = new List<string>();
    if (reverseDependencyGraph.TryGetValue(csproj, out var directDependents))
    {
        foreach (var dependent in directDependents)
        {
            dependents.Add(dependent);
            dependents.AddRange(GetTransitiveDependents(dependent, visited));
        }
    }

    return dependents.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

static string RunAndCapture(string fileName, string[] arguments)
{
    var psi = new ProcessStartInfo(fileName)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };
    foreach (var arg in arguments)
    {
        psi.ArgumentList.Add(arg);
    }

    using var process = Process.Start(psi)!;
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();

    return output;
}

// Uses the evaluation of MSBuild rather than the XML of the project file: it resolves the paths of the references
// (written with backslashes in some project files, which are not directory separators on the Linux agent that runs the
// script) and includes the references added by imported files.
ProjectEvaluation EvaluateProject(string csprojPath)
{
    var output = RunAndCapture("dotnet", ["msbuild", csprojPath, "-nologo", "-v:q", "-getProperty:IsPackable", "-getItem:ProjectReference", "-getItem:Compile", "-getItem:EmbeddedResource"]);
    var jsonStart = output.IndexOf('{', StringComparison.Ordinal);
    if (jsonStart < 0)
        throw new InvalidOperationException($"Failed to evaluate '{csprojPath}'. Output: '{output}'");

    using var document = JsonDocument.Parse(output[jsonStart..]);
    var root = document.RootElement;

    var isPackableValue = root.GetProperty("Properties").GetProperty("IsPackable").GetString();
    if (!bool.TryParse(isPackableValue, out var isPackable))
        throw new InvalidOperationException($"Failed to evaluate IsPackable for '{csprojPath}'. Value: '{isPackableValue}'");

    var references = new List<string>();
    if (root.TryGetProperty("Items", out var items) && items.TryGetProperty("ProjectReference", out var projectReferenceItems))
    {
        foreach (var item in projectReferenceItems.EnumerateArray())
        {
            if (item.GetProperty("FullPath").GetString() is not { } referencedProject)
                continue;

            if (File.Exists(referencedProject) && FullPath.FromPath(referencedProject).IsChildOf(srcPath))
            {
                references.Add(FullPath.FromPath(referencedProject));
            }
        }
    }

    // The files compiled or embedded from outside the directory of the project (the files of the directory are mapped to the
    // project by GetCsproj)
    var linkedFiles = new List<string>();
    var projectDirectory = FullPath.FromPath(csprojPath).Parent;
    foreach (var itemType in (string[])["Compile", "EmbeddedResource"])
    {
        if (!root.TryGetProperty("Items", out var allItems) || !allItems.TryGetProperty(itemType, out var fileItems))
            continue;

        foreach (var item in fileItems.EnumerateArray())
        {
            if (item.GetProperty("FullPath").GetString() is not { } includedFile)
                continue;

            var includedPath = FullPath.FromPath(includedFile);
            if (!includedPath.IsChildOf(projectDirectory) && includedPath.IsChildOf(rootPath) && File.Exists(includedPath))
            {
                linkedFiles.Add(includedPath);
            }
        }
    }

    return new ProjectEvaluation(csprojPath, isPackable, references, linkedFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
}

static void RunProcess(string fileName, string[] arguments)
{
    var psi = new ProcessStartInfo(fileName)
    {
        UseShellExecute = false,
    };
    foreach (var arg in arguments)
    {
        psi.ArgumentList.Add(arg);
    }

    using var process = Process.Start(psi)!;
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException($"Process '{fileName} {string.Join(' ', arguments)}' exited with code {process.ExitCode}");
    }
}

static FullPath GetRepositoryRoot() => FullPath.CurrentDirectory().FindRequiredGitRepositoryRoot();

static string TruncatePullRequestBody(string body)
{
    // GitHub rejects a pull request body longer than 65536 characters
    const int MaximumLength = 65536;
    const string TruncationNotice = "\n_The list of commits is truncated because the pull request body exceeds the maximum length allowed by GitHub._\n";

    if (body.Length <= MaximumLength)
        return body;

    var length = MaximumLength - TruncationNotice.Length;
    var lastLineBreak = body.AsSpan(0, length).LastIndexOf('\n');
    length = lastLineBreak > 0 ? lastLineBreak + 1 : char.IsHighSurrogate(body[length - 1]) ? length - 1 : length;

    return string.Concat(body[..length], TruncationNotice);
}

internal sealed class CsprojInfo
{
    public List<string> Commits { get; } = [];
    public bool StopProcessing { get; set; }
}

internal sealed class ProjectUpdateInfo
{
    public List<string> Commits { get; init; } = [];
    public bool ForceUpdated { get; init; }
    public bool UpdatedDueToDependency { get; init; }
    public string? DependencySource { get; init; }
}

internal sealed record ProjectEvaluation(string File, bool IsPackable, List<string> References, List<string> LinkedFiles);
