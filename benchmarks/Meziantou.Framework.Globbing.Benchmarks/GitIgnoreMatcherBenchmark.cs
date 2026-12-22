#nullable disable
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Globbing;

namespace Meziantou.Framework.Globbing.Benchmarks;

[MemoryDiagnoser]
[MarkdownExporterAttribute.Default]
public class GitIgnoreMatcherBenchmark
{
    private string _root;
    private string[] _paths;
    private GitIgnoreMatcher _matcher;

    [GlobalSetup]
    public void Initialize()
    {
        _root = Directory.CreateTempSubdirectory("meziantou.framework.benchmarks-").FullName;
        File.WriteAllText(Path.Combine(_root, ".gitignore"), "[Bb]in/\n[Oo]bj/\n*.log\n!important.log\nnode_modules/\n");
        var paths = new List<string>();
        for (var i = 0; i < 20; i++)
        {
            var project = "src/Project" + i.ToString(CultureInfo.InvariantCulture);
            Directory.CreateDirectory(Path.Combine(_root, project, "Models"));
            Directory.CreateDirectory(Path.Combine(_root, project, "obj"));
            File.WriteAllText(Path.Combine(_root, project, ".gitignore"), "/generated/\n*.tmp\n");
            foreach (var file in (string[])["a.cs", "a.log", "Models/b.cs", "Models/c.tmp", "obj/d.cs"])
            {
                File.WriteAllText(Path.Combine(_root, project, file), "");
                paths.Add(project + "/" + file);
            }
        }

        _paths = [.. paths];
        _matcher = new GitIgnoreMatcher(_root);
    }

    [GlobalCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [Benchmark]
    public int IsIgnored()
    {
        var count = 0;
        foreach (var path in _paths)
        {
            if (_matcher.IsIgnored(path))
            {
                count++;
            }
        }

        return count;
    }

    [Benchmark]
    public int EnumerateFiles() => new GitIgnoreMatcher(_root).EnumerateFiles().Count();
}
