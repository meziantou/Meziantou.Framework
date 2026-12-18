#!/usr/bin/env dotnet
#:sdk Meziantou.NET.Sdk
#:project ../src/Meziantou.Framework.FullPath/Meziantou.Framework.FullPath.csproj
#:project ../src/Meziantou.Framework.DependencyScanning/Meziantou.Framework.DependencyScanning.csproj
// File-based apps are AOT-compatible by default, which disables the reflection-based JSON serialization the scanners use
#:property PublishAot=false
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Meziantou.Framework;
using Meziantou.Framework.DependencyScanning;

// Finds what a pull request changes that needs a closer review:
// - dependencies: a dependency that no file of the base revision references (a version bump does not count),
// - tests: a file of tests/ that is deleted, renamed, or modified with lines removed or changed (adding files or lines
//   does not count),
// - public API: a file of ref/ that is added, deleted, renamed or modified, whatever the change.
// The pr-review-labels workflow runs it on the merge commit of the pull request with a token that can write, so it
// must only read the files of the pull request, never run them.
string? baseRevision = null;
var headRevision = "HEAD";
string? dependenciesCommentPath = null;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--help" or "-h":
            Console.WriteLine("Usage: dotnet run ./eng/detect-pr-review-labels.cs -- --base <revision> [--head <revision>] [--dependencies-comment <path>]");
            Console.WriteLine("Detects new dependencies, changes to existing tests and changes to the public API between two revisions.");
            Console.WriteLine("Writes dependencies=true|false, tests=true|false and public_api=true|false to $GITHUB_OUTPUT when it is set.");
            Console.WriteLine("Options:");
            Console.WriteLine("  --base <revision>   The revision of the target branch");
            Console.WriteLine("  --head <revision>   The revision of the pull request (default: HEAD)");
            Console.WriteLine("  --dependencies-comment <path>");
            Console.WriteLine("                      Writes the Markdown comment that lists the new dependencies to this file, or deletes");
            Console.WriteLine("                      the file when there is none");
            return 0;
        case "--base" when i + 1 < args.Length:
            baseRevision = args[++i];
            break;
        case "--head" when i + 1 < args.Length:
            headRevision = args[++i];
            break;
        case "--dependencies-comment" when i + 1 < args.Length:
            dependenciesCommentPath = args[++i];
            break;
        default:
            Console.Error.WriteLine($"Unknown argument '{args[i]}'. Use --help to list the options.");
            return 1;
    }
}

if (baseRevision is null)
{
    Console.Error.WriteLine("--base is required. Use --help to list the options.");
    return 1;
}

var rootPath = FullPath.CurrentDirectory().FindRequiredGitRepositoryRoot();
var summary = new StringBuilder();

var changedTests = GetChangedTests(rootPath, baseRevision, headRevision);
var changedPublicApi = GetChangedFiles(rootPath, baseRevision, headRevision, "ref/");
var newDependencies = await GetNewDependenciesAsync(rootPath, baseRevision, headRevision);

summary.AppendLine("## Review labels");
summary.AppendLine();
if (newDependencies.Count is 0)
{
    summary.AppendLine("- No new dependency");
}
else
{
    summary.AppendLine(CultureInfo.InvariantCulture, $"- `review:dependencies`: {newDependencies.Count} new dependencies");
    foreach (var dependency in newDependencies)
    {
        summary.AppendLine($"  - {dependency.Type} `{dependency.Name}` ({dependency.FilePath})");
    }
}

if (changedTests.Count is 0)
{
    summary.AppendLine("- No existing test changed");
}
else
{
    summary.AppendLine(CultureInfo.InvariantCulture, $"- `review:tests`: {changedTests.Count} files of tests/ with removed or changed lines");
    foreach (var (status, path) in changedTests)
    {
        summary.AppendLine($"  - {status} `{path}`");
    }
}

if (changedPublicApi.Count is 0)
{
    summary.AppendLine("- No public API changed");
}
else
{
    summary.AppendLine(CultureInfo.InvariantCulture, $"- `review:public-api`: {changedPublicApi.Count} files of ref/ changed");
    foreach (var (status, path) in changedPublicApi)
    {
        summary.AppendLine($"  - {status} `{path}`");
    }
}

Console.WriteLine(summary);
if (dependenciesCommentPath is not null)
{
    if (newDependencies.Count is 0)
    {
        File.Delete(dependenciesCommentPath);
    }
    else
    {
        File.WriteAllText(dependenciesCommentPath, GetDependenciesComment(newDependencies));
    }
}

AppendToGitHubFile("GITHUB_STEP_SUMMARY", summary.ToString());
AppendToGitHubFile("GITHUB_OUTPUT", $"dependencies={(newDependencies.Count > 0 ? "true" : "false")}\ntests={(changedTests.Count > 0 ? "true" : "false")}\npublic_api={(changedPublicApi.Count > 0 ? "true" : "false")}\n");
return 0;

// The workflow finds the comment it posted by its first line to update or delete it
static string GetDependenciesComment(List<NewDependency> newDependencies)
{
    var comment = new StringBuilder();
    comment.Append("<!-- pr-review-labels:dependencies -->\n");
    comment.Append("### New dependencies\n\n");
    comment.Append("This pull request adds dependencies that no file of the target branch references. Check that they are needed and trustworthy.\n\n");
    comment.Append("| Type | Name | File |\n");
    comment.Append("| --- | --- | --- |\n");
    foreach (var dependency in newDependencies)
    {
        comment.Append(CultureInfo.InvariantCulture, $"| {dependency.Type} | {FormatCode(dependency.Name)} | {FormatCode(dependency.FilePath)} |\n");
    }

    return comment.ToString();

    // The names come from the files of the pull request: they must not break the table or the code span
    static string FormatCode(string value)
    {
        if (value is "")
        {
            return "";
        }

        var escaped = value.ReplaceLineEndings(" ").Replace("`", "'", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal);
        return $"`{escaped}`";
    }
}

static List<(string Status, string Path)> GetChangedTests(FullPath rootPath, string baseRevision, string headRevision)
{
    // A modified file is reported only when it loses lines: a changed line is a deleted line and an added line, while
    // appending tests to an existing file only adds lines. Git reports "-" for the line counts of a binary file.
    var filesWithDeletedLines = new HashSet<string>(StringComparer.Ordinal);
    foreach (var line in RunGit(rootPath, ["diff", "--numstat", .. GetDiffArguments(baseRevision, headRevision, "tests/")]).Split('\0', StringSplitOptions.RemoveEmptyEntries))
    {
        var columns = line.Split('\t', 3);
        if (columns.Length is 3 && columns[1] is not "0")
        {
            filesWithDeletedLines.Add(columns[2]);
        }
    }

    var result = new List<(string Status, string Path)>();
    foreach (var (status, path) in GetChangedFiles(rootPath, baseRevision, headRevision, "tests/"))
    {
        var isChanged = status switch
        {
            "A" => false,
            "D" => true,
            _ => filesWithDeletedLines.Contains(path),
        };

        if (isChanged)
        {
            result.Add((status, path));
        }
    }

    return result;
}

static List<(string Status, string Path)> GetChangedFiles(FullPath rootPath, string baseRevision, string headRevision, string directory)
{
    var parts = RunGit(rootPath, ["diff", "--name-status", .. GetDiffArguments(baseRevision, headRevision, directory)]).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    var result = new List<(string Status, string Path)>();
    for (var i = 0; i + 1 < parts.Length; i += 2)
    {
        result.Add((parts[i], parts[i + 1]));
    }

    return result;
}

// Without rename detection, a renamed file is a deleted file and an added file, so it is reported
static string[] GetDiffArguments(string baseRevision, string headRevision, string directory)
    => ["--no-renames", "-z", baseRevision, headRevision, "--", directory];

static async Task<List<NewDependency>> GetNewDependenciesAsync(FullPath rootPath, string baseRevision, string headRevision)
{
    var tempDirectory = FullPath.FromPath(Directory.CreateTempSubdirectory("pr-review-labels-").FullName);
    var baseDirectory = tempDirectory / "base";
    var headDirectory = tempDirectory / "head";
    try
    {
        RunGit(rootPath, ["worktree", "add", "--detach", "--quiet", baseDirectory, baseRevision]);
        RunGit(rootPath, ["worktree", "add", "--detach", "--quiet", headDirectory, headRevision]);

        var baseDependencies = await ScanAsync(baseDirectory);
        var headDependencies = await ScanAsync(headDirectory);

        var baseKeys = baseDependencies.Select(GetKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. headDependencies
            .Where(dependency => !baseKeys.Contains(GetKey(dependency)))
            .GroupBy(GetKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderBy(GetFilePath, StringComparer.Ordinal).First())
            .Select(dependency => new NewDependency(dependency.Type, dependency.Name!, GetRelativeFilePath(headDirectory, dependency)))
            .OrderBy(dependency => dependency.Type)
            .ThenBy(dependency => dependency.Name, StringComparer.OrdinalIgnoreCase)];
    }
    finally
    {
        foreach (var directory in new[] { baseDirectory, headDirectory })
        {
            if (Directory.Exists(directory))
            {
                RunGit(rootPath, ["worktree", "remove", "--force", directory]);
            }
        }

        RunGit(rootPath, ["worktree", "prune"]);
        if (Directory.Exists(tempDirectory))
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    static string GetKey(Dependency dependency) => $"{dependency.Type}|{dependency.Name}";

    static string GetFilePath(Dependency dependency) => (dependency.NameLocation ?? dependency.VersionLocation)?.FilePath ?? "";

    static string GetRelativeFilePath(FullPath rootDirectory, Dependency dependency)
    {
        var filePath = GetFilePath(dependency);
        return filePath is "" ? "" : FullPath.FromPath(filePath).MakePathRelativeTo(rootDirectory).Replace('\\', '/');
    }
}

static async Task<Dependency[]> ScanAsync(FullPath directory)
{
    var options = new ScannerOptions
    {
        // These types describe the repository itself, not the packages, images or actions it depends on
        ExcludedDependencyTypes =
        [
            DependencyType.Unknown,
            DependencyType.DotNetSdk,
            DependencyType.DotNetTargetFramework,
            DependencyType.MSBuildProjectReference,
            DependencyType.DotNetAssemblyReference,
            DependencyType.RenovateConfiguration,
        ],
        ShouldRecursePredicate = static (ref entry) => entry.FileName is not ".git",
        OnFileScanFailed = (filePath, exception) => Console.Error.WriteLine($"WARNING: Cannot scan '{Path.GetRelativePath(directory, filePath)}': {exception.Message}"),
    };

    var dependencies = await DependencyScanner.ScanDirectoryAsync(directory, options);
    return [.. dependencies.Where(dependency => !string.IsNullOrEmpty(dependency.Name))];
}

static void AppendToGitHubFile(string variableName, string content)
{
    var path = Environment.GetEnvironmentVariable(variableName);
    if (!string.IsNullOrEmpty(path))
    {
        File.AppendAllText(path, content);
    }
}

static string RunGit(FullPath workingDirectory, string[] arguments)
{
    var psi = new ProcessStartInfo("git")
    {
        WorkingDirectory = workingDirectory,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };
    psi.ArgumentList.Add("--no-pager");
    foreach (var argument in arguments)
    {
        psi.ArgumentList.Add(argument);
    }

    using var process = Process.Start(psi)!;
    var standardError = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode is not 0)
    {
        throw new InvalidOperationException($"'git {string.Join(' ', arguments)}' failed with exit code {process.ExitCode}: {standardError.Result}");
    }

    return output;
}

internal sealed record NewDependency(DependencyType Type, string Name, string FilePath);
