using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.CodeOwners.Benchmarks;

/// <summary>Finds the entries and the owners of 10,000 paths, as a tool that maps the files of a repository to their owners does.</summary>
[MemoryDiagnoser]
public class FindEntriesBenchmarks
{
    private CodeOwnersFile _gitLabFile = null!;
    private CodeOwnersFile _gitHubFile = null!;
    private string[] _paths = null!;

    [GlobalSetup]
    public void Setup()
    {
        _gitLabFile = CodeOwnersFile.Parse(BenchmarkData.CreateGitLabFile(), CodeOwnersDialect.GitLab);
        _gitHubFile = CodeOwnersFile.Parse(BenchmarkData.CreateGitHubFile(), CodeOwnersDialect.GitHub);
        _paths = BenchmarkData.CreatePaths(10_000);

        // Create the matchers of the entries once, outside of the measured code
        GitLab_FindEntries();
        GitHub_FindEntries();
    }

    [Benchmark]
    public int GitLab_FindEntries()
    {
        var count = 0;
        foreach (var path in _paths)
        {
            count += _gitLabFile.FindEntries(path).Count;
        }

        return count;
    }

    [Benchmark]
    public int GitLab_GetOwners()
    {
        var count = 0;
        foreach (var path in _paths)
        {
            count += _gitLabFile.GetOwners(path).Count;
        }

        return count;
    }

    [Benchmark]
    public int GitHub_FindEntries()
    {
        var count = 0;
        foreach (var path in _paths)
        {
            count += _gitHubFile.FindEntries(path).Count;
        }

        return count;
    }

    [Benchmark]
    public int GitHub_GetOwners()
    {
        var count = 0;
        foreach (var path in _paths)
        {
            count += _gitHubFile.GetOwners(path).Count;
        }

        return count;
    }
}
