#nullable disable
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Globbing;

namespace Meziantou.Framework.Globbing.Benchmarks;

/// <summary>Filters the paths of a repository, most of which do not match the pattern.</summary>
[MemoryDiagnoser]
[MarkdownExporterAttribute.Default]
public class GlobIsMatchPathsBenchmark
{
    private static readonly string[] Paths = CreatePaths();

    private Glob _glob;

    [Params([
        "src/project?/file?.cs",
        "src/project7/file7.cs",
        "*.md",
        "**/file[0-3].cs",
        "**/?t?-?日本.txt",
        "文档/**/*.txt",
        "src/**/bin/**/*.dll",
        "**/f*e1*.c*",
        "**/été-*日本.txt",
        "**/*i*l*e*1*.*s",
        "**/*.cs",
        "**/**/**/**/file1.cs",
    ])]
    public string Pattern { get; set; }

    [GlobalSetup]
    public void Initialize()
    {
        _glob = Glob.Parse(Pattern, GlobDialect.Standard);
    }

    [Benchmark]
    public int IsMatch()
    {
        var count = 0;
        foreach (var path in Paths)
        {
            if (_glob.IsMatch(path))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Parses the pattern, then filters the paths once: a glob that is used only one time.</summary>
    [Benchmark]
    public int ParseAndFilter()
    {
        var glob = Glob.Parse(Pattern, GlobDialect.Standard);
        var result = new List<string>();
        foreach (var path in Paths)
        {
            if (glob.IsMatch(path))
            {
                result.Add(path);
            }
        }

        return result.Count;
    }

    [Benchmark]
    public Glob Parse() => Glob.Parse(Pattern, GlobDialect.Standard);

    private static string[] CreatePaths()
    {
        var paths = new List<string> { "readme.md", "license.txt", "été-1日本.txt" };
        for (var project = 0; project < 20; project++)
        {
            for (var file = 0; file < 15; file++)
            {
                paths.Add(string.Create(CultureInfo.InvariantCulture, $"src/project{project}/file{file}.cs"));
                paths.Add(string.Create(CultureInfo.InvariantCulture, $"src/project{project}/bin/Release/net10.0/file{file}.dll"));
                paths.Add(string.Create(CultureInfo.InvariantCulture, $"src/project{project}/docs/file{file}.md"));
                paths.Add(string.Create(CultureInfo.InvariantCulture, $"文档/プロジェクト{project}/été-{file}日本.txt"));
            }
        }

        return [.. paths];
    }
}
