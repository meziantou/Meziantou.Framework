using System.Text.Json;

namespace Meziantou.Framework.Fuzzing.Tests;

/// <summary>The weekly campaigns of the fuzz projects (.github/workflows/fuzz-coverage-guided.yml).</summary>
internal static class FuzzCampaigns
{
    public const string WorkflowName = "fuzz-coverage-guided.yml";

    public static string RepositoryRoot { get; } = GetRepositoryRoot();

    public static string WorkflowsDirectory => Path.Combine(RepositoryRoot, ".github", "workflows");

    /// <summary>Reads the <c>FUZZ_PROJECTS</c> JSON array of the workflow.</summary>
    public static IReadOnlyList<FuzzCampaign> ReadAll()
    {
        const string Start = "\n  FUZZ_PROJECTS: |\n";
        const string End = "\n    ]\n";
        var workflow = File.ReadAllText(Path.Combine(WorkflowsDirectory, WorkflowName)).ReplaceLineEndings("\n");
        var start = workflow.IndexOf(Start, StringComparison.Ordinal);
        Assert.True(start >= 0, "FUZZ_PROJECTS not found");
        var end = workflow.IndexOf(End, start, StringComparison.Ordinal);
        Assert.True(end >= 0, "End of FUZZ_PROJECTS not found");

        using var document = JsonDocument.Parse(workflow[(start + Start.Length)..(end + End.Length)]);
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
