using System.Text.Json;

namespace Meziantou.Framework.Fuzzing.Tests;

/// <summary>The weekly campaigns of the fuzz projects (.github/workflows/fuzz-coverage-guided.yml), listed in fuzz/fuzz-projects.json.</summary>
internal static class FuzzCampaigns
{
    public const string WorkflowName = "fuzz-coverage-guided.yml";

    public const string ProjectsFileName = "fuzz-projects.json";

    public static string RepositoryRoot { get; } = GetRepositoryRoot();

    public static string WorkflowsDirectory => Path.Combine(RepositoryRoot, ".github", "workflows");

    /// <summary>Reads fuzz/fuzz-projects.json, which the workflow and eng/run-fuzz-campaign.ps1 read.</summary>
    public static IReadOnlyList<FuzzCampaign> ReadAll()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot, "fuzz", ProjectsFileName)));
        return [.. document.RootElement.EnumerateArray().Select(project => new FuzzCampaign(
            project.GetProperty("project").GetString()!,
            project.GetProperty("component").GetString()!,
            project.GetProperty("day").GetInt32(),
            project.TryGetProperty("shards", out var shards) ? shards.GetInt32() : 1))];
    }

    private static string GetRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            // A file in a worktree
            var git = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return directory.FullName;
        }

        throw new InvalidOperationException($"'{AppContext.BaseDirectory}' is not in a git repository.");
    }
}
